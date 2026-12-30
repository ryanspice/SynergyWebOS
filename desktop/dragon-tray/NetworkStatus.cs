using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;

namespace DragonTray;

internal record LinkInfo(long Ethernet, long Wireless, string Input)
{
    internal static string Speed(long speed) => speed switch {
        <0 => "Unavailable", 0 => "Disconnected",
        >=1000000000 => $"{speed/1e9:0.##} Gbps",
        _ => $"{speed/1e6:0.#} Mbps"
    };

    internal static LinkInfo Local(string tv)
    {
        var adapters=NetworkInterface.GetAllNetworkInterfaces();
        long SpeedOf(NetworkInterfaceType kind) => adapters.Where(n=>n.NetworkInterfaceType==kind &&
            !n.Description.Contains("Virtual",StringComparison.OrdinalIgnoreCase) &&
            !n.Description.Contains("Hyper-V",StringComparison.OrdinalIgnoreCase))
            .Select(n=>n.OperationalStatus==OperationalStatus.Up ? n.Speed : 0L).DefaultIfEmpty(-1L).Max();
        string path="No route";
        if(IPAddress.TryParse(tv,out var address) && address.AddressFamily==AddressFamily.InterNetwork) try
        {
            using var socket=new Socket(AddressFamily.InterNetwork,SocketType.Dgram,ProtocolType.Udp);
            socket.Connect(address,24802); // destination lookup only, no datagram sent
            var local=((IPEndPoint)socket.LocalEndPoint!).Address;
            var type=adapters.FirstOrDefault(n=>n.GetIPProperties().UnicastAddresses.Any(u=>u.Address.Equals(local)))?.NetworkInterfaceType;
            path=type switch {NetworkInterfaceType.Ethernet=>"Ethernet", NetworkInterfaceType.Wireless80211=>"Wi-Fi", _=>"Other route"};
        }
        catch(SocketException){ /* no route while an adapter is changing */ }
        return new(SpeedOf(NetworkInterfaceType.Ethernet),SpeedOf(NetworkInterfaceType.Wireless80211),path);
    }
}

// Opt in with the existing OpenSSH alias plus its already trusted known_hosts
// address. DNS may suggest a new address but can never establish identity.
internal record BookMonitor(string Alias,string TrustedAddress)
{
    internal static BookMonitor? Load()
    {
        var file=Path.Combine(AppContext.BaseDirectory,"book-monitor.json");
        if(!File.Exists(file)||new FileInfo(file).Length>512)return null;
        var cfg=JsonSerializer.Deserialize<BookMonitor>(File.ReadAllText(file));
        return cfg?.Valid==true ? cfg : null;
    }

    internal bool Valid => Alias is {Length:>0 and <=63} && char.IsAsciiLetterOrDigit(Alias[0]) &&
        Alias.All(c=>char.IsAsciiLetterOrDigit(c)||c=='-') &&
        IPAddress.TryParse(TrustedAddress,out var ip) && ip.AddressFamily==AddressFamily.InterNetwork &&
        ip.ToString()==TrustedAddress;

    internal const string Query="""
        $ErrorActionPreference='Stop'
        $ProgressPreference='SilentlyContinue'
        $n=[Net.NetworkInformation.NetworkInterface]::GetAllNetworkInterfaces()
        function rate($type){
          $a=@($n|Where-Object {$_.NetworkInterfaceType -eq $type -and $_.Description -notmatch 'Virtual|Hyper-V'})
          if(!$a.Count){return -1}
          $up=@($a|Where-Object OperationalStatus -eq Up)
          if(!$up.Count){return 0}
          return ($up|Measure-Object -Property Speed -Maximum).Maximum
        }
        $path='Offline'
        $peer=($env:SSH_CONNECTION -split ' ')[0]
        $flows=[Net.NetworkInformation.IPGlobalProperties]::GetIPGlobalProperties().GetActiveTcpConnections()
        foreach($f in $flows){
          if($f.RemoteEndPoint.Port -ne 24800 -or $f.State -ne 'Established' -or $f.RemoteEndPoint.Address.MapToIPv4().ToString() -ne $peer){continue}
          foreach($nic in $n){
            if($nic.GetIPProperties().UnicastAddresses.Address -contains $f.LocalEndPoint.Address){
              $path=switch($nic.NetworkInterfaceType.ToString()){'Ethernet'{'Ethernet'} 'Wireless80211'{'Wi-Fi'} default{'Other'}}
            }
          }
        }
        [pscustomobject]@{Ethernet=(rate Ethernet);Wireless=(rate Wireless80211);Input=$path}|ConvertTo-Json -Compress
        """;

    internal ProcessStartInfo Command(string address)
    {
        if(!Valid || !IPAddress.TryParse(address,out var ip) || ip.AddressFamily!=AddressFamily.InterNetwork)
            throw new InvalidDataException();
        var start=new ProcessStartInfo(Path.Combine(Environment.SystemDirectory,"OpenSSH","ssh.exe")){
            UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true};
        foreach(string arg in new[]{"-nT","-oStrictHostKeyChecking=yes","-oBatchMode=yes","-oConnectTimeout=4",
            "-oUpdateHostKeys=no","-oClearAllForwardings=yes","-oForwardAgent=no","-oHostKeyAlias="+TrustedAddress,
            "-oHostName="+ip,Alias,"powershell.exe -NoProfile -NonInteractive -EncodedCommand "+
            Convert.ToBase64String(Encoding.Unicode.GetBytes(Query))})start.ArgumentList.Add(arg);
        return start;
    }

    internal async Task<LinkInfo?> Measure()
    {
        var targets=new List<string>{TrustedAddress};
        try{
            var resolved=await Dns.GetHostAddressesAsync(Alias+".local",AddressFamily.InterNetwork)
                .WaitAsync(TimeSpan.FromSeconds(3));
            foreach(var ip in resolved){
                var bytes=ip.GetAddressBytes();
                if(bytes[0]==10 || (bytes[0]==192 && bytes[1]==168) || (bytes[0]==172 && bytes[1] is >=16 and <=31))
                    targets.Add(ip.ToString());
            }
        }catch(Exception e) when(e is SocketException or TimeoutException){}
        foreach(var address in targets.Distinct().Take(3)){
            using var p=Process.Start(Command(address));
            if(p==null)continue;
            var output=p.StandardOutput.ReadToEndAsync();
            var errors=p.StandardError.BaseStream.CopyToAsync(Stream.Null);
            try{await Task.WhenAll(p.WaitForExitAsync(),output,errors).WaitAsync(TimeSpan.FromSeconds(15));}
            catch(TimeoutException){if(!p.HasExited)p.Kill();continue;}
            if(p.ExitCode!=0 || output.Result.Length>512)continue;
            var result=JsonSerializer.Deserialize<LinkInfo>(output.Result);
            if(result?.Input is "Ethernet" or "Wi-Fi" or "Offline" or "Other")return result;
        }
        return null;
    }
}
