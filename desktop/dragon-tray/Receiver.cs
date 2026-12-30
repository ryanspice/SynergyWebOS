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
    // Watch only our own mixer child. A dead SSH channel can keep its pipe
    // open for minutes, leaving the hardware in XRUN after Windows reconnects.
    private const string Recorder = "arecord -q -D hw:LGSIC,2 -t raw -r 48000 -c 2 -f S32_LE --period-size=256 --buffer-size=4096";
    private const string Monitor = """
        import subprocess,sys,time
        with subprocess.Popen(sys.argv[1:]) as child:
            stalled = None
            while child.poll() is None:
                try:
                    with open("/proc/%d/wchan" % child.pid) as f:
                        blocked = f.read().strip() == "pipe_write"
                    with open("/proc/asound/card1/pcm2c/sub0/status") as f:
                        status = f.read().split()
                    stuck = blocked and status[:4] == ["state:", "XRUN", "owner_pid", ":"] and status[4:5] == [str(child.pid)]
                except OSError:
                    stuck = False
                if stuck:
                    if stalled is None:
                        stalled = time.monotonic()
                    elif time.monotonic() - stalled >= 8:
                        child.kill()
                        break
                else:
                    stalled = None
                time.sleep(1)
            sys.exit(child.wait())
        """;
    internal static readonly string Capture = "grep -q '^01-02: MixerCapture ' /proc/asound/pcm || exit 1; " +
        "if command -v python3 >/dev/null; then exec python3 -I -S -c '" + Monitor.Replace("\r","") +
        "' " + Recorder + "; else exec " + Recorder + "; fi";

    internal static ProcessStartInfo Command(Settings cfg)
    {
        if (!IPAddress.TryParse(cfg.TvAddress,out var host) || host.AddressFamily!=AddressFamily.InterNetwork
            || !Path.IsPathFullyQualified(cfg.IdentityPath) || !Path.IsPathFullyQualified(cfg.HostKeysPath))
            throw new InvalidDataException("Invalid local TV configuration");
        var p=new ProcessStartInfo(Path.Combine(Environment.SystemDirectory,"OpenSSH","ssh.exe")) {
            UseShellExecute=false, CreateNoWindow=true, RedirectStandardOutput=true, RedirectStandardError=true };
        foreach (string arg in new[]{"-nT","-C","-oBatchMode=yes","-oStrictHostKeyChecking=yes","-oIdentitiesOnly=yes",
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
    // Network recovery is opt-in by evidence. Never loop on a rejected key,
    // bad configuration, unknown SSH failure, or an unavailable capture device.
    internal static bool Transient(string diagnostic) =>
        diagnostic.Contains("Connection timed out", StringComparison.OrdinalIgnoreCase) ||
        diagnostic.Contains("Connection reset", StringComparison.OrdinalIgnoreCase) ||
        diagnostic.Contains("Connection refused", StringComparison.OrdinalIgnoreCase) ||
        diagnostic.Contains("Network is unreachable", StringComparison.OrdinalIgnoreCase) ||
        diagnostic.Contains("No route to host", StringComparison.OrdinalIgnoreCase) ||
        diagnostic.Contains("Broken pipe", StringComparison.OrdinalIgnoreCase) ||
        diagnostic.Contains("Timeout, server", StringComparison.OrdinalIgnoreCase);

    // A lost SSH session can leave arecord owning the TV mixer briefly.
    // Retry only that known contention after playback, handle recent adapter changes separately.
    internal static bool MixerBusy(string line) =>
        line.Contains("arecord:", StringComparison.OrdinalIgnoreCase) &&
        line.Contains("Device or resource busy", StringComparison.OrdinalIgnoreCase);

    internal static bool RemoteClosed(string line) =>
        line.StartsWith("Connection closed by ", StringComparison.OrdinalIgnoreCase) ||
        line.EndsWith(" closed by remote host.", StringComparison.OrdinalIgnoreCase);
    internal static bool RetryRecovery(bool played, int attempts) => played && attempts < 4;
    internal const int StreamGraceMs = 8000;

    internal static bool HandoffRetry(bool played,int retries,long age,bool denied) =>
        played && retries<4 && age is >=0 and <45000 && !denied;
    internal static bool Denied(string line) =>
        line.Contains("permission denied",StringComparison.OrdinalIgnoreCase) ||
        line.Contains("host key",StringComparison.OrdinalIgnoreCase) ||
        line.Contains("identification has changed",StringComparison.OrdinalIgnoreCase) ||
        line.Contains("authentication failed",StringComparison.OrdinalIgnoreCase);
    private sealed class RouteWatch : IDisposable
    {
        private long changed=-60000;
        internal RouteWatch()=>System.Net.NetworkInformation.NetworkChange.NetworkAddressChanged+=Changed;
        private void Changed(object? sender,EventArgs e)=>Interlocked.Exchange(ref changed,Environment.TickCount64);
        internal long Age=>Environment.TickCount64-Interlocked.Read(ref changed);
        public void Dispose()=>System.Net.NetworkInformation.NetworkChange.NetworkAddressChanged-=Changed;
    }

    internal static int RetryMs(int failures) => 1000 << Math.Clamp(failures - 1, 0, 4);

    private static WasapiOut Open(PlaybackBuffer feed)
    {
        var speaker = new WasapiOut(AudioClientShareMode.Shared, true, 45);
        try
        {
            speaker.Init(feed);
            speaker.Play();
            return speaker;
        }
        catch { speaker.Dispose(); throw; }
    }

    internal static void Run(Settings cfg,int volume,bool listening=false)
    {
        string name=@"Local\"+cfg.AudioChannel;
        using var guard = new Mutex(true,name,out bool owns);
        if (!owns) return;
        using var stop=new EventWaitHandle(false,EventResetMode.AutoReset,name+"stop");
        using var reconnect=new EventWaitHandle(false,EventResetMode.AutoReset,name+"reconnect");
        using var show=new EventWaitHandle(false,EventResetMode.AutoReset,name+"show");
        using var apply=new EventWaitHandle(false,EventResetMode.AutoReset,name+"apply-gain");
        using var listenMode=new EventWaitHandle(listening,EventResetMode.ManualReset,name+"listen-mode");
        using var gain=MemoryMappedFile.CreateOrOpen(name+"gain",4);
        using var level=gain.CreateViewAccessor(0,4);
        using var map=MemoryMappedFile.CreateOrOpen(name+"status",4096);
        using var state=map.CreateViewAccessor(0,4096);
        var feed = new PlaybackBuffer();
        feed.SetVolume(volume);
        feed.SetListening(listening);
        long blocks=0, nonSilent=0, nextStatus=0;
        int recoveryRetries=0;
        int reopens=0, reconnects=0, failures=0, sshPid=0;
        double lastSignal=0;
        string error="", lastFailure="";
        void Publish(string stream, bool force=false)
        {
            long now = Environment.TickCount64;
            if (!force && now < nextStatus) return;
            nextStatus = now + 200;
            var b = feed.Snapshot();
            var bytes=JsonSerializer.SerializeToUtf8Bytes(new {
                pid=Environment.ProcessId,ssh_pid=sshPid,stream,error,last_failure=lastFailure,output="WASAPI shared",
                gain_control=true,listening=feed.Listening,volume,blocks,non_silent=nonSilent,last_signal=lastSignal,
                dropped=b.Trimmed/Frames,trim_frames=b.Trimmed,trims=b.Trims,underruns=b.Underruns,
                starved_frames=b.Starved,corrected_frames=b.Corrected,reopens,reconnects,renders=b.Reads,buffer_ms=b.Frames/PlaybackBuffer.FramesPerMs,
                target_ms=b.TargetMs,render_age_ms=b.Reads==0 ? -1 : now-b.LastRead,
                updated=DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()/1000d });
            state.Write(bytes.Length,(byte)0);
            state.WriteArray(0,bytes,0,bytes.Length);
        }
        void CheckControls()
        {
            feed.SetListening(listenMode.WaitOne(0));
            if (apply.WaitOne(0))
            {
                volume=Math.Clamp(level.ReadInt32(0),0,100);
                feed.SetVolume(volume);
            }
            if (show.WaitOne(0) && EventWaitHandle.TryOpenExisting(Program.Key+".show", out var present))
                using (present) present.Set();
        }

        using var routes=new RouteWatch();
        var scaled = new byte[Frames*4];
        while (!stop.WaitOne(0))
        {
            feed.Reset();
            error="";
            bool retry=false, received=false, requested=false;
            int networkError=0, busy=0, closed=0, denied=0;
            long connectedAt=0;
            Publish(reconnects==0 ? "connecting" : "reconnecting", true);
            using var child=new Process();
            var output=new PlaybackOutput(feed,Open);
            try
            {
                child.StartInfo=Command(cfg);
                // Only retain the classification, never the SSH diagnostic itself.
                child.ErrorDataReceived+=(_,e)=>{
                    if (e.Data is not string line) return;
                    if (Denied(line)) Interlocked.Exchange(ref denied,1);
                    if (Transient(line)) Interlocked.Exchange(ref networkError,1);
                    if (MixerBusy(line)) Interlocked.Exchange(ref busy,1);
                    if (RemoteClosed(line)) Interlocked.Exchange(ref closed,1);
                };
                if (!child.Start()) throw new IOException();
                sshPid=child.Id;
                child.BeginErrorReadLine();
                var stream=child.StandardOutput.BaseStream;
                // An outstanding read may finish after a timeout. Do not share
                // its destination with the next connection.
                var pcm = new byte[Frames*8];
                while (!stop.WaitOne(0))
                {
                    CheckControls();
                    if (reconnect.WaitOne(0)) { requested=true; break; }
                    var read=stream.ReadExactlyAsync(pcm.AsMemory()).AsTask();
                    long deadline=Environment.TickCount64+(received?StreamGraceMs:11000);
                    while (!read.IsCompleted)
                    {
                        if (Task.WaitAny([read],80)==0) break;
                        if (stop.WaitOne(0)) return;
                        CheckControls();
                        if (reconnect.WaitOne(0)) { requested=true; break; }
                        // Audio can continue from the reserve while SSH is stalled.
                        Publish(received ? output.StatusWhileWaiting() :
                            reconnects==0 ? "connecting" : "reconnecting");
                        if (Environment.TickCount64>=deadline) throw new TimeoutException();
                    }
                    if (requested) break;
                    read.GetAwaiter().GetResult();
                    long now=Environment.TickCount64;
                    if (!received) { connectedAt=now; received=true; recoveryRetries=0; }
                    if (now-connectedAt>=30000) failures=0;
                    int peak=ConvertBlock(pcm,scaled,100);
                    if (peak>3) { nonSilent++;lastSignal=DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()/1000d; }
                    blocks++;
                    feed.Add(scaled,now);
                    string status=output.Update(now);
                    if (output.Failed)
                    {
                        ++reopens;
                        lastFailure="Windows output interrupted";
                    }
                    Publish(status);
                }
                if (!requested) return;
                retry=true;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                // A failed attempt with no PCM must have an explicit transient
                // network error. EOF alone could be a host key or login failure.
                if (sshPid!=0 && ex is EndOfStreamException && child.WaitForExit(1200))
                    child.WaitForExit(); // finish asynchronous stderr classification
                bool rejected=Volatile.Read(ref denied)!=0;
                retry = !rejected && (ex is TimeoutException or IOException) &&
                    (received || Volatile.Read(ref networkError)!=0);
                if (!retry && !rejected && ex is EndOfStreamException &&
                    (HandoffRetry(blocks>0,recoveryRetries,routes.Age,rejected) ||
                     ((Volatile.Read(ref busy)!=0 || Volatile.Read(ref closed)!=0) && RetryRecovery(blocks>0,recoveryRetries))))
                {
                    ++recoveryRetries;
                    retry=true;
                }
                error=lastFailure=retry ? "TV audio interrupted" :
                    ex is InvalidDataException ? "Check TV configuration" :
                    Volatile.Read(ref busy)!=0 ? "TV mixer busy" :
                    Volatile.Read(ref closed)!=0 ? "TV closed SSH" : "Check TV mixer or SSH";
            }
            finally
            {
                output.Dispose();
                if (sshPid!=0 && !child.HasExited)
                {
                    try { child.Kill(); child.WaitForExit(2000); }
                    catch (InvalidOperationException) { }
                }
                sshPid=0;
            }
            feed.Reset();
            if (!retry)
            {
                Publish("offline",true);
                while (true)
                {
                    if (stop.WaitOne(200)) return;
                    CheckControls();
                    if (reconnect.WaitOne(0)) { failures=recoveryRetries=0; requested=true; break; }
                    Publish("offline");
                }
            }
            ++reconnects;
            if (requested) { failures=0; continue; }
            long resumeAt=Environment.TickCount64+RetryMs(++failures);
            Publish("reconnecting",true);
            do
            {
                if (stop.WaitOne(100)) return;
                if (reconnect.WaitOne(0)) { failures=0; break; }
                CheckControls();
                Publish("reconnecting");
            } while (Environment.TickCount64<resumeAt);
        }
    }
}

// An output device can disappear independently of the TV. Keep draining the
// source, and retry only WASAPI. The initial callback must belong to this open.
internal sealed class PlaybackOutput(PlaybackBuffer feed, Func<PlaybackBuffer,IWavePlayer> open) : IDisposable
{
    private IWavePlayer? sink;
    private long openedAt, readsAtOpen, nextOpen;
    private int failures;
    internal bool Failed { get; private set; }

    internal string StatusWhileWaiting()
    {
        var b=feed.Snapshot();
        if (sink==null && failures>0) return "reopening";
        return sink!=null && b.Primed && b.Reads>readsAtOpen && Environment.TickCount64-b.LastRead<1800
            ? "playing" : "buffering";
    }

    internal string Update(long now)
    {
        Failed=false;
        var b=feed.Snapshot();
        try
        {
            if (sink==null)
            {
                if (now<nextOpen) return "reopening";
                if (!b.Primed) return "buffering";
                openedAt=now;
                readsAtOpen=b.Reads;
                sink=open(feed);
                return "buffering";
            }
            if (sink.PlaybackState!=PlaybackState.Stopped && now-Math.Max(b.LastRead,openedAt)<1800)
            {
                if (now-openedAt>=30000) failures=0;
                return b.Primed && b.Reads>readsAtOpen ? "playing" : "buffering";
            }
        }
        catch (Exception e) when (e is not OutOfMemoryException) { }
        Failed=true;
        Dispose();
        nextOpen=now+Receiver.RetryMs(++failures);
        return "reopening";
    }

    public void Dispose()
    {
        var old=sink;
        sink=null;
        try { old?.Dispose(); }
        catch (Exception e) when (e is not OutOfMemoryException) { }
    }
}
