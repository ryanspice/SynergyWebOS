using System.Diagnostics;
using System.ComponentModel;
using System.Runtime.InteropServices;

namespace DragonTray;

internal sealed class Controller : IDisposable
{
    private readonly Settings settings;
    private readonly Audio audio;
    private readonly CrossingGuard guard = new();
    private readonly System.Windows.Forms.Timer timer = new() { Interval=550 };
    private readonly HashSet<string> paused = [];
    private bool locked, running;
    private Edge[] links=[];
    private string message="";
    private int volume=40;
    private long nextLayout, messageUntil, audioBusy;
    private long retryUntil;
    private static readonly Row Missing = new(false,false,"Checking…");
    internal Snapshot State {get;private set;} = new("Dragon controls","Checking this PC",
        Missing,Missing,Missing,Missing,"",40,"");
    internal event Action? Changed;
    internal Controller(Settings cfg)
    {
        settings=cfg;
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
            paused.RemoveWhere(id=>!links.Any(l=>l.Device==id));
            if (links.Length==0) locked=false;
        }
        UpdateGuard();
    }
    private void UpdateGuard()
    {
        try { guard.Apply(links.Where(e=>locked || paused.Contains(e.Device)).ToArray()); }
        catch (Win32Exception)
        {
            paused.Clear();
            locked=false;
            Notice("Windows couldn’t enable the pointer guard.");
        }
    }
    private Row Device(string id)
    {
        if (!links.Any(e=>e.Device==id))
        {
            if (id=="tv" && links.Any(e=>e.Device=="legacy"))
                return new(false,false,"Legacy only · Dragon needed");
            return new(false,false,running ? "No Dragon route" : "Waiting for Dragon");
        }
        if (locked) return new(false,false,"Locked to this PC");
        return paused.Contains(id) ? new(false,true,"Pointer entry paused") :
                                     new(true,true,"Pointer entry allowed");
    }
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
                try { audio.Start(volume); audioBusy=now+1100; }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Win32Exception)
                { Notice("Check the local audio receiver."); }
            }
        }
        if (now>=audioBusy && status.Exists && status.Stream is not ("waiting" or "unresponsive")) volume=status.Volume;
        var text=status.Stream switch {
            "playing"=>"Live · 48 kHz stereo", "stopped"=>"Off", "connecting"=>"Connecting…",
            "reopening"=>"Restoring output…", "offline"=>"Offline · retry",
            "unresponsive"=>"Check audio controls", _=>"Buffering…" };
        var a=new Row(status.Playing, now>=audioBusy && retryUntil==0 && status.Stream is "playing" or "stopped" or "offline",text);
        var l=new Row(locked,running && links.Length>0,locked ? "Pointer stays on this PC" :
            links.Length>0 ? "Block all mapped edges" : "No mapped edges");
        var next = new Snapshot("Dragon controls",running ? "This PC  ·  Dragon running" : "Dragon core is offline",
            a,l,Device("book"),Device("tv"),"Windows default output",volume,now<messageUntil ? message : "");
        if (next!=State) { State=next; Changed?.Invoke(); }
    }
    internal void Refresh() { nextLayout=0; Poll(); }
    internal void Toggle(string id)
    {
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
            if (!s.Exists) audio.Start(volume);
            else if (s.Stream=="offline")
            {
                audio.Signal("stop");
                retryUntil=Environment.TickCount64+6000;
            }
            else if (s.Playing) audio.Signal("stop");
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
            if (!current.Playing || !current.Gain) { Notice("Volume needs the current receiver."); Poll(); return; }
            volume=Math.Clamp(value,0,100);
            audio.Gain(volume);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or
            WaitHandleCannotBeOpenedException or InvalidOperationException)
        { Notice("Audio volume is unavailable."); Poll(); }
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
    internal void Quit() { timer.Stop(); guard.Dispose(); }
    public void Dispose() { Quit(); timer.Dispose(); }
    [DllImport("user32.dll")] private static extern bool IsIconic(nint window);
    [DllImport("user32.dll")] private static extern bool ShowWindowAsync(nint window,int action);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(nint window);
}
