using System.Buffers.Binary;
using System.Diagnostics;
using System.IO.MemoryMappedFiles;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace DragonTray;

// The only allowed source is the named TV playback mixer. No general shell, fallback
// capture device, disk recording, incoming socket or Dragon credentials.
internal static class Receiver
{
    private const int Frames = 512;
    private const string Capture = "grep -q '^01-02: MixerCapture ' /proc/asound/pcm && " +
        "exec arecord -q -D hw:LGSIC,2 -t raw -r 48000 -c 2 -f S32_LE --period-size=256 --buffer-size=4096";

    internal static ProcessStartInfo Command(Settings cfg)
    {
        if (!IPAddress.TryParse(cfg.TvAddress,out var host) || host.AddressFamily!=AddressFamily.InterNetwork
            || !Path.IsPathFullyQualified(cfg.IdentityPath) || !Path.IsPathFullyQualified(cfg.HostKeysPath))
            throw new InvalidDataException("Invalid local TV configuration");
        var p=new ProcessStartInfo(Path.Combine(Environment.SystemDirectory,"OpenSSH","ssh.exe")) {
            UseShellExecute=false, CreateNoWindow=true, RedirectStandardOutput=true, RedirectStandardError=true };
        foreach (string arg in new[]{"-nT","-oBatchMode=yes","-oStrictHostKeyChecking=yes","-oIdentitiesOnly=yes",
            "-oUserKnownHostsFile=\""+cfg.HostKeysPath.Replace('\\','/')+"\"",
            "-oConnectTimeout=6","-oServerAliveInterval=3","-oServerAliveCountMax=2",
            "-i",cfg.IdentityPath,"root@"+host,Capture}) p.ArgumentList.Add(arg);
        return p;
    }

    internal static int ConvertBlock(byte[] input,byte[] output,int percent)
    {
        if (input.Length!=output.Length*2 || input.Length%8!=0)
            throw new ArgumentException("Expected whole stereo frames");
        int peak=0;
        int gain=Math.Clamp(percent,0,100);
        for (int i=0;i<input.Length;i+=4)
        {
            int sample=BinaryPrimitives.ReadInt32LittleEndian(input.AsSpan(i,4))>>16;
            peak=Math.Max(peak,Math.Abs(sample));
            BinaryPrimitives.WriteInt16LittleEndian(output.AsSpan(i/2,2),(short)(sample*gain/100));
        }
        return peak;
    }
    // Count actual Windows render callbacks separately from packets received.
    private sealed class Feed : IWaveProvider
    {
        internal readonly BufferedWaveProvider Buffer = new(new WaveFormat(48000,16,2)){
            BufferDuration=TimeSpan.FromMilliseconds(250), ReadFully=true };
        internal long Reads, LastRead;
        public WaveFormat WaveFormat => Buffer.WaveFormat;
        public int Read(byte[] dst,int offset,int count)
        {
            int n=Buffer.Read(dst,offset,count);
            Interlocked.Increment(ref Reads);
            Interlocked.Exchange(ref LastRead,Environment.TickCount64);
            return n;
        }
    }
    private static WasapiOut Open(Feed feed)
    {
        var speaker=new WasapiOut(AudioClientShareMode.Shared,true,45);
        try
        {
            speaker.Init(feed);
            Interlocked.Exchange(ref feed.LastRead,Environment.TickCount64);
            speaker.Play();
            return speaker;
        }
        catch { speaker.Dispose(); throw; }
    }

