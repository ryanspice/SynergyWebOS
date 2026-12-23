using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace DragonTray;

// Filter only moves onto a mapped outer edge. No keystrokes, clicks, injection,
// stored coordinates, firewall changes, or writes to Dragon's generated files.
internal readonly record struct Edge(string Side, double Start, double End, string Device)
{
    internal bool Contains(int x, int y, Rectangle area)
    {
        bool horizontal = Side is "up" or "down";
        bool onEdge = Side switch {
            "left" => x <= area.Left, "right" => x >= area.Right - 1,
            "up" => y <= area.Top, "down" => y >= area.Bottom - 1, _ => false };
        if (!onEdge) return false;
        double position = horizontal ? (x - area.Left) * 100d / area.Width :
                                       (y - area.Top) * 100d / area.Height;
        return position >= Start && position < End;
    }

    private static readonly Regex Link = new(
        @"^\s*(up|down|left|right)(?:\(([\d.]+),\s*([\d.]+)\))?\s*=\s*([A-Za-z0-9._-]+)(?:\([\d.]+,\s*[\d.]+\))?\s*$",
        RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

    internal static string Directions(IEnumerable<Edge> routes)
    {
        static string Describe(Edge e)
        {
            string side=e.Side switch { "up"=>"Top", "down"=>"Bottom", "left"=>"Left", _=>"Right" };
            if (e.Start==0 && e.End==100) return side+" edge";
            return $"{side} {e.Start:0.##}–{e.End:0.##}%";
        }
        return string.Join("  ·  ",routes.Select(Describe));
    }

    internal static Edge[] Parse(IEnumerable<string> lines, Settings cfg, string primary)
    {
        bool links=false, mine=false;
        var routes=new List<Edge>();
        bool Is(string[] list,string s) => list.Contains(s,StringComparer.OrdinalIgnoreCase);
        foreach (var raw in lines)
        {
            string line=raw.Split('#',2)[0].Trim();
            if (line.Length==0) continue;
            if (line=="section: links") { links=true; mine=false; continue; }
            if (!links) continue;
            if (line=="end") break;
            if (line.EndsWith(':')) {
                mine=line[..^1].Equals(primary,StringComparison.OrdinalIgnoreCase);
                continue;
            }
            if (!mine) continue;
            var match=Link.Match(line);
            if (!match.Success) throw new InvalidDataException("Unknown link format");
            var g=match.Groups;
            double Read(int i,double fallback) => !g[i].Success ? fallback :
                double.Parse(g[i].Value,NumberStyles.AllowDecimalPoint,CultureInfo.InvariantCulture);
            double lo=Read(2,0), hi=Read(3,100);
            if (lo<0 || hi>100 || hi<=lo) throw new InvalidDataException("Invalid link interval");
            string id=g[4].Value;
            var kind=Is(cfg.LegacyNames,id) ? "legacy" : Is(cfg.BookNames,id) ? "book" :
                     Is(cfg.TvNames,id) ? "tv" :
                     id.Equals(cfg.BridgeScreen,StringComparison.OrdinalIgnoreCase) ? "bridge" : "other";
            routes.Add(new Edge(g[1].Value,lo,hi,kind));
        }
        return routes.ToArray();
    }
}

internal sealed class CrossingGuard : IDisposable
{
    private delegate nint MouseProc(int code, nint message, nint data);
    private readonly MouseProc callback;
    private nint handle;
    private Edge[] blocked = [];
    private Rectangle desktop;
    public CrossingGuard() => callback=OnMouse;
    internal void Apply(Edge[] edges)
    {
        if (edges.Length==0) { Dispose(); return; }
        desktop=SystemInformation.VirtualScreen;
        blocked=edges;
        if (handle!=0) return;
        handle=SetWindowsHookExW(14,callback,GetModuleHandleW(null),0);
        if (handle==0) {
            blocked=[];
            throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
        }
    }
    private nint OnMouse(int code,nint message,nint data)
    {
        const int MouseMove=0x200;
        if (code>=0 && message==MouseMove && data!=0 && (Marshal.ReadInt32(data,12)&1)==0)
        {
            int x=Marshal.ReadInt32(data), y=Marshal.ReadInt32(data,4);
            foreach (var edge in blocked)
                if (edge.Contains(x,y,desktop)) return 1;
        }
        return CallNextHookEx(handle,code,message,data);
    }
    public void Dispose()
    {
        blocked=[];
        if (handle!=0 && UnhookWindowsHookEx(handle)) handle=0;
    }
    [DllImport("user32.dll",SetLastError=true)]
    private static extern nint SetWindowsHookExW(int id,MouseProc callback,nint module,uint thread);
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode)]
    private static extern nint GetModuleHandleW(string? name);
    [DllImport("user32.dll")]
    private static extern bool UnhookWindowsHookEx(nint hook);
    [DllImport("user32.dll")]
    private static extern nint CallNextHookEx(nint hook,int code,nint msg,nint wParam);
}
