using System.Diagnostics;
using System.ComponentModel;
using System.Runtime.InteropServices;

namespace DragonTray;

internal sealed class Controller : IDisposable
{
    private readonly Settings settings;
    private readonly Audio audio;
    private readonly ConnectionHealth? health;
    private readonly CrossingGuard guard = new();
    private readonly System.Windows.Forms.Timer timer = new() { Interval=550 };
    private readonly HashSet<string> paused = [];
    private bool locked, running;
    private Edge[] links=[];
    private string message="";
    private int volume=40;
    private PlaybackChoice saved=new(40,false);
    private PlaybackChoice? pending;
    private long saveAfter;
    private string bookRoute="", tvRoute="";
    private long nextLayout, messageUntil, audioBusy;
    private long retryUntil;
    private static readonly Row Missing = new(false,false,"Checking…");
    internal Snapshot State {get;private set;} = new("Dragon Connect","Checking this PC",
        Missing,Missing,Missing,Missing,"",40,"");
    internal event Action? Changed;
    internal Controller(Settings cfg, bool monitor=true)
    {
        settings=cfg;
        if (monitor)
        {
            health=new ConnectionHealth();
            saved=PlaybackChoice.Load();
            volume=saved.Volume;
        }
        audio=new Audio(cfg);
        timer.Tick+=(_,_)=>Poll();
        timer.Start();
        Refresh();
    }

