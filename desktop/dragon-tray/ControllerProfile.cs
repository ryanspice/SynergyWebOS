using System.Runtime.InteropServices;

namespace DragonTray;

// One Windows controller slot. Zones are percentages: left X, left Y, right X, right Y.
internal sealed record PadProfile(bool ToTv,int[] Zones)
{
    internal static PadProfile Default => new(true,[0,0,0,0]);
}

// controllers.cfg is shared with the input bridge, which re-reads it while running.
internal static class ControllerProfile
{
    internal const int Slots=4, MaxZone=95;
    internal static string FilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"DragonConnect","controllers.cfg");

    internal static PadProfile[] Defaults() => [.. Enumerable.Range(0,Slots).Select(_=>PadProfile.Default)];

    internal static string Format(PadProfile[] pads) => "v1\n"+string.Concat(pads.Select((p,i)=>
        $"{i} {(p.ToTv?"tv":"pc")} {string.Join(' ',p.Zones)}\n"));

    internal static PadProfile[]? Parse(string text)
    {
        var lines=text.Split('\n').Select(line=>line.TrimEnd('\r',' ')).ToArray();
        if(text.Length>1024 || lines[0]!="v1")return null;
        var pads=Defaults();
        var seen=new HashSet<int>();
        foreach(var line in lines.Skip(1).Where(line=>line.Length>0))
        {
            var parts=line.Split(' ',StringSplitOptions.RemoveEmptyEntries);
            if(parts.Length!=6 || !int.TryParse(parts[0],out int slot) || slot is <0 or >=Slots ||
                !seen.Add(slot) || parts[1] is not ("tv" or "pc"))return null;
            var zones=new int[4];
            for(int i=0;i<4;i++)
                if(!int.TryParse(parts[i+2],out zones[i]) || zones[i] is <0 or >MaxZone)return null;
            pads[slot]=new(parts[1]=="tv",zones);
        }
        return pads;
    }

    internal static PadProfile[]? Load(string path)
    {
        try { return File.Exists(path) ? Parse(File.ReadAllText(path)) : Defaults(); }
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException) { return null; }
    }

    internal static void Save(string path,PadProfile[] pads)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string draft=path+".new";
        File.WriteAllText(draft,Format(pads));
        File.Move(draft,path,true);
    }

    // The smallest zone that covers every rest sample, plus a small margin.
    internal static int[] Measure(IEnumerable<int[]> samples)
    {
        var peak=new int[4];
        foreach(var sample in samples)
            for(int i=0;i<4;i++)peak[i]=Math.Max(peak[i],Math.Min(Math.Abs(sample[i]),32767));
        return [.. peak.Select(value=>Math.Min(MaxZone,(int)Math.Ceiling(value*100/32767.0)+7))];
    }

    internal static int[]? Read(int slot)
    {
        if(XInputGetState((uint)slot,out var state)!=0)return null;
        return [state.LeftX,state.LeftY,state.RightX,state.RightY];
    }

    [StructLayout(LayoutKind.Sequential)]
    struct PadState
    {
        public uint Packet;
        public ushort Buttons;
        public byte LeftTrigger,RightTrigger;
        public short LeftX,LeftY,RightX,RightY;
    }
    [DllImport("xinput9_1_0.dll")]
    static extern uint XInputGetState(uint slot,out PadState state);
}
