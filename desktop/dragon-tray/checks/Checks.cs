using System.IO.MemoryMappedFiles;
using System.Text;
using DragonTray;
using NAudio.Wave;

internal static class Checks
{
    static int count;
    static void Expect(bool result,string message)
    {
        if (!result) throw new Exception(message);
        count++;
    }

    private sealed class Speaker : IWavePlayer
    {
        public bool Closed;
        public PlaybackState PlaybackState {get;private set;} = PlaybackState.Playing;
        public float Volume {get;set;}
        public WaveFormat OutputWaveFormat => new(48000,16,2);
        public event EventHandler<StoppedEventArgs> PlaybackStopped {add {} remove {}}
        public void Play() => PlaybackState=PlaybackState.Playing;
        public void Stop() => PlaybackState=PlaybackState.Stopped;
        public void Pause() => PlaybackState=PlaybackState.Paused;
        public void Init(IWaveProvider provider) { }
        public void Dispose() => Closed=true;
    }

    // Replay one synthetic delivery schedule through the original NAudio queue
    // and the new provider. The source sends 512-frame packets at +200 ppm.
    // A 145 ms stall every four seconds releases the delayed packets together.
    private static void ReplayDelivery()
    {
        var old=new BufferedWaveProvider(new WaveFormat(48000,16,2)) {
            BufferDuration=TimeSpan.FromMilliseconds(250), ReadFully=true };
        var current=new PlaybackBuffer();
        byte[] block=new byte[512*4], render=new byte[480*4];
        long sent=0, oldDiscard=0, oldSilence=0;
        bool oldStarted=false, started=false;
        for(int ms=0;ms<120000;ms++)
        {
            int phase=ms%4000;
            if(phase is <2000 or >=2145)
            {
                long produced=ms*48L*1000200/1000000;
                while(sent+512<=produced)
                {
                    if(old.BufferedDuration.TotalMilliseconds>140)
                    {
                        oldDiscard+=old.BufferedBytes/4;
                        old.ClearBuffer();
                    }
                    old.AddSamples(block,0,block.Length);
                    current.Add(block);
                    sent+=512;
                    oldStarted |= old.BufferedDuration.TotalMilliseconds>=50;
                    started |= current.Snapshot().Primed;
                }
            }
            if(ms%10!=0) continue;
            if(oldStarted)
            {
                oldSilence+=Math.Max(0,480-old.BufferedBytes/4);
                old.Read(render,0,render.Length);
            }
            if(started) current.Read(render,0,render.Length);
        }
        var end=current.Snapshot();
        Console.WriteLine($"120 s replay, {sent} frames. Old discarded {oldDiscard}, silence {oldSilence}. " +
            $"New discarded {end.Trimmed}, silence {end.Starved}, underruns {end.Underruns}.");
        Expect(oldSilence>0 && oldDiscard>0,"reproduced original drops under burst delivery");
        Expect(end.Starved==0 && end.Underruns==0 && end.Trimmed==0 && end.Reads>11900,
            "sustained playback across repeated stalls and clock offset");
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr window,int command);

