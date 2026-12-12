using System.Text.Json;

namespace DragonTray;

internal record Row(bool On, bool Enabled, string Detail);
internal record Snapshot(string Heading, string Detail, Row Audio, Row Lock, Row Book, Row Tv,
    string AudioDevice, int Volume, string Message);
internal record Settings(string TvAddress, string IdentityPath, string HostKeysPath, string AudioChannel,
    string[] BookNames, string[] TvNames, string[] LegacyNames, string Profile);

internal static class Program
{
    internal const string Key = @"Local\DragonControls.v1";
    [STAThread]
    private static void Main(string[] args)
    {
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        try
        {
            string path = Path.Combine(AppContext.BaseDirectory,"settings.json");
            var settings = JsonSerializer.Deserialize<Settings>(File.ReadAllBytes(path))
                ?? throw new InvalidDataException("Missing settings");
            if (args.Contains("--stop-audio"))
            {
                if (EventWaitHandle.TryOpenExisting(@"Local\"+settings.AudioChannel+"stop",out var stop))
                    using (stop) stop.Set();
                return;
            }
            if (args.Contains("--listen"))
            {
                var i=Array.IndexOf(args,"--volume");
                int level=i>=0 && i+1<args.Length && int.TryParse(args[i+1],out var vol)
                    ? Math.Clamp(vol,0,100) : 40;
                Receiver.Run(settings,level);
                return;
            }
            if (args.Contains("--start-audio"))
            {
                var audio=new Audio(settings);
                if (!audio.Read().Exists) audio.Start(40);
            }
            using var mutex = new Mutex(true, Key, out bool owner);
            using var show = new EventWaitHandle(false, EventResetMode.AutoReset, Key + ".show");
            if (!owner) { show.Set(); return; }
            using var model = new Controller(settings);
            using var shell = new TrayShell(model);
            using var wake = new System.Windows.Forms.Timer {Interval = 100};
            wake.Tick += (_,_) => { if (show.WaitOne(0)) shell.ShowPanel(); };
            wake.Start();
            if (args.Contains("--show")) show.Set();
            Application.Run(shell);
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException)
        {
            MessageBox.Show("Check the local settings.json next to DragonControls.exe.",
                "Dragon controls",MessageBoxButtons.OK,MessageBoxIcon.Warning);
        }
    }
}
