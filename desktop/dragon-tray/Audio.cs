using System.Diagnostics;
using System.IO.MemoryMappedFiles;
using System.Text.Json;

namespace DragonTray;

// IPC only in the current Windows session. No SSH material crosses the tray boundary.
internal sealed class Audio(Settings settings)
{
    private string Name(string suffix) => @"Local\" + settings.AudioChannel + suffix;
    internal readonly record struct Status(string Stream, int Volume, long Blocks, bool Gain,
        bool? Listening=null, long Gaps=0, long Retries=0, double LastSignal=0, int Depth=0)
    {
        internal bool Playing => Stream == "playing";
        internal bool Active => Stream is "playing" or "connecting" or "buffering" or "reopening" or "reconnecting";
        internal bool Exists => Stream is not "stopped";
        // Older Dragon Controls sessions predate the reconnect event.
        internal bool CanRetryInPlace => Stream=="offline" && Listening.HasValue;
        internal Row Control(bool enabled)
        {
            string text = Stream switch {
                "playing" when Listening.HasValue && DateTimeOffset.UtcNow.ToUnixTimeSeconds()-LastSignal>3 => "Connected · TV is quiet",
                "playing" => "Live · 48 kHz stereo", "stopped" => "Off", "connecting" => "Connecting…",
                "reopening" => "Restoring output…", "reconnecting" => "Reconnecting to TV…",
                "offline" => "TV unavailable · retry", "unresponsive" => "Check audio controls",
                _ => "Buffering…" };
            return new(Active, enabled && (Active || Stream is "stopped" or "offline" or "unresponsive"), text);
        }
    }

    internal Status Read()
    {
        try
        {
            using var map = MemoryMappedFile.OpenExisting(Name("status"), MemoryMappedFileRights.Read);
            using var reader = map.CreateViewAccessor(0,4096,MemoryMappedFileAccess.Read);
            byte[] bytes = new byte[4096];
            reader.ReadArray(0,bytes,0,bytes.Length);
            int end = Array.IndexOf(bytes,(byte)0);
            if (end <= 0) return new("waiting",0,0,false);
            using var json = JsonDocument.Parse(bytes.AsMemory(0,end));
            var r = json.RootElement;
            if (DateTimeOffset.UtcNow.ToUnixTimeSeconds() - r.GetProperty("updated").GetDouble() > 6)
                return new("unresponsive",0,0,false);
            return new(r.GetProperty("stream").GetString() ?? "waiting",
                Math.Clamp(r.GetProperty("volume").GetInt32(),0,100),
                r.GetProperty("blocks").GetInt64(), r.TryGetProperty("gain_control",out var gain) && gain.GetBoolean(),
                r.TryGetProperty("listening",out var mode) ? mode.GetBoolean() : null,
                r.TryGetProperty("underruns",out var gaps) ? gaps.GetInt64() : 0,
                r.TryGetProperty("reconnects",out var retries) ? retries.GetInt64() : 0,
                r.TryGetProperty("last_signal",out var signal) ? signal.GetDouble() : 0,
                r.TryGetProperty("buffer_ms",out var depth) ? depth.GetInt32() : 0);
        }
        catch (FileNotFoundException) { return new("stopped",0,0,false); }
        catch (Exception e) when (e is IOException or JsonException or InvalidOperationException or
            KeyNotFoundException or FormatException or ArgumentException or UnauthorizedAccessException)
        {
            return new("waiting",0,0,false);
        }
    }

    internal bool TryReconnect()
    {
        if (!EventWaitHandle.TryOpenExisting(Name("reconnect"),out var handle)) return false;
        using (handle) return handle.Set();
    }
    internal void SetListening(bool enabled)
    {
        using var handle = EventWaitHandle.OpenExisting(Name("listen-mode"));
        if (enabled) handle.Set(); else handle.Reset();
    }
    internal void Signal(string request)
    {
        using var handle = EventWaitHandle.OpenExisting(Name(request));
        handle.Set();
    }
    internal void Gain(int percent)
    {
        using var map = MemoryMappedFile.OpenExisting(Name("gain"),MemoryMappedFileRights.Write);
        using var writer = map.CreateViewAccessor(0,4,MemoryMappedFileAccess.Write);
        writer.Write(0,Math.Clamp(percent,0,100));
        Signal("apply-gain");
    }
    internal void Start(int volume,bool listening=false)
    {
        var start = new ProcessStartInfo(Application.ExecutablePath) { UseShellExecute=false, CreateNoWindow=true,
            WorkingDirectory=AppContext.BaseDirectory };
        start.ArgumentList.Add("--listen");
        start.ArgumentList.Add("--volume");
        start.ArgumentList.Add(Math.Clamp(volume,0,100).ToString());
        if (listening) start.ArgumentList.Add("--reserve");
        using var child = Process.Start(start);
    }
}