    private static void ControllerChecks(string? image)
    {
        var pads=ControllerProfile.Defaults();
        Expect(ControllerProfile.Parse("v1\n") is {Length:4} blank && blank.All(p=>p.ToTv && p.Zones.Sum()==0),"default pads");
        pads[0]=new(true,[10,65,10,10]);pads[2]=new(false,[0,0,0,0]);
        string text=ControllerProfile.Format(pads);
        Expect(text=="v1\n0 tv 10 65 10 10\n1 tv 0 0 0 0\n2 pc 0 0 0 0\n3 tv 0 0 0 0\n","bridge format");
        Expect(ControllerProfile.Format(ControllerProfile.Parse(text)!)==text,"settings round trip");
        foreach(var bad in new[]{"","v2\n","v1\n4 tv 0 0 0 0\n","v1\n0 tv 0 0 0 96\n","v1\n0 off 0 0 0 0\n","v1\n0 tv 0 0 0 0\n0 pc 0 0 0 0\n"})
            Expect(ControllerProfile.Parse(bad)==null,"malformed settings rejected");
        Expect(ControllerProfile.Measure([[0,-18951,300,0],[-900,-18900,0,0]]).SequenceEqual([10,65,8,7]),"measured drift");
        Expect(ControllerProfile.Measure([[0,-32768,0,0]])[1]==95,"extreme drift stays in range");

        string folder=Path.Combine(AppContext.BaseDirectory,"pads-"+Guid.NewGuid().ToString("N"));
        string file=Path.Combine(folder,"controllers.cfg");
        try
        {
            using var panel=new ControllerPanel(file,slot=>slot switch {0=>[0,-18951,300,0],1=>[0,0,0,0],_=>null});
            panel.CreateControl();
            foreach(Control child in panel.Controls)
                Expect(panel.ClientRectangle.Contains(child.Bounds),"controller control outside panel");
            Expect(!File.Exists(file),"opening the panel writes nothing");
            panel.StartFix(0);
            for(int i=0;i<30;i++)panel.Poll();
            Expect(ControllerProfile.Load(file)![0].Zones.SequenceEqual([7,65,8,7]),"fix drift saves the measured zones");
            panel.Controls.OfType<ComboBox>().ElementAt(1).SelectedIndex=1;
            var saved=ControllerProfile.Load(file)!;
            Expect(!saved[1].ToTv && saved[0].ToTv && saved[0].Zones[1]==65,"route changes one pad only");
            if(image!=null)
            {
                // Native inputs only paint when visible: show far offscreen, without focus.
                panel.StartPosition=FormStartPosition.Manual;
                panel.Location=new Point(-20000,-20000);
                panel.ShowInTaskbar=false;
                ShowWindow(panel.Handle,4);
                Application.DoEvents();
                using var pixels=new Bitmap(panel.Width,panel.Height);
                panel.DrawToBitmap(pixels,new Rectangle(Point.Empty,pixels.Size));
                pixels.Save(image,System.Drawing.Imaging.ImageFormat.Png);
            }
        }
        finally { if(Directory.Exists(folder))Directory.Delete(folder,true); }
    }

