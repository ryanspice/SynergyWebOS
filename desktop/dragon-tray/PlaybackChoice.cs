using System.Text.Json;

namespace DragonTray;

// Remember playback preferences only. Starting the tray never starts audio.
internal sealed record PlaybackChoice(int Volume, bool Listening)
{
    private static string Location => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Dragon Connect","playback.json");

    internal static PlaybackChoice Load(string? path=null)
    {
        try
        {
            var file=new FileInfo(path ?? Location);
            if (file.Exists && file.Length<=1024 &&
                JsonSerializer.Deserialize<PlaybackChoice>(File.ReadAllBytes(file.FullName))
                    is { Volume: >=0 and <=100 } choice) return choice;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { }
        return new(40,false);
    }

    internal bool Save(string? path=null)
    {
        try
        {
            var file=path ?? Location;
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            string temp=file+"."+Environment.ProcessId+".tmp";
            File.WriteAllBytes(temp,JsonSerializer.SerializeToUtf8Bytes(this));
            File.Move(temp,file,true);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }
}
