using System.Diagnostics;
using System.IO.MemoryMappedFiles;
using System.Text.Json;

namespace DragonTray;

// IPC only in the current Windows session. No SSH material crosses the tray boundary.
internal sealed class Audio(Settings settings)
{
    private string Name(string suffix) => @"Local\" + settings.AudioChannel + suffix;
    internal readonly record struct Status(string Stream, int Volume, long Blocks, bool Gain)
    {
        internal bool Playing => Stream == "playing";
        internal bool Exists => Stream is not "stopped";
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
                r.GetProperty("blocks").GetInt64(), r.TryGetProperty("gain_control",out var gain) && gain.GetBoolean());
        }
        catch (FileNotFoundException) { return new("stopped",0,0,false); }
        catch (Exception e) when (e is IOException or JsonException or InvalidOperationException or
            KeyNotFoundException or FormatException or ArgumentException or UnauthorizedAccessException)
        {
            return new("waiting",0,0,false);
        }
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
    internal void Start(int volume)
    {
        var start = new ProcessStartInfo(Application.ExecutablePath) { UseShellExecute=false, CreateNoWindow=true,
            WorkingDirectory=AppContext.BaseDirectory };
        start.ArgumentList.Add("--listen");
        start.ArgumentList.Add("--volume");
        start.ArgumentList.Add(Math.Clamp(volume,0,100).ToString());
        using var child = Process.Start(start);
    }
}