    private static void ConnectChecks()
    {
        var handoff=new ConnectionHealth();
        handoff.ObserveBridge(true,0);handoff.ObserveBridge(false,100);
        Expect(handoff.Recovering && handoff.Bridge==false,"brief socket loss shown as restoring");
        handoff.ObserveBridge(true,4000);
        Expect(!handoff.Recovering && handoff.Bridge==true,"grace cancellation");
        handoff.ObserveBridge(false,5000);handoff.ObserveBridge(false,10000);
        Expect(!handoff.Recovering && handoff.Bridge==false,"real bridge outage");
        Expect(Receiver.HandoffRetry(true,0,2000,false) && !Receiver.HandoffRetry(false,0,20,false) &&
            !Receiver.HandoffRetry(true,4,2000,false) && !Receiver.HandoffRetry(true,0,45000,false) &&
            !Receiver.HandoffRetry(true,0,10,Receiver.Denied("Host key verification failed.")) &&
            Receiver.Denied("Permission denied (publickey)."),"only bounded post-playback handoff retry");
        var health=new ConnectionHealth();
        health.Record(new(true,-1,1));
        Expect(health.Bridge==true && health.Summary=="TV missed · router OK","separate TCP and ICMP");
        Expect(ConnectionHealth.Describe(-1,-1)=="TV and router missed","shared timeout");
        Expect(ConnectionHealth.Describe(0,-1)=="TV OK · router missed","gateway unavailable");
        Expect(ConnectionHealth.Describe(0,null)=="TV under 1 ms","no gateway");
        for(int i=0;i<45;++i) health.Record(new(false,2,1));
        Expect(health.History==new string('1',40) && health.Bridge==false,"bounded probe history");
        static System.Net.IPAddress Ip(string value)=>System.Net.IPAddress.Parse(value);
        Expect(ConnectionHealth.SameNetwork(Ip("192.0.2.9"),Ip("192.0.2.12"),Ip("255.255.255.0")) &&
            !ConnectionHealth.SameNetwork(Ip("192.0.2.9"),Ip("192.0.2.150"),Ip("255.255.255.128")) &&
            !ConnectionHealth.SameNetwork(Ip("192.0.2.9"),Ip("192.0.2.12"),Ip("0.0.0.0")),"gateway selection");

        // The observed 1.7 second starvation followed a burst of missed replies.
        // Repeat a 3.6-second interruption with catch-up, including ring wraps.
        var feed=new PlaybackBuffer();
        feed.SetListening(true);
        var packet=new byte[480*4];
        Array.Fill(packet,(byte)42);
        var output=new byte[packet.Length];
        for(int i=0;i<399;i++) feed.Add(packet);
        Expect(!feed.Snapshot().Primed,"reserve warms up");
        feed.Add(packet);
        using var player=new PlaybackOutput(feed,_=>new Speaker());
        player.Update(Environment.TickCount64);
        feed.Read(output,0,output.Length);
        feed.Add(packet);
        Expect(player.StatusWhileWaiting()=="playing","protected playback during late read");
        bool exact=true;
        for(int rep=0;rep<5;rep++)
        {
            for(int i=0;i<360;i++)
            {
                feed.Read(output,0,output.Length);
                exact &= output.AsSpan().SequenceEqual(packet);
            }
            for(int i=0;i<360;i++) feed.Add(packet);
            for(int i=0;i<400;i++) { feed.Read(output,0,output.Length); feed.Add(packet); }
        }
        var b=feed.Snapshot();
        Expect(exact && b.Starved==0 && b.Trimmed==0 && b.Underruns==0,"five 3.6-second outages");
        // Recreate the block-count deltas around a live stall. Timestamps
        // are poll boundaries, not packet arrival times. Release each batch
        // together as a conservative approximation, using synthetic PCM.
        (int ms,int packets)[] schedule=[(359,38),(716,76),(1071,95),(1434,125),
            (4038,125),(4415,165),(4774,418),(5135,456),(5494,470),(5856,513),
            (6212,544),(6571,582),(6935,620),(7297,658),(7656,696)];
        var replay=new PlaybackBuffer();
        replay.SetListening(true);
        byte[] block=new byte[512*4];
        Array.Fill(block,(byte)42);
        for(int i=0;i<375;i++) replay.Add(block);
        int sent=0,played=0;
        foreach(var sample in schedule)
        {
            while(played+10<=sample.ms) { replay.Read(output,0,output.Length); played+=10; }
            while(sent<sample.packets) { replay.Add(block); ++sent; }
        }
        var result=replay.Snapshot();
        Expect(result.Underruns==0 && result.Trimmed==0 && result.Starved==0 &&
            result.Reads==765 && sent==696,"sampled outage and late delivery");
        feed.SetVolume(0);
        feed.Read(output,0,output.Length);
        Expect(output.All(x=>x==0),"immediate mute with four seconds queued");
        feed.SetVolume(50);
        feed.Read(output,0,output.Length);
        Expect(BitConverter.ToInt16(output)==0x2a2a/2,"immediate volume on queued samples");
        feed.Reset();
        Expect(feed.Listening && feed.Snapshot().Frames==0,"reserve survives reconnect, stale frames do not");
        feed.SetListening(false);
        for(int i=0;i<16;i++)feed.Add(packet);
        Expect(feed.Snapshot().Primed && !feed.Listening,"restore video delay");
        for(int i=0;i<16;i++)feed.Read(output,0,output.Length);
        Expect(player.StatusWhileWaiting()=="buffering","empty reserve is visible");
    }

    private static void AdaptiveChecks()
    {
        byte[] packet=new byte[480*4];
        var feed=new PlaybackBuffer();
        for(int i=0;i<16;i++) feed.Add(packet,i*10);
        feed.Add(packet,350);
        var b=feed.Snapshot();
        Expect(b.TargetMs==280 && b.Primed && b.Frames==8160 && b.Trims==0,"late arrival raises target without clearing audio");
        feed.Add(packet,2000);
        Expect(feed.Snapshot().TargetMs==480,"video adaptation bounded");
        feed.Reset();
        feed.Add(packet,62000);
        Expect(feed.Snapshot().TargetMs==440,"gradual target relaxation after stable interval");
        feed.SetListening(true);
        feed.Add(packet,0);
        feed.Add(packet,3600);
        Expect(feed.Snapshot().TargetMs==4350,"listening reserve protects against measured long gaps");
        feed.Add(packet,12000);
        Expect(feed.Snapshot().TargetMs==6000,"listening reserve bounded");
        feed.SetListening(false);
        feed.Add(packet,50000);
        Expect(feed.Snapshot().TargetMs==160,"mode switch forgets old jitter");
    }

