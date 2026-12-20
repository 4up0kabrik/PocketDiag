using System.Text;
using PocketDiag.Core;

// Only the test harness is launched. It mimics redirected progress and a slow child.
if (args is ["--simulate",var mode])
{
    using var stdout=Console.OpenStandardOutput();
    using var stderr=Console.OpenStandardError();
    stdout.Write(Encoding.Unicode.GetBytes(new string(' ',19000)+"\r37%"));
    stderr.Write(Encoding.UTF8.GetBytes(new string(' ',24000)));
    stdout.Flush();
    stderr.Flush();
    if (mode=="wait") { Thread.Sleep(15000); return; }
    Thread.Sleep(400);
    stdout.Write(Encoding.Unicode.GetBytes("\r100%\r\nЗащита ресурсов Windows не обнаружила нарушений целостности."));
    return;
}

int passed=0;
void Test(string name, Func<bool> check)
{
    if (!check()) throw new Exception("FAIL " + name);
    Console.WriteLine("PASS " + name);
    passed++;
}
var win = new Host(@"C:\",false,true,"Windows","x64");
var re = new Host(@"X:\",true,true,"WinRE","x64");
var disk = new Volume(@"C:\",@"C:\",true,200000000000,90000000000,"NTFS",null);
var blocked = disk with {Size=null,Free=null,Problem="Win32 5",Current=false};
var fake = new Synthetic(disk);
var session=new Session(win,fake);
var token=CancellationToken.None;
session.Discover(token);
session.Scan(Section.Overview,token);

Test("normal",()=>session.QuickRan && session.Selected?.Live==true &&
    session.Rows(Section.Overview).All(t=>t.State==State.Normal) && fake.Calls==2);
Test("no SMART",()=>Rules.Prediction("disk",null,"Win32 1").State==State.Unknown);
Test("prediction",()=>Rules.Prediction("disk",true,"").State==State.Critical);
Test("closed volume",()=>!Rules.MaySearch(re,blocked) && Rules.Capacity(blocked,1).Detail=="Win32 5");
Test("low space",()=>Rules.Capacity(disk with { Free=100 },0).State==State.Attention);
Test("skip RAM, keep offline C",()=>!Rules.MaySearch(re,disk with {Root=@"X:\"}) && Rules.MaySearch(re,disk with {Current=false}));
Test("no auto-target in RE",()=>Rules.Default(re,[new(@"D:\Windows","D",false)])==null);
Test("remote",()=>!Rules.MaySearch(win,disk with{Local=false}));
var offline=new Session(re,fake);
fake.Offline=true;
offline.Discover(token);
offline.Scan(Section.Events,token);
Test("multiple systems, no implicit log",()=>offline.Targets.Count==2 && offline.Selected==null && fake.Calls==2);
Test("explicit drive",()=>offline.Select("e:") && offline.Selected?.Root==@"E:\Windows");
offline.Scan(Section.Events,token);
offline.Scan(Section.Boot,token);
Test("offline logs only",()=>fake.Last==@"E:\Windows" && fake.Calls==4);
Test("switch clears old results",()=>offline.Select("1") && offline.Rows(Section.Events).Count==0 && offline.Rows(Section.Boot).Count==0);
offline.RefreshQuick(token);
Test("refresh keeps target",()=>offline.Selected?.Root==@"D:\Windows" && fake.Last==@"D:\Windows");
Test("invalid selection",()=>!offline.Select("X:") && !offline.Select("D:&del") && !offline.Select("0"));
fake.NoDisk=true;
offline.RefreshQuick(token);
Test("missing target clears selection",()=>offline.Selected==null);
Test("no disk",()=>offline.Targets.Count==0 && offline.Rows(Section.Storage).Single().State==State.Unknown);
fake.NoDisk=false;
fake.Offline=false;
fake.Errors=true;
session.Discover(token);
session.Scan(Section.Overview,token);
Test("denied",()=>session.Rows(Section.Events).Any(f=>f.State==State.Unknown && f.Detail.Contains("прав")));
Test("missing API",()=>session.Rows(Section.Boot).Single().State==State.Unknown);
Test("other modules survive",()=>session.Rows(Section.Storage).Any(f=>f.State==State.Normal));
Test("timeout",()=>
{
    try { Guard.Run(t=>{ t.WaitHandle.WaitOne(1000); return 7; },15,token); return false; }
    catch (TimeoutException e) { return Guard.Failure("x",e).State==State.Partial; }
});
Test("cancel",()=>
{
    try { Guard.Run(_=>1,1000,new CancellationToken(true)); return false; }
    catch (OperationCanceledException) {return true;}
});
Test("provider + ID",()=>Rules.Event(new("Microsoft-Windows-Kernel-Power",41,3,null,"System")).State==State.Attention &&
    Rules.Event(new("Other",41,3,null,"System")).State==State.Info);
Test("event UTC",()=>Rules.Event(new("Disk",7,2,DateTime.UnixEpoch,"System")).Detail.Contains("1970-01-01 00:00:00 UTC"));
Test("priority",()=>Rules.Priority(new("disk",7,2,null,"System")) && !Rules.Priority(new("Other",7,3,null,"System")));
var events=new Session(win,new Synthetic(disk){Repeat=true});
events.Discover(token);
events.Scan(Section.Events,token);
Test("group repeated events by log and provider",()=>events.Rows(Section.Events).Count==4 &&
    events.Rows(Section.Overview).Count(f=>f.EventRecord)==2 && events.Rows(Section.Overview).Any(f=>f.Detail.Contains("выборке — 2")));
var nvme = new byte[512];
Test("missing NVMe page",()=>Rules.Nvme("x",nvme).State==State.Unknown && Rules.Nvme("x",nvme[..5]).State==State.Unknown);
nvme[3]=100;
Test("NVMe normal",()=>Rules.Nvme("x",nvme).State==State.Normal);
nvme[0]=8;
Test("NVMe read only",()=>Rules.Nvme("x",nvme).State==State.Critical);
Test("unsafe report path",()=>new[]{@"\\server\file.txt",@"C:\folder\..\x.txt",@"D:\a:b.txt",
    @"D:\a.bin",@"E:\NUL.txt",@"C:\COM1.txt",@"report.txt",@"E:\.txt",@"\\?\C:\x.txt"}.All(p=>!Export.ValidPath(p)));
Test("new report path",()=>Export.ValidPath(@"E:\Мои отчёты\Проверка.txt"));
Test("TXT in memory",()=>
{
    using var memory=new MemoryStream();
    string text=session.Report();
    Export.Write(memory,text);
    return Encoding.UTF8.GetString(memory.ToArray()).TrimStart('\uFEFF')==text &&
        text.Contains("Недостаточно прав") && !text.Contains("SECRET") && !text.Contains("Volume{");
});
Test("malformed BCD",()=>
{
    try { BcdReader.Open(new MemoryStream(new byte[8192])); return false; }
    catch(InvalidDataException) { return true; }
});
Test("read BCD value",()=>BitConverter.ToInt64(BcdReader.Open(new MemoryStream(Hive())).Element("Boot")!)==30);
Test("reject invalid hive index",()=>
{
    var bad=Hive(); BitConverter.GetBytes(int.MaxValue).CopyTo(bad,36);
    try { BcdReader.Open(new MemoryStream(bad)).Element("Boot"); return false; }
    catch(InvalidDataException) { return true; }
});
Test("quick includes battery in Windows",()=>session.Report().Contains("Заряд — 90%"));
Test("recovery skips automatic battery lookup",()=>!offline.Report().Contains("Заряд — 90%"));
offline.Scan(Section.Battery,token);
Test("manual battery in recovery",()=>offline.Report().Contains("Заряд — 90%"));
Test("unknown charge",()=>Hardware.Power(255,255,255).State==State.Unknown);
Test("no battery",()=>Hardware.Power(1,128,255).State==State.Info);
Test("empty battery",()=>Hardware.Power(0,4,0).Detail.Contains("0%"));
var info=new byte[36];
info[3]=128;
BitConverter.GetBytes(50000).CopyTo(info,12);
BitConverter.GetBytes(42500).CopyTo(info,16);
Test("capacity units and unknown cycles",()=>Hardware.Battery("x",info).Detail.Contains("42500 мВт·ч") &&
    Hardware.Battery("x",info).Detail.Contains("недоступно"));
info[3]=192;
info[32]=25;
Test("relative capacity",()=>Hardware.Battery("x",info).Detail.Contains("отн. ед.") &&
    Hardware.Battery("x",info).Detail.Contains("25."));
BitConverter.GetBytes(uint.MaxValue).CopyTo(info,12);
Test("missing capacity",()=>Hardware.Battery("x",info).State==State.Partial);
Test("short battery structure",()=>Hardware.Battery("x",info[..35]).State==State.Unknown);
nvme[0]=0;
Test("unknown temperature",()=>Hardware.NvmeDetails("x",nvme)[1].State==State.Unknown);
BitConverter.GetBytes((ushort)310).CopyTo(nvme,1);
nvme[152]=1;
nvme[176]=2;
var smart=Hardware.NvmeDetails("x",nvme);
Test("kelvin",()=>smart[1].Detail.Contains("310 К") && smart[1].Detail.Contains("36"));
Test("128-bit counter",()=>smart[2].Detail.Contains("18446744073709551616") && smart[2].State==State.Info);
Test("log entries alone",()=>smart[3].State==State.Info);
nvme[160]=1;
Test("media error",()=>Hardware.NvmeDetails("x",nvme)[3].State==State.Attention);
Test("invalid SMART",()=>Hardware.NvmeDetails("x",nvme[..192]).Single().State==State.Unknown);
Test("CPU includes idle kernel",()=>Sample.Usage(new(20,40,5),new(70,110,35))==50);
Test("CPU idle",()=>Sample.Usage(new(0,0,0),new(10,10,0))==0);
Test("CPU rollback",()=>Sample.Usage(new(20,20,0),new(10,22,0))==null);
Test("CPU no interval",()=>Sample.Usage(new(0,0,0),new(0,0,0))==null);
Test("RAM invalid",()=>new Sample(default,0,0,0).Ram==null && new Sample(default,0,10,11).Ram==null);
Test("IPv4 byte order",()=>Echo.Address("127.0.0.1",out uint a) && a==0x0100007f);
Test("invalid addresses",()=>new[]{"224.0.0.1","0.0.0.0","001.2.3.4","1.2.3.256","1.2.3","localhost","127.1","1.2.3.4 & dir"}.All(s=>!Echo.Address(s,out _)));
Test("no response",()=>Echo.Result("test",[],4,null).Detail.Contains("100%"));
Test("no local stack",()=>Echo.Result("test",[],0,"missing").State==State.Partial);
Test("JSON path",()=>Export.ValidPath(@"E:\данные.json",true) && !Export.ValidPath(@"E:\данные.txt",true) && !Export.ValidPath(@"E:\данные.json"));
Test("recovery no automatic network",()=>offline.Rows(Section.Network).Count==0);
session.Ping("192.0.2.5",token);
Test("ping loss",()=>session.Rows(Section.Network)[0].Detail.Contains("25%"));
Test("TXT addresses hidden",()=>!session.Report().Contains("192.0.2.") && session.Report().Contains("redacted"));
for(int i=0;i<63;i++) session.Record(new(DateTimeOffset.UnixEpoch.AddSeconds(i),i,100,50));
session.Record(new(DateTimeOffset.UtcNow,null,null,null));
Test("bounded history",()=>session.History.Count==60 && session.History[0].Cpu==4);
Test("JSON schema and redaction",()=>
{
    string text=session.Json();
    using var m=new MemoryStream();
    Export.Write(m,text,true);
    using var doc=System.Text.Json.JsonDocument.Parse(m.ToArray());
    var root=doc.RootElement;
    return root.GetProperty("schemaVersion").GetInt32()==1 &&
        root.GetProperty("samples")[59].GetProperty("cpuPercent").ValueKind==System.Text.Json.JsonValueKind.Null &&
        root.GetProperty("samples")[0].GetProperty("ramPercent").GetDouble()==50 &&
        root.GetProperty("sections").GetArrayLength()==8 && !text.Contains("192.0.2.") &&
        text.Contains("redacted") && !text.Contains("SECRET");
});
var engines=new EngineLoads();
engines.Add("pid_1_luid_0x00000001_0x00000002_phys_0_eng_0_engtype_3D",32.5);
engines.Add("pid_2_luid_0x00000001_0x00000002_phys_0_eng_0_engtype_3D",18.5);
engines.Add("pid_2_luid_0x00000001_0x00000002_phys_0_eng_1_engtype_Copy",40);
Test("busiest engine across processes",()=>engines.Peak(0x100000002)==51);
Test("different adapter",()=>engines.Peak(2)==null);
engines.Add("pid_293_luid_0x0_0x2_phys_0_eng_0_engtype_3D",0);
engines.Add("pid_298_luid_0x0_0x2_phys_0_eng_0_engtype_3D",double.NaN);
engines.Add("pid_298_luid_0x0_0x2_phys_0_eng_0_engtype_3D",-1);
engines.Add("pid_298_luid_0x0_0x2_phys_1_eng_0_engtype_3D",50);
Test("idle distinct from missing",()=>engines.Peak(2)==0 && engines.Peak(3)==null);
engines.Add("pid_4_luid_0x1_0x2_phys_0_eng_0_engtype_3D",60);
Test("bounded engine total",()=>engines.Peak(0x100000002)==100);
var gpu=new Gpu("GPU",null,null,null,null,"test");
Test("missing GPU sensors",()=>gpu.Thermal==null && gpu.Describe().State==State.Unknown);
Test("clock reasons are distinct",()=>(gpu with { Reasons=4, Load=10 }).Thermal==false && (gpu with {Reasons=8}).Thermal==false);
Test("software thermal",()=>(gpu with {Reasons=0x20}).Describe().State==State.Attention);
Test("hardware thermal",()=>(gpu with {Reasons=0x40}).Thermal==true);
var sensorSession=new Session(win,new Synthetic(disk));
sensorSession.Discover(token);
sensorSession.RefreshQuick(token);
Test("no implicit GPU poll",()=>sensorSession.Sensors.Count==0);
var reading=sensorSession.ReadSensors(token);
for(int i=0;i<62;i++) sensorSession.RecordSensors(reading with {At=DateTimeOffset.UnixEpoch.AddSeconds(i)});
Test("60 sensor frames",()=>sensorSession.Sensors.Count==60 && sensorSession.Sensors[0].At.ToUnixTimeSeconds()==2);
Test("TXT sensor snapshot",()=>sensorSession.Report().Contains("GPU 1") && sensorSession.Report().Contains("900–1880"));
sensorSession.RecordSensors(new(DateTimeOffset.UnixEpoch,null,null,[gpu],null));
Test("sensor JSON null vs zero",()=>
{
    using var doc=System.Text.Json.JsonDocument.Parse(sensorSession.Json());
    var list=doc.RootElement.GetProperty("sensorSamples");
    return list[0].GetProperty("gpus")[0].GetProperty("loadPercent").GetInt32()==20 &&
        list[59].GetProperty("gpus")[0].GetProperty("temperatureC").ValueKind==System.Text.Json.JsonValueKind.Null &&
        list[59].GetProperty("cpuTemperatureC").ValueKind==System.Text.Json.JsonValueKind.Null;
});
Test("sensor cancel",()=>sensorSession.ReadSensors(new CancellationToken(true)).Issue!=null);
sensorSession.Discover(token);
Test("new session drops old sensors",()=>sensorSession.Sensors.Count==0);
var heat=new byte[56];
heat[0]=40; heat[4]=56; heat[12]=2;
heat[24]=1; heat[26]=40; heat[42]=34;
Test("temperature prefers composite",()=>SmartReading.Temperature(heat)==34);
heat[43]=128; heat[42]=0;
Test("temperature fallback",()=>SmartReading.Temperature(heat)==40);
heat[26]=0; heat[27]=128;
Test("missing temperature",()=>SmartReading.Temperature(heat)==null);
heat[12]=3;
Test("truncated temperature",()=>SmartReading.Temperature(heat)==null && SmartReading.Temperature([])==null);
var ata=new byte[512];
ata[0]=1; ata[2]=9; ata[7]=5; ata[8]=1; ata[14]=192; ata[19]=6;
ata[511]=unchecked((byte)-ata.Sum(n=>(int)n));
Test("ATA raw units",()=>SmartReading.AtaAttributes(ata) is {} attr && attr[9]==261 && attr[192]==6);
ata[7]++;
Test("ATA invalid checksum",()=>SmartReading.AtaAttributes(ata)==null);
var nowUtc=DateTime.UtcNow;
var guid=Guid.Parse("61d802db-f37b-4bd0-ad60-885d27cd4b14");
const string path2=@"\Device\Harddisk2\DR5";
DiskIdentity[] inventory=[new(2,"TestDisk",guid,path2),new(4,"Other",null,null)];
Finding Link(string data,bool live=true,int age=30,string provider="Disk",int id=7,DiskIdentity[]? devices=null)
    =>DiskEvents.Relate(new(provider,id,2,nowUtc.AddSeconds(-age),"System"),
        "<Event xmlns='http://schemas.microsoft.com/win/2004/08/events/event'><System/><EventData>"+data+
        "</EventData></Event>",devices??inventory,live,nowUtc.AddHours(-1),nowUtc);
string oldId=$"<Data Name='DiskId'>{guid}</Data><Data Name='DiskNumber'>4</Data>";
const string dev="<Data>"+path2+"</Data>";
const string two="<Data Name='DiskNumber'>2</Data>";
Test("exact harddisk path",()=>Link(dev).DiskLink is { CurrentNumber:2, Method:"devicePath",Model:"TestDisk" });
Test("device path mismatch",()=>Link(dev.Replace("DR5","DR2")).DiskLink?.CurrentNumber==null);
Test("physical drive",()=>Link(@"<Data Name='DevicePath'>\\.\PhysicalDrive4</Data>").DiskLink?.CurrentNumber==4);
Test("number limited to this boot",()=>Link(two).DiskLink?.Method=="number" && Link(two,age:4000).DiskLink?.Method=="historical");
Test("unknown current disk",()=>Link(two,devices:[]).DiskLink?.CurrentNumber==null);
Test("offline historical number",()=>Link(dev,false).DiskLink is {CurrentNumber:null,RecordedNumber:2});
Test("future event is historical",()=>Link(two,age:-15).DiskLink?.CurrentNumber==null);
Test("removed disk is historical",()=>Link(two,id:157).DiskLink?.CurrentNumber==null);
Test("offline GPT remap",()=>Link(oldId,false).DiskLink is {RecordedNumber:4,CurrentNumber:2,Method:"gpt"});
Test("cloned GPT",()=>Link(oldId,false,devices:[inventory[0],inventory[1] with {GptId=guid}]).DiskLink?.CurrentNumber==null);
Test("conflicting GPT",()=>Link(oldId).DiskLink?.Method=="conflict");
Test("conflicting paths",()=>Link(two+"<Data>PhysicalDrive3</Data>").DiskLink?.Method=="conflict");
Test("RaidPort is not a disk",()=>Link(@"<Data>\Device\RaidPort2</Data>",provider:"storahci",id:129).DiskLink?.Method=="unknown");
Test("volume or raw number is not a disk",()=>Link(@"<Data>\Device\HarddiskVolume2</Data><Data>2</Data>").DiskLink?.Method=="unknown");
Test("no match from untrusted provider",()=>Link(dev,provider:"Other").DiskLink==null);
Test("no message parsing",()=>Link("<Data Name='Message'>"+path2+"</Data>").DiskLink?.Method=="unknown");
Test("invalid XML",()=>Link("<Data>").DiskLink?.Method=="unavailable");
Test("bounded XML",()=>Link(new string('a',33000)).DiskLink?.Method=="unavailable");
Test("DTD prohibited",()=>DiskEvents.Relate(new("disk",7,2,nowUtc,"System"),"<!DOCTYPE Event><Event/>",inventory,true,
    nowUtc.AddHours(-1),nowUtc).DiskLink?.Method=="unavailable");
var session6=new Session(win,new Synthetic(disk));
session6.Discover(token);
session6.Scan(Section.Overview,token);
session6.Rows(Section.Events).Add(Link(oldId,false));
session6.Rows(Section.Events).Add(Link(two));
session6.Rows(Section.Events).Add(Link("<Data>PhysicalDrive4</Data>"));
Test("distinct associations in overview",()=>session6.Rows(Section.Overview).Count(r=>r.DiskLink!=null)==3);
nvme[128]=42;
session6.Rows(Section.Storage).AddRange(Hardware.NvmeDetails("Диск 0",nvme));
Test("SMART card",()=>session6.SmartRows().Any(r=>r.Detail.Contains("Часы работы — 42")));
Test("one card per NVMe disk",()=>session6.SmartRows().Count(r=>r.Detail.Contains("Часы работы"))==1 &&
    session6.SmartRows().First(r=>r.Detail.Contains("Часы работы")).State==State.Attention);
Test("SMART warning carried to card",()=>new SmartReading("NVMe",30,12,5,0)
    .Card(new(State.Critical,"disk","alert","NVMe")).State==State.Critical);
Test("disk events filter",()=>session6.DiskEventRows().Count==3);
var report6=session6.Json();
Test("no disk GUID or payload in export",()=>!report6.Contains(guid.ToString()) && !session6.Report().Contains(guid.ToString()) &&
    !report6.Contains("EventData") && !report6.Contains("Harddisk2"));
using(var doc6=System.Text.Json.JsonDocument.Parse(report6))
{
    var list=doc6.RootElement.GetProperty("sections").EnumerateArray().SelectMany(s=>s.GetProperty("findings").EnumerateArray()).ToArray();
    var health=list.Single(r=>r.TryGetProperty("smart",out _)).GetProperty("smart");
    Test("NVMe structured JSON",()=>health.GetProperty("temperatureC").GetDouble()==36.85 &&
        health.GetProperty("powerOnHours").GetString()=="42" && health.GetProperty("unsafeShutdowns").GetString()=="18446744073709551616" &&
        health.GetProperty("mediaErrors").GetString()=="1");
    Test("event metadata JSON",()=>list.Any(r=>r.TryGetProperty("eventId",out var id) && id.GetInt32()==7 &&
        r.GetProperty("provider").GetString()=="Disk" && r.GetProperty("utc").GetDateTime().Kind==DateTimeKind.Utc));
    Test("disk link JSON",()=>list.Count(r=>r.TryGetProperty("diskLink",out _))==3);
}

var onlyDisks=new Synthetic(disk);
var narrow=new Session(win,onlyDisks);
narrow.Discover(token);
narrow.Scan(Section.Events,token,disksOnly:true);
Test("disk event scan skips general channels",()=>onlyDisks.Calls==0);
var offDisk=disk with {Current=false,Root=@"\\?\Volume{61d802db-f37b-4bd0-ad60-885d27cd4b14}\",Label=@"D:\"};
var bootDisk=offDisk with {Root=@"\\?\Volume{61d802db-f37b-4bd0-ad60-885d27cd4b16}\",Label=@"S:\"};
var inv6=new Inventory([offDisk,bootDisk,disk with {Label=@"X:\"}],[],true);
var offTarget=new Installation(offDisk.Root+"Windows",@"D:\Windows",false);
Test("live verify only",()=>SfcPlan.Options(win,session6.Selected,inv6).Single().Arguments.SequenceEqual(new[]{"/verifyonly"}));
Test("never target recovery host",()=>SfcPlan.Options(re,session6.Selected,inv6).Count==0);
Test("no implicit offline choice",()=>SfcPlan.Options(re,null,inv6).Count==0);
Test("no uncertain environment",()=>SfcPlan.Options(re with {Detected=false},offTarget,inv6).Count==0);
var choices=SfcPlan.Options(re,offTarget,inv6);
Test("offline paths",()=>choices.Count==2 && choices[1].Arguments.SequenceEqual(new[]{"/verifyonly",@"/offbootdir=S:\",@"/offwindir=D:\Windows"}));
Test("unavailable offline target",()=>SfcPlan.Options(re,offTarget,new([offDisk with {Size=null}],[],true)).Count==0);
Test("offline wrong root",()=>SfcPlan.Options(re,offTarget with {Root=bootDisk.Root+"Windows"},inv6).Count==0);
Test("no arbitrary SFC arguments",()=>SfcPlan.Options(re,offTarget with {Name=@"D:\Windows /foo"},inv6).Count==0);
Test("ambiguous drive",()=>SfcPlan.Options(re,offTarget,new([offDisk,offDisk],[],true)).Count==0);
Test("no implicit SFC",()=>!session6.Report().Contains(Integrity.Source));
const string cleanRu="Защита ресурсов Windows не обнаружила нарушений целостности.";
Test("SFC Russian",()=>Integrity.Result(cleanRu,0).State==State.Normal);
Test("SFC English",()=>Integrity.Result("Windows Resource Protection did not find any integrity violations.",0).State==State.Normal);
Test("SFC positive",()=>Integrity.Result("Windows Resource Protection found integrity violations.",1).State==State.Attention);
Test("SFC localized positive",()=>Integrity.Result("Защита ресурсов Windows обнаружила нарушения целостности.",0).State==State.Attention);
Test("SFC unknown language",()=>Integrity.Result("100%",0).State==State.Partial);
Test("SFC contradictory exit",()=>Integrity.Result(cleanRu,1).State==State.Partial);
Test("SFC progress",()=>Integrity.Progress("11%\rПроверка 34%")==34 && Integrity.Progress("999%")==null);
session6.RecordIntegrity(session6.Selected!,Integrity.Result(cleanRu,0));
Test("integrity in TXT and JSON",()=>session6.Report().Contains(Integrity.Source) && session6.Json().Contains(Integrity.Source));
Test("selecting same installation keeps verification",()=>session6.Select(0) && session6.Report().Contains(Integrity.Source));
session6.ClearSelection();
Test("target reset",()=>!session6.Report().Contains(Integrity.Source) && !session6.Json().Contains("diskLink"));
static System.Diagnostics.ProcessStartInfo Simulated(string mode)
{
    string host=Environment.ProcessPath!;
    var start=new System.Diagnostics.ProcessStartInfo(host){
        UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true,
        RedirectStandardOutput=true,RedirectStandardError=true };
    if (Path.GetFileNameWithoutExtension(host).Equals("dotnet",StringComparison.OrdinalIgnoreCase))
        start.ArgumentList.Add(typeof(Synthetic).Assembly.Location);
    start.ArgumentList.Add("--simulate");
    start.ArgumentList.Add(mode);
    return start;
}
var sampleProgress=new List<string>();
var completed=PocketDiag.SfcProcess.Verify(Simulated("finish"),"demo",TimeSpan.FromSeconds(8),default,sampleProgress.Add);
Test("simulated SFC UTF16 and pipe draining",()=>completed.State==State.Normal && sampleProgress.Count>0);
using(var cancelTest=new CancellationTokenSource())
{
    var result=PocketDiag.SfcProcess.Verify(Simulated("wait"),"demo",TimeSpan.FromSeconds(5),cancelTest.Token,_=>cancelTest.Cancel());
    Test("simulated SFC user cancellation",()=>result.State==State.Partial && result.Detail.Contains("остановка") && result.Detail.Contains("прервана"));
}
var timeoutTest=PocketDiag.SfcProcess.Verify(Simulated("wait"),"demo",TimeSpan.FromMilliseconds(150),default,_=>{});
Test("simulated SFC timeout",()=>timeoutTest.State==State.Partial && timeoutTest.Detail.Contains("Истекло") && timeoutTest.Detail.Contains("прервана"));
Test("grouped rows still count all events",()=>events.Totals().Issues==4);
Test("TXT totals",()=>events.Report().Contains("Замечания — 4."));
using(var totalsDoc=System.Text.Json.JsonDocument.Parse(events.Json()))
    Test("JSON totals",()=>totalsDoc.RootElement.GetProperty("issueCount").GetInt32()==4);
Test("unmapped volume retained once",()=>session6.Rows(Section.Storage).Count(r=>r.VolumeIndex==0)==1);
Test("failed ICMP attempt counts as loss",()=>Echo.Result("127.0.0.1",[1],2,"error").Detail.Contains("50"));
Test("release language field",()=>events.Json().Contains("\"language\": \""+Session.Language+"\""));
Console.WriteLine($"PASS {passed} synthetic scenarios");

static byte[] Hive()
{
    byte[] h=new byte[8192];
    void S(int n,string text)=>Encoding.ASCII.GetBytes(text).CopyTo(h,n);
    void I(int n,int value)=>BitConverter.GetBytes(value).CopyTo(h,n);
    S(0,"regf"); I(36,32); S(4096,"hbin");
    int p=4096+32;
    I(p,-80); S(p+4,"nk"); I(p+24,1); I(p+32,112);
    p+=80; I(p,-16); S(p+4,"li"); h[p+6]=1; I(p+8,128);
    p+=16; I(p,-88); S(p+4,"nk"); h[p+6]=32; I(p+40,1); I(p+44,216); h[p+76]=4; S(p+80,"Boot");
    p+=88; I(p,-8); I(p+4,224);
    p+=8; I(p,-32); S(p+4,"vk"); h[p+6]=7; I(p+8,8); I(p+12,256); h[p+20]=1; S(p+24,"Element");
    p+=32; I(p,-16); I(p+4,30);
    return h;
}

internal sealed class Synthetic(Volume source) : IProbes
{
    public List<Finding> ReadHardware(CancellationToken stop)=>[new(State.Info,"GPU","test","mock")];
    public List<Finding> ReadNetwork(CancellationToken stop)=>[new(State.Info,"adapter","192.0.2.1","mock",ExportDetail:"redacted")];
    public Finding Ping(uint ip,string address,CancellationToken stop)=>Echo.Result(address,[1,2,3],4,null);
    public SensorFrame ReadSensors(CancellationToken stop)=>new(DateTimeOffset.UnixEpoch,900,1880,[new("GPU 1",20,56,1300,0,"mock")],null);
    public Sample Measure(CancellationToken stop)=>new(DateTimeOffset.UnixEpoch,20,100,80);
    public List<Finding> ReadBattery(CancellationToken stop)=>[Hardware.Power(1,1,90)];
    public bool NoDisk, Offline, Errors, Repeat;
    public int Calls;
    public string? Last;
    public Inventory ReadVolumes(CancellationToken stop)=>new(NoDisk?[]:[source with{Root=@"\\?\Volume{SECRET}\"}],[],true);
    public Search FindSystems(Inventory inv,CancellationToken stop)=>new(NoDisk?[]:
        Offline?[new(@"D:\Windows",@"D:\Windows",false),new(@"E:\Windows",@"E:\Windows",false)]:
        [new(@"C:\Windows",@"C:\Windows",true)],[]);
    public List<Finding> ReadDisks(Inventory inv,CancellationToken stop)=>NoDisk?[]:[Rules.Prediction("disk",false,"")];
    public List<Finding> ReadDiskEvents(Installation t,CancellationToken stop)=>[];
    public List<Finding> ReadLog(Installation t,string channel,CancellationToken stop)
    {
        if (Errors) throw new UnauthorizedAccessException();
        Last=t.Root; Calls++;
        if (Repeat) return [Rules.Event(new("disk",7,2,null,channel)),Rules.Event(new("disk",7,2,null,channel))];
        return [new(State.Normal,channel,"OK",channel)];
    }
    public List<Finding> ReadBoot(ScanContext context,CancellationToken stop)=>
        Errors? throw new EntryPointNotFoundException() : [new(State.Info,"UEFI","OK","Win32")];
}
