using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace DragonTray;

// One bounded probe at a time. Only the configured TV and the gateway on its
// local interface. No device discovery, persistence or control of Synergy.
internal sealed class ConnectionHealth
{
    internal readonly record struct Sample(bool? Bridge, int? Tv, int? Router);
    private Task<Sample>? pending;
    private long next;
    private bool monitoring;
    internal bool? Bridge { get; private set; }
    private long? missingSince;
    internal bool Recovering=>missingSince.HasValue;
    internal void ObserveBridge(bool? connected,long now)
    {
        bool wasConnected=Bridge==true;
        Bridge=connected;
        if(connected!=true && (wasConnected || Recovering)){
            missingSince??=now;
            if(now-missingSince<5000)return;
        }
        missingSince=null;
    }
    internal string History { get; private set; } = "";
    internal string Router {get;private set;}="Router pending";
    internal string Summary { get; private set; } = "Checking connection…";

    internal static string Describe(int? tv, int? router) => (tv,router) switch {
        (null,_) => "TV response unknown",
        (<0,<0) => "TV and router missed",
        (<0,>=0) => "TV missed · router OK",
        (<0,_) => "No TV reply",
        (_,<0) => "TV OK · router missed",
        (0,_) => "TV under 1 ms",
        _ => $"TV {tv} ms"
    };

    internal void Record(Sample sample)
    {
        ObserveBridge(sample.Bridge,Environment.TickCount64);
        Router=sample.Router switch {null=>"Router unknown",<0=>"Router missed",0=>"Router <1 ms",_=>$"Router {sample.Router} ms"};
        Summary=Describe(sample.Tv,sample.Router);
        char tick=sample.Tv switch { null => '?', <0 => '!', <10 => '1', <50 => '2', <120 => '3', _ => '4' };
        History=(History.Length>=40 ? History[1..] : History)+tick;
    }

    internal void Poll(string address, bool active, long now)
    {
        if (monitoring!=active)
        {
            monitoring=active;
            History="";
            Router="Router pending";
            next=0;
            Summary="Checking connection…";
        }
        if (pending!=null)
        {
            if (!pending.IsCompleted) return;
            // A disappearing adapter must never take down the controls.
            Sample result=pending.IsCompletedSuccessfully ? pending.Result : default;
            _=pending.Exception;
            pending=null;
            if (active) Record(result);
            else ObserveBridge(result.Bridge,now);
        }
        if (now<next) return;
        next=now+(active ? 1000 : 5000);
        pending=Task.Run(()=>Measure(address,active));
    }

    private static async Task<int?> Probe(IPAddress? ip)
    {
        if (ip==null) return null;
        try
        {
            using var ping=new Ping();
            var result=await ping.SendPingAsync(ip,400).ConfigureAwait(false);
            return result.Status==IPStatus.Success ? (int)result.RoundtripTime : -1;
        }
        catch (Exception e) when (e is PingException or SocketException or InvalidOperationException
            or UnauthorizedAccessException or NotSupportedException) { return null; }
    }

    internal static bool SameNetwork(IPAddress a,IPAddress b,IPAddress mask)
    {
        var x=a.GetAddressBytes(); var y=b.GetAddressBytes(); var m=mask.GetAddressBytes();
        if (x.Length!=4 || y.Length!=4 || m.Length!=4 || mask.Equals(IPAddress.Any)) return false;
        for (int i=0;i<4;++i) if ((x[i]&m[i])!=(y[i]&m[i])) return false;
        return true;
    }

    private static IPAddress? Gateway(IPAddress tv)
    {
        foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (nic.OperationalStatus!=OperationalStatus.Up) continue;
            var properties=nic.GetIPProperties();
            if (!properties.UnicastAddresses.Any(a=>a.Address.AddressFamily==AddressFamily.InterNetwork &&
                SameNetwork(a.Address,tv,a.IPv4Mask))) continue;
            var gateway=properties.GatewayAddresses.Select(g=>g.Address)
                .FirstOrDefault(a=>a.AddressFamily==AddressFamily.InterNetwork && !a.Equals(IPAddress.Any));
            if (gateway!=null) return gateway;
        }
        return null;
    }

    private static async Task<Sample> Measure(string address,bool active)
    {
        if (!IPAddress.TryParse(address,out var tv) || tv.AddressFamily!=AddressFamily.InterNetwork)
            return default;
        bool? bridge=null;
        IPAddress? gateway=null;
        try
        {
            bridge=IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpConnections().Any(c=>
                c.State==TcpState.Established && c.LocalEndPoint.Port==24802 &&
                c.RemoteEndPoint.Address.MapToIPv4().Equals(tv) &&
                (c.RemoteEndPoint.Address.AddressFamily==AddressFamily.InterNetwork || c.RemoteEndPoint.Address.IsIPv4MappedToIPv6));
            if (active) gateway=Gateway(tv);
        }
        catch (Exception e) when (e is NetworkInformationException or SocketException or
            InvalidOperationException or UnauthorizedAccessException or NotSupportedException) { }
        if (!active) return new(bridge,null,null);
        var target=Probe(tv);
        var router=Probe(gateway);
        return new(bridge,await target,await router);
    }
}