    private static void PlaybackChecks()
    {
        var feed = new PlaybackBuffer();
        byte[] packet = new byte[480*4], rendered = new byte[packet.Length+2];
        for (int i=0; i<packet.Length; i+=4)
        {
            BitConverter.TryWriteBytes(packet.AsSpan(i), (short)12000);
            BitConverter.TryWriteBytes(packet.AsSpan(i+2), (short)-12000);
        }
        void Add(int n) { for (int i=0;i<n;++i) feed.Add(packet); }
        void Render() => feed.Read(rendered,1,packet.Length);
        Add(15);
        Render();
        Expect(rendered.All(x=>x==0) && feed.Snapshot().Frames==7200,"preroll survives a render request");
        Add(1);
        Render();
        Expect(BitConverter.ToInt16(rendered,1)==50 && BitConverter.ToInt16(rendered,3)==-50,"fade paired channels");
        Expect(BitConverter.ToInt16(rendered,961)==12000 && BitConverter.ToInt16(rendered,963)==-12000,"unity after 5 ms");
        bool continuous=true;
        for(int j=0;j<500;++j)
        {
            // Ten packets arrive together after a 100 ms delivery pause.
            for(int i=0;i<10;++i) { Render(); continuous &= rendered.AsSpan(1,packet.Length).SequenceEqual(packet); }
            Add(10);
        }
        var b=feed.Snapshot();
        Expect(continuous && b.Trimmed==0 && b.Underruns==0 && b.Frames==7200,"50 seconds of burst delivery");
        Add(18);
        b=feed.Snapshot();
        Expect(b.Trimmed==8160 && b.Trims==1 && b.Frames==7680,"only excess trimmed, queue stays primed");
        Render();
        Expect(rendered.AsSpan(1,packet.Length).SequenceEqual(packet),"no silence at a trim");
        for (int i=0;i<15;i++) Render();
        Expect(BitConverter.ToInt16(rendered,packet.Length-3)==0 && !feed.Snapshot().Primed,"fade out at exact boundary");
        Render(); Render(); Add(8); Render();
        b=feed.Snapshot();
        Expect(b.Underruns==1 && b.Starved==1920 && b.Frames==3840,"count one gap and exact missing frames");
        Add(8); Render();
        Expect(feed.Snapshot().Primed && BitConverter.ToInt16(rendered,1)==50,"reprime after starvation");
        Add(15);
        bool catchUp=true;
        for(int i=0;i<3000;i++)
        {
            Render();
            catchUp &= rendered.AsSpan(1,packet.Length).SequenceEqual(packet);
            Add(1);
        }
        b=feed.Snapshot();
        Expect(catchUp && b.Corrected>0 && b.Frames<=205*48 && b.Frames>=180*48 && b.Trims==1,
            "sustained excess drains smoothly without a hard trim or stereo mismatch");
        for(int i=0;i<12;++i) Render();
        long fast=b.Corrected;
        for(int i=0;i<1400;++i) { Render(); Add(1); }
        b=feed.Snapshot();
        Expect(b.Corrected<fast && b.Frames>=100*48 && b.Underruns==1,"shallow queue rebuilds gradually");
        // 1 kHz stereo with opposing polarities. Exercise correction across
        // ring wraps and check the largest sample step, including block seams.
        var tone=new PlaybackBuffer();
        byte[] sine=new byte[480*4];
        for(int i=0;i<480;i++)
        {
            short v=(short)Math.Round(12000*Math.Sin(i*Math.PI/24));
            BitConverter.TryWriteBytes(sine.AsSpan(i*4),v);
            BitConverter.TryWriteBytes(sine.AsSpan(i*4+2),(short)-v);
        }
        for(int i=0;i<28;i++) tone.Add(sine);
        int prior=0, maxStep=0, peak=0;
        bool paired=true;
        for(int i=0;i<500;i++)
        {
            tone.Read(rendered,1,packet.Length);
            for(int j=1;j<packet.Length;j+=4)
            {
                int value=BitConverter.ToInt16(rendered,j);
                paired &= value==-BitConverter.ToInt16(rendered,j+2);
                maxStep=Math.Max(maxStep,Math.Abs(value-prior));
                peak=Math.Max(peak,Math.Abs(value));
                prior=value;
            }
            tone.Add(sine);
        }
        Expect(tone.Snapshot().Corrected>0 && paired && peak==12000 && maxStep<1650,
            "tone stays continuous and stereo aligned during correction");
        feed.Reset(); Render();
        Expect(rendered.All(x=>x==0) && feed.Snapshot().Frames==0,"no old PCM after reconnect");
        Add(16);
        var speaker=new Speaker();
        int opens=0;
        using var output=new PlaybackOutput(feed,_=>++opens<5 ? throw new InvalidOperationException() : speaker);
        long now=Environment.TickCount64;
        for(int i=0;i<4;i++)
        {
            Expect(output.Update(now)=="reopening" && output.Failed,"output retry after device loss");
            now+=1000L<<i;
            Expect(output.Update(now-1)=="reopening" && !output.Failed && opens==i+1,"bounded output backoff");
        }
        Expect(output.Update(now)=="buffering" && opens==5,"recover beyond old three-reopen limit");
        Expect(output.Update(now+1)=="buffering","old callbacks cannot declare live");
        Render();
        Expect(output.Update(now+2)=="playing","new callback enables playback");
        Expect(output.Update(now+1801)=="reopening" && speaker.Closed,"stalled render closes only the speaker");
        Expect(Receiver.MixerBusy("arecord: main:831: audio open error: Device or resource busy")
            && !Receiver.MixerBusy("Permission denied") && !Receiver.MixerBusy("Device or resource busy")
            && !Receiver.MixerBusy("arecord: missing device"),"specific mixer contention only");
        Expect(!Receiver.RetryRecovery(false,0) && Receiver.RetryRecovery(true,3) && !Receiver.RetryRecovery(true,4),
            "bounded mixer recovery only after playback");
        Expect(Receiver.RemoteClosed("Connection closed by 127.0.0.1 port 22")
            && !Receiver.RemoteClosed("Host key verification failed."),"explicit remote close only");
        Expect(Receiver.StreamGraceMs==8000,"audio read grace");
        Expect(Receiver.RetryMs(200)==16000,"bounded retry interval");
        Expect(Receiver.Transient("Connection reset by peer") && Receiver.Transient("Connection timed out"),"network retry");
        Expect(!Receiver.Transient("Host key verification failed.") && !Receiver.Transient("Permission denied (publickey).")
               && !Receiver.Transient("Unknown error"),"no blind authentication or unknown retries");
        foreach(var phase in new[]{"connecting","reconnecting","buffering","reopening"})
        {
            var row=new Audio.Status(phase,40,0,true).Control(true);
            Expect(row.Enabled && row.On, "Stop available during "+phase);
        }
    }

