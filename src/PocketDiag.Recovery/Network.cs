using System.Net;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using PocketDiag.Core;

namespace PocketDiag;

internal sealed unsafe partial class WindowsProbes
{
    public List<Finding> ReadNetwork(CancellationToken stop)
    {
        const string source="GetAdaptersAddresses";
        var rows=new List<Finding>();
        var configured=new List<Finding>();
        var routed=new List<Finding>();
        int number=0;
        static string Show(IPAddress[] ips)=>ips.Length==0 ? "нет" : string.Join(", ",ips.Select(ip=>ip.ToString()));
        try
        {
            foreach(var adapter in NetworkInterface.GetAllNetworkInterfaces().OrderByDescending(a=>a.OperationalStatus==OperationalStatus.Up))
            {
                stop.ThrowIfCancellationRequested();
                if (adapter.NetworkInterfaceType==NetworkInterfaceType.Loopback) continue;
                string type=adapter.NetworkInterfaceType switch
                {
                    NetworkInterfaceType.Wireless80211=>"Wi-Fi",
                    (NetworkInterfaceType)53=>"Виртуальный интерфейс",
                    _=>adapter.NetworkInterfaceType.ToString()
                };
                string title=$"Адаптер {++number} · {type}";
                try
                {
                    var p=adapter.GetIPProperties();
                    var ip=p.UnicastAddresses.Select(x=>x.Address).ToArray();
                    var dns=p.DnsAddresses.ToArray();
                    var gw=p.GatewayAddresses.Select(x=>x.Address).ToArray();
                    string state=adapter.OperationalStatus switch
                    {
                        OperationalStatus.Up=>"Подключён", OperationalStatus.Down=>"Отключён",
                        OperationalStatus.Dormant=>"Ожидает", _=>adapter.OperationalStatus.ToString()
                    };
                    bool active=adapter.OperationalStatus==OperationalStatus.Up && ip.Length>0;
                    var bucket=active ? (gw.Length>0 ? routed : configured) : rows;
                    bucket.Add(new(State.Info,title,
                        $"{Clean(adapter.Description)} · {state}\r\nIP — {Show(ip)}\r\nШлюз — {Show(gw)}\r\nDNS — {Show(dns)}",source,
                        ExportDetail:$"{state}. Адресов — {ip.Length}, шлюзов — {gw.Length}, DNS — {dns.Length}.",Configured:active));
                }
                catch (NetworkInformationException e) { rows.Add(new(State.Unknown,title,VolumeProbe.Reason(e.ErrorCode),source)); }
            }
        }
        catch (NetworkInformationException ex) { rows.Add(new(State.Unknown,"Сеть",VolumeProbe.Reason(ex.ErrorCode),source)); }
        rows.InsertRange(0,configured);
        rows.InsertRange(0,routed);
        if (rows.Count==0) rows.Add(new(State.Unknown,"Адаптеры","Сетевые интерфейсы не обнаружены.",source));
        return rows;
    }

    public Finding Ping(uint ip,string address,CancellationToken stop)
    {
        if (!NativeLibrary.TryLoad(Path.Combine(Environment.SystemDirectory,"iphlpapi.dll"),out var lib))
            throw new DllNotFoundException();
        try
        {
            var open=(delegate* unmanaged<nint>)NativeLibrary.GetExport(lib,"IcmpCreateFile");
            var send=(delegate* unmanaged<nint,uint,nint,ushort,nint,byte*,uint,uint,uint>)NativeLibrary.GetExport(lib,"IcmpSendEcho");
            var close=(delegate* unmanaged<nint,int>)NativeLibrary.GetExport(lib,"IcmpCloseHandle");
            var handle=open();
            if (handle is 0 or -1) return new(State.Unknown,"Ping IPv4",VolumeProbe.Reason(Marshal.GetLastSystemError()),"IcmpCreateFile");
            try
            {
                var replies=new List<uint>();
                byte* response=stackalloc byte[256];
                for (int i=0;i<4;i++)
                {
                    stop.ThrowIfCancellationRequested();
                    uint n=send(handle,ip,0,0,0,response,256,1000);
                    int status=n==0 ? Marshal.GetLastSystemError() : *(int*)(response+4);
                    if (n>0 && status==0 && *(uint*)response==ip) replies.Add(*(uint*)(response+8));
                    else if (status!=11010 && status is not (>=11002 and <=11005))
                        return Echo.Result(address,replies,i+1,"Запрос не завершён. Код ICMP / Win32 "+status+".");
                    if (i<3 && stop.WaitHandle.WaitOne(250)) stop.ThrowIfCancellationRequested();
                }
                return Echo.Result(address,replies,4,null);
            }
            finally { close(handle); }
        }
        finally { NativeLibrary.Free(lib); }
    }
}