    private void Notice(string value)
    {
        message=value;
        messageUntil=Environment.TickCount64+6500;
    }
    private static bool CoreIsUp()
    {
        var cores=Process.GetProcessesByName("synergy-core");
        try
        {
            if (cores.Length!=1) return false;
            var path=cores[0].MainModule?.FileName;
            return path!=null && path.Contains(@"\Synergy Dragon\", StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception e) when (e is Win32Exception or InvalidOperationException) { return false; }
        finally { foreach (var p in cores) p.Dispose(); }
    }
    private void ReadLayout()
    {
        running=CoreIsUp();
        Edge[] current=[];
        if (running)
        {
            try
            {
                var config=new FileInfo(settings.Profile);
                if (!config.Exists || config.Name!="synergy-server.conf" || config.Length>65536)
                    throw new InvalidDataException();
                current=Edge.Parse(File.ReadLines(config.FullName),settings,Environment.MachineName);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or
                InvalidDataException or FormatException or OverflowException)
            { Notice("No readable Dragon layout. Pointer controls are off."); }
        }
        if (!links.SequenceEqual(current))
        {
            links=current;
            bookRoute=Edge.Directions(links.Where(l=>l.Device=="book"));
            tvRoute=Edge.Directions(links.Where(l=>l.Device is "tv" or "bridge"));
            paused.RemoveWhere(id=>!links.Any(l=>Destination(l)==id));
            if (links.Length==0) locked=false;
        }
        UpdateGuard();
    }
    private static string Destination(Edge e)=>e.Device=="bridge" ? "tv" : e.Device;
    private void UpdateGuard()
    {
        try { guard.Apply(links.Where(e=>locked || paused.Contains(Destination(e))).ToArray()); }
        catch (Win32Exception)
        {
            paused.Clear();
            locked=false;
            Notice("Windows couldn’t enable the pointer guard.");
        }
    }
    private Row Device(string id)
    {
        if (!links.Any(e=>Destination(e)==id))
        {
            if (id=="tv" && links.Any(e=>e.Device=="legacy"))
                return new(false,false,"Legacy route only");
            return new(false,false,running ? "No mapped edge" : "Waiting for input sharing");
        }
        if (locked) return new(false,false,"Locked to this PC");
        string route=id=="tv" ? tvRoute : bookRoute;
        return paused.Contains(id) ? new(false,true,"Paused  ·  "+route) : new(true,true,route);
    }
    internal bool NetworkOpen {get; set;}
    internal string TvAddress=>settings.TvAddress;
    internal string RouterLabel=>health?.Router??"Router unknown";
    internal string BridgeLabel=>health?.Recovering==true ? "Restoring bridge…" : health?.Bridge switch {
        true=>"Bridge connected", false=>"Bridge offline", _=>"Checking bridge…"
    };
    private void Poll()
    {
        long now=Environment.TickCount64;
        if (now>=nextLayout) { nextLayout=now+3000; ReadLayout(); }
        var status=audio.Read();
        if (retryUntil!=0)
        {
            if (now>=retryUntil) { retryUntil=0; Notice("The previous listener is still closing."); }
            else if (!status.Exists)
            {
                retryUntil=0;
                try { audio.Start(volume,(pending ?? saved).Listening); audioBusy=now+1100; }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Win32Exception)
                { Notice("Check the local audio receiver."); }
            }
        }
        if (now>=audioBusy && status.Exists && status.Stream is not ("waiting" or "unresponsive")) volume=status.Volume;
        if (health!=null && status.Active && status.Listening is bool mode && now>=audioBusy)
        {
            var choice=new PlaybackChoice(status.Volume,mode);
            if (choice==saved) pending=null;
            else if (pending!=choice) { pending=choice; saveAfter=now+1200; }
            else if (now>=saveAfter) SaveChoice();
        }
        var a=status.Control(now>=audioBusy && retryUntil==0);
        var l=new Row(locked,running && links.Length>0,locked ? "Pointer stays on this PC" :
            links.Length>0 ? "Block all mapped edges" : "No mapped edges");
        health?.Poll(settings.TvAddress,status.Active || NetworkOpen,now);
        string link=!running ? "Input sharing offline" : health?.Recovering==true ?
            "Input sharing on  ·  Restoring TV bridge…" : health?.Bridge switch {
            true => "Input sharing on  ·  TV bridge connected",
            false => "Input sharing on  ·  TV bridge offline",
            _ => "Input sharing on  ·  Checking TV bridge"
        };
        bool listen=status.Listening==true;
        var reserve=new Row(listen,status.Active && status.Listening.HasValue && now>=audioBusy,
            listen ? "Adaptive reserve · 4–6 s" : "Use 4–6 s for audio only");
        string network=status.Active || NetworkOpen ? health?.Summary ?? "Checking TV…" : "TV audio off";
        string stats=status.Active ? $"{status.Depth} ms queued  ·  {status.Gaps} {(status.Gaps==1 ? "gap" : "gaps")}  ·  {status.Retries} {(status.Retries==1 ? "retry" : "retries")}" :
            "Connection checks start with audio";
        var next = new Snapshot("Dragon Connect",link,
            a,l,Device("book"),Device("tv"),"Windows default output",volume,now<messageUntil ? message : "",
            reserve,network,health?.History ?? "",stats,status.CanRetryInPlace);
        if (next!=State) { State=next; Changed?.Invoke(); }
    }
    internal void Refresh() { nextLayout=0; Poll(); }
    internal void Toggle(string id)
    {
        if (id=="reserve")
        {
            if (State.Reserve is not { Enabled:true } reserve) return;
            try { audio.SetListening(!reserve.On); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or
                WaitHandleCannotBeOpenedException or InvalidOperationException)
            { Notice("Listening mode is unavailable."); }
            return;
        }
        if (id=="audio") { HandleAudio(); return; }
        Refresh();
        if (id=="lock" && State.Lock.Enabled) locked=!locked;
        else if ((id=="book" && State.Book.Enabled) || (id=="tv" && State.Tv.Enabled))
        {
            if (!paused.Add(id)) paused.Remove(id);
        }
        else return;
        UpdateGuard();
        Poll();
    }
    private void HandleAudio()
    {
        if (Environment.TickCount64<audioBusy) return;
        try
        {
            var s=audio.Read();
            if (!s.Exists) audio.Start(volume,(pending ?? saved).Listening);
            else if (s.CanRetryInPlace)
            {
                if (!audio.TryReconnect()) Notice("Audio reconnect unavailable.");
            }
            else if (s.Stream=="offline")
            {
                audio.Signal("stop");
                retryUntil=Environment.TickCount64+6000;
            }
            else if (s.Active || s.Stream=="unresponsive") audio.Signal("stop");
            audioBusy=Environment.TickCount64+900;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or
            WaitHandleCannotBeOpenedException or Win32Exception or InvalidOperationException)
        { Notice("Check the local audio receiver."); }
        Poll();
    }
    internal void SetVolume(int value)
    {
        try
        {
            var current=audio.Read();
            if (!current.Active || !current.Gain) { Notice("Volume needs the current receiver."); Poll(); return; }
            volume=Math.Clamp(value,0,100);
            audio.Gain(volume);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or
            WaitHandleCannotBeOpenedException or InvalidOperationException)
        { Notice("Audio volume is unavailable."); Poll(); }
    }
    internal void ReconnectAudio()
    {
        if (!State.CanReconnect) return;
        try
        {
            if (audio.TryReconnect()) audioBusy=Environment.TickCount64+900;
            else Notice("Audio reconnect unavailable.");
            Poll();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or
            WaitHandleCannotBeOpenedException or InvalidOperationException)
        { Notice("Audio reconnect unavailable."); Poll(); }
    }

    internal void OpenAudio()
    {
        try { using var mixer=Process.Start(new ProcessStartInfo("ms-settings:apps-volume") {UseShellExecute=true}); }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
        { Notice("Windows volume mixer is unavailable."); Poll(); }
    }

    internal void OpenDragon()
    {
        try
        {
            var guis=Process.GetProcessesByName("synergy-dragon-gui");
            try
            {
                foreach (var p in guis)
                {
                    var w=p.MainWindowHandle;
                    if (w==0) continue;
                    if (IsIconic(w)) ShowWindowAsync(w,9);
                    SetForegroundWindow(w);
                    return;
                }
                if (guis.Length>0) { Notice("Dragon is already opening."); Poll(); return; }
            }
            finally { foreach (var p in guis) p.Dispose(); }
            string path=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                "Synergy Dragon","synergy-dragon-gui-launcher.exe");
            using var launched=Process.Start(new ProcessStartInfo(path) {UseShellExecute=false});
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or IOException)
        { Notice("Unable to open Dragon."); Poll(); }
    }
    private void SaveChoice()
    {
        if (pending==null) return;
        if (pending.Save()) { saved=pending; pending=null; }
        else { Notice("Couldn’t save playback preferences."); saveAfter=Environment.TickCount64+60000; }
    }
    internal void AllowCrossings()
    {
        locked=false;
        paused.Clear();
        UpdateGuard();
        Poll();
    }
    internal void Quit() { timer.Stop(); guard.Dispose(); SaveChoice(); }
    public void Dispose() { Quit(); timer.Dispose(); }
    [DllImport("user32.dll")] private static extern bool IsIconic(nint window);
    [DllImport("user32.dll")] private static extern bool ShowWindowAsync(nint window,int action);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(nint window);
}