    internal static void Run(Settings cfg,int volume)
    {
        string name=@"Local\"+cfg.AudioChannel;
        using var guard = new Mutex(true,name,out bool owns);
        if (!owns) return;
        using var stop=new EventWaitHandle(false,EventResetMode.AutoReset,name+"stop");
        using var show=new EventWaitHandle(false,EventResetMode.AutoReset,name+"show");
        using var apply=new EventWaitHandle(false,EventResetMode.AutoReset,name+"apply-gain");
        using var gain=MemoryMappedFile.CreateOrOpen(name+"gain",4);
        using var level=gain.CreateViewAccessor(0,4);
        using var map=MemoryMappedFile.CreateOrOpen(name+"status",4096);
        using var state=map.CreateViewAccessor(0,4096);
        var feed=new Feed();
        var psi=Command(cfg);
        using var child=new Process{StartInfo=psi};
        bool started=false;
        long blocks=0, nonSilent=0, dropped=0;
        int reopens=0;
        double lastSignal=0;
        string error="";
        void Publish(string stream)
        {
            var bytes=JsonSerializer.SerializeToUtf8Bytes(new {
                pid=Environment.ProcessId,ssh_pid=started?child.Id:0,stream,error,output="WASAPI shared",
                gain_control=true,volume,blocks,non_silent=nonSilent,last_signal=lastSignal,dropped,reopens,
                renders=Interlocked.Read(ref feed.Reads),buffer_ms=(int)feed.Buffer.BufferedDuration.TotalMilliseconds,
                updated=DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()/1000d });
            state.Write(bytes.Length,(byte)0);
            state.WriteArray(0,bytes,0,bytes.Length);
        }
        void CheckControls()
        {
            if (apply.WaitOne(0)) volume=Math.Clamp(level.ReadInt32(0),0,100);
            if (show.WaitOne(0) && EventWaitHandle.TryOpenExisting(Program.Key+".show", out var present))
                using (present) present.Set();
        }
        WasapiOut? sink=null;
        try
        {
            Publish("connecting");
            started=child.Start();
            if (!started) throw new IOException();
            // Drain diagnostics without logging host, account or key details.
            _=child.StandardError.BaseStream.CopyToAsync(Stream.Null);
            var pcm=new byte[Frames*8];
            var scaled=new byte[Frames*4];
            var stream=child.StandardOutput.BaseStream;
            long next=0;
            var failures=new Queue<long>();
            while (!stop.WaitOne(0))
            {
                CheckControls();
                var read=stream.ReadExactlyAsync(pcm.AsMemory()).AsTask();
                long deadline=Environment.TickCount64+(blocks==0?11000:5000);
                while (!read.IsCompleted)
                {
                    // Wait for the actual data, not one Windows timer tick per
                    // 10.67 ms audio block (which can take 15.6 ms when idle).
                    if (Task.WaitAny([read],80)==0) break;
                    if (stop.WaitOne(0)) return;
                    if (Environment.TickCount64>=deadline) throw new TimeoutException();
                }
                read.GetAwaiter().GetResult();
                long now=Environment.TickCount64;
                int peak=ConvertBlock(pcm,scaled,volume);
                if (peak>3) { nonSilent++;lastSignal=DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()/1000d; }
                blocks++;
                if (feed.Buffer.BufferedDuration.TotalMilliseconds>140)
                {
                    dropped+=feed.Buffer.BufferedBytes/scaled.Length;
                    feed.Buffer.ClearBuffer();
                }
                feed.Buffer.AddSamples(scaled,0,scaled.Length);
                if (sink==null && feed.Buffer.BufferedDuration.TotalMilliseconds>=50) sink=Open(feed);
                if (sink!=null && (sink.PlaybackState==PlaybackState.Stopped ||
                    now-Interlocked.Read(ref feed.LastRead)>1800))
                {
                    while (failures.Count>0 && now-failures.Peek()>60000) failures.Dequeue();
                    if (failures.Count>=3) throw new InvalidOperationException();
                    failures.Enqueue(now);
                    reopens++;
                    Publish("reopening");
                    sink.Dispose();
                    sink=null;
                    feed.Buffer.ClearBuffer();
                }
                if (now>=next)
                {
                    Publish(sink!=null && Interlocked.Read(ref feed.Reads)>0 ? "playing" : "buffering");
                    next=now+200;
                }
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            error=ex switch {
                EndOfStreamException => "TV mixer or SSH unavailable",
                TimeoutException => "No audio packets",
                _ => "Output unavailable ("+ex.GetType().Name+")" };
        }
        finally
        {
            if (started && !child.HasExited)
            {
                try { child.Kill(); child.WaitForExit(2000); }
                catch (InvalidOperationException) { }
            }
            sink?.Dispose();
        }
        // Expose a failure for explicit retry; never loop over failed authorization.
        if (error.Length>0)
        {
            while (!stop.WaitOne(250)) { CheckControls(); Publish("offline"); }
        }
    }
}