    [STAThread]
    public static void Main(string[] args)
    {
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        Application.EnableVisualStyles();
        string channel="DragonFixture"+Guid.NewGuid().ToString("N");
        ControllerChecks(args.Length>1?args[1]:null);
        var s=new Settings("192.0.2.1", @"C:\fixture\identity", @"C:\fixture\hosts",channel,
            ["book"], ["lg"], ["old-tv"],@"C:\fixture\absent");
        var borders=Edge.Parse(["section: links","desktop:"," left(0,22) = old-tv(55,100)",
            "left(22,100) = book","up(3,53) = lg","book:","right = desktop","end"],s,"Desktop");
        Expect(borders.Length==3,"no reverse routes");
        var screen=new Rectangle(-1000,0,1000,1000);
        Expect(borders[0].Device=="legacy","legacy classification");
        Expect(!borders[0].Contains(-1000,220,screen),"end exclusive");
        Expect(borders[1].Contains(-1000,220,screen),"begin inclusive");
        Expect(!borders[1].Contains(-999,500,screen),"interior");
        Expect(borders[2].Contains(-970,0,screen),"top entry");
        Expect(!borders[2].Contains(-471,1,screen),"top interior");
        Expect(!borders[2].Contains(-470,0,screen),"top boundary");
        try
        {
            Edge.Parse(["section: links","desktop:","down(75,25) = lg"],s,"desktop");
            throw new Exception("inverted range accepted");
        }
        catch (InvalidDataException) { count++; }
        var paired=s with { BridgeScreen="fixture-bridge" };
        var current=Edge.Parse(["section: links","desktop:","left(0,2) = fixture-bridge",
            "left(2,78) = book","up(0,2) = FIXTURE-BRIDGE","end"],paired,"desktop");
        Expect(Edge.Directions(current.Where(e=>e.Device=="bridge"))=="Left 0–2%  ·  Top 0–2%","mapped corner");
        Expect(Edge.Directions(current.Where(e=>e.Device=="book"))=="Left 2–78%","book direction");
        Expect(Edge.Directions(borders.Where(e=>e.Device=="tv"))=="Top 3–53%","direct TV edge");
        Expect(Edge.Parse(["section: links","desktop:","left = old-tv","end"],
            s with { BridgeScreen="old-tv" },"desktop").Single().Device=="legacy","legacy stays separate");
        Expect(Edge.Parse(["section: links","desktop:","right = fixture-bridge","end"],s,"desktop")
            .Single().Device=="other","no implicit bridge mapping");
        var free=new HashSet<string>();
        Expect(Controller.Blocked(borders,false,false,free).Length==0,"open by default");
        Expect(Controller.Blocked(borders,false,true,free).SequenceEqual(borders),"Scroll Lock blocks every exit");
        Expect(Controller.Blocked(borders,true,false,free).SequenceEqual(borders),"manual lock blocks every exit");
        Expect(Controller.Blocked(borders,false,false,new HashSet<string>{"book"}).Single().Device=="book",
            "pause blocks one destination");
        string prefs=Path.Combine(Path.GetTempPath(),channel,"test-playback.json");
        Expect(PlaybackChoice.Load(prefs)==new PlaybackChoice(40,false),"first start defaults");
        var last=new PlaybackChoice(71,true);
        Expect(last.Save(prefs) && PlaybackChoice.Load(prefs)==last,"stored level and reserve");
        File.WriteAllText(prefs,"{");
        Expect(PlaybackChoice.Load(prefs)==new PlaybackChoice(40,false),"bad settings fallback");
        Expect(new PlaybackChoice(101,true).Save(prefs) && PlaybackChoice.Load(prefs)==new PlaybackChoice(40,false),
            "invalid level fallback");
        var command=Receiver.Command(s);
        Expect(command.ArgumentList.Contains("-oStrictHostKeyChecking=yes"),"SSH trust");
        Expect(command.ArgumentList.Contains("-C"),"lossless transport compression");
        Expect(command.ArgumentList.Contains("-oBatchMode=yes"),"no credential prompt");
        Expect(command.ArgumentList.Last().Contains("MixerCapture") &&
            command.ArgumentList.Last().Contains("hw:LGSIC,2 "),"mixer only");
        byte[] samples=[0,0,0,128,0,0,255,127], output=new byte[4];
        Expect(Receiver.ConvertBlock(samples,output,100)==32768,"peak");
        Expect(BitConverter.ToInt16(output)==-32768 && BitConverter.ToInt16(output,2)==32767,"stereo extremes");
        Receiver.ConvertBlock(samples,output,40);
        Expect(BitConverter.ToInt16(output)==-13107 && BitConverter.ToInt16(output,2)==13106,"gain");
        Receiver.ConvertBlock(samples,output,0);
        Expect(output.All(v=>v==0),"silence");
        var remote=new BookMonitor("test-book","192.0.2.1");
        Expect(remote.Valid && !(remote with {Alias="-oProxyCommand"}).Valid,"only host aliases");
        var ssh=remote.Command("192.0.2.2").ArgumentList;
        Expect(ssh.Contains("-oHostKeyAlias=192.0.2.1") && ssh.Contains("-oStrictHostKeyChecking=yes") &&
            ssh.Contains("-oHostName=192.0.2.2"),"alternate route requires original identity");
        Expect(LinkInfo.Speed(0)=="Disconnected" && LinkInfo.Speed(1000000000)=="1 Gbps","link labels");
        if(args.Length==2 && args[0]=="--probe-book"){
            var monitor=System.Text.Json.JsonSerializer.Deserialize<BookMonitor>(File.ReadAllText(args[1]))!;
            Console.WriteLine(monitor.Measure().GetAwaiter().GetResult()?.ToString() ?? "No Book sample");
        }
        ConnectChecks();
        PlaybackChecks();
        AdaptiveChecks();
        ReplayDelivery();
        var audio=new Audio(s);
        Expect(!audio.Read().Exists,"no listener");
        var prefix=@"Local\"+channel;
        using var status=MemoryMappedFile.CreateNew(prefix+"status",4096);
        using var writer=status.CreateViewAccessor();
        using var gain=MemoryMappedFile.CreateNew(prefix+"gain",4);
        using var level=gain.CreateViewAccessor();
        using var changed=new EventWaitHandle(false,EventResetMode.AutoReset,prefix+"apply-gain");
        using var stop=new EventWaitHandle(false,EventResetMode.AutoReset,prefix+"stop");
        using var mode=new EventWaitHandle(false,EventResetMode.ManualReset,prefix+"listen-mode");
        using var retry=new EventWaitHandle(false,EventResetMode.AutoReset,prefix+"reconnect");
        void PublishOffline(string error)
        {
            var b=Encoding.UTF8.GetBytes(System.Text.Json.JsonSerializer.Serialize(new {
                stream="offline",gain_control=true,blocks=2047,volume=71,listening=true,error,
                updated=DateTimeOffset.UtcNow.ToUnixTimeSeconds() })+"\0");
            writer.WriteArray(0,b,0,b.Length);
        }
        PublishOffline("Check TV mixer or SSH");
        using (var ctrl=new Controller(s,monitor:false))
        {
            Expect(!ctrl.State.Audio.On && ctrl.State.Audio.Enabled,"offline listener can retry");
            ctrl.ReconnectAudio();
            Expect(retry.WaitOne(0) && !stop.WaitOne(0),"offline reconnect reuses the receiver");
        }
        using (var ctrl=new Controller(s,monitor:false))
        {
            ctrl.Toggle("audio");
            Expect(retry.WaitOne(0) && !stop.WaitOne(0) && ctrl.State.Volume==71 &&
                ctrl.State.Reserve?.On==true,"retry switch keeps the offline receiver and its choices");
        }
        audio.SetListening(true);
        Expect(mode.WaitOne(0) && mode.WaitOne(0),"mode remains enabled");
        audio.SetListening(false);
        Expect(!mode.WaitOne(0),"mode disabled");
        audio.Signal("reconnect");
        Expect(retry.WaitOne(0) && !stop.WaitOne(0),"reconnect targets only the fixture");
        void Publish(long time)
        {
            var b=Encoding.UTF8.GetBytes("{\"stream\":\"playing\",\"gain_control\":true,\"blocks\":123,\"volume\":40,\"updated\":"+time+"}\0");
            writer.WriteArray(0,b,0,b.Length);
        }
        Publish(1000);
        Expect(!audio.Read().Playing,"stale status");
        Publish(DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        Expect(audio.Read()==new Audio.Status("playing",40,123,true),"live status");
        audio.Gain(119);
        Expect(changed.WaitOne(50) && level.ReadInt32(0)==100,"gain IPC");
        audio.Signal("stop");
        Expect(stop.WaitOne(50),"isolated Stop");
        if (args.Length==1)
        {
            // Render to an offscreen bitmap only. No window is shown or activated.
            using var ctrl=new Controller(s,monitor:false);
            using var network=new NetworkPanel(ctrl);
            network.CreateControl();
            network.SetLinks(new(100000000,-1,"Ethernet"),new(1000000000,0,"Ethernet"));
            foreach(Control child in network.Controls)
                Expect(network.ClientRectangle.Contains(child.Bounds),"network control outside panel");
            using var flyout=new Flyout(ctrl);
            flyout.Apply(new("Dragon Connect","Input sharing on  ·  TV bridge connected",new(true,true,"Live · 48 kHz stereo"),
                new(false,true,"Block all mapped edges"),new(false,true,"Paused  ·  Left 2–78%"),
                new(true,true,"Left 0–2%  ·  Top 0–2%"),"Windows default output",40,"",
                new(true,true,"Adaptive reserve · 4–6 s"),"TV under 1 ms",
                "111211111133111111211111!!11111232111111","4000 ms queued  ·  1 gap  ·  0 retries"));
            // Keep the local laptop label out of the public example.
            var laptop=flyout.Controls.OfType<CheckBox>().Single(row=>row.AccessibleDescription=="Paused  ·  Left 2–78%");
            laptop.Text=laptop.AccessibleName="Laptop";
            using var pixels=new Bitmap(flyout.Width,flyout.Height);
            flyout.DrawToBitmap(pixels,new Rectangle(Point.Empty,pixels.Size));
            // Hidden parents don't send WM_PRINT to their child HWNDs.
            foreach (Control child in flyout.Controls)
            {
                Expect(flyout.ClientRectangle.Contains(child.Bounds),"control outside panel");
                child.DrawToBitmap(pixels,child.Bounds);
            }
            pixels.Save(args[0],System.Drawing.Imaging.ImageFormat.Png);
        }
        Console.WriteLine($"PASS {count} checks");
    }
}
