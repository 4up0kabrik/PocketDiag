using System.Runtime.InteropServices;
using PocketDiag.Core;

namespace PocketDiag;

internal static unsafe class EventLogs
{
    [StructLayout(LayoutKind.Explicit, Size=16)]
    private struct Variant
    {
        [FieldOffset(0)] internal nint Text;
        [FieldOffset(0)] internal long FileTime;
        [FieldOffset(0)] internal ushort Id;
        [FieldOffset(0)] internal byte Level;
        [FieldOffset(12)] internal uint Kind;
    }

    internal static List<Finding> Read(Installation target,string channel,CancellationToken stop,bool disksOnly=false)
    {
        if (channel is not ("System" or "Application")) throw new ArgumentException(nameof(channel));
        var rows = new List<Finding>();
        string section=disksOnly?"System · накопители":channel;
        string source = (target.Live ? "Текущая ОС" : target.Name + " · EVTX") + " / " + channel;
        void Error(string operation,int code) => rows.Add(new(code is 5 or 2 or 3 or 15007 or 127 ? State.Unknown : State.Partial,
            section + " · " + operation,VolumeProbe.Reason(code) + ". События могут быть недоступны.",source));
        string path = channel;
        if (!target.Live)
        {
            string relative = $@"System32\winevt\Logs\{channel}.evtx";
            int code = WindowsProbes.Check(target.Root,relative);
            if (code != 0) { Error("файл EVTX",code); return rows; }
            path = Path.Combine(target.Root,relative);
        }

        if (!NativeLibrary.TryLoad(Path.Combine(Environment.SystemDirectory,"wevtapi.dll"),out nint lib))
        {
            Error("нет wevtapi.dll",127);
            return rows;
        }
        try
        {
            nint Function(string name) => NativeLibrary.TryGetExport(lib,name,out var proc) ? proc : throw new EntryPointNotFoundException();
            var query = (delegate* unmanaged<nint,char*,char*,uint,nint>)Function("EvtQuery");
            var next = (delegate* unmanaged<nint,uint,nint*,uint,uint,uint*,int>)Function("EvtNext");
            var close = (delegate* unmanaged<nint,int>)Function("EvtClose");
            var create = (delegate* unmanaged<uint,nint,uint,nint>)Function("EvtCreateRenderContext");
            var render = (delegate* unmanaged<nint,nint,uint,uint,void*,uint*,uint*,int>)Function("EvtRender");
            nint cursor = 0, context = 0;
            try
            {
                const string providers="Provider[@Name='disk' or @Name='Disk' or @Name='stornvme' or @Name='storahci' or "+
                    "@Name='storport' or @Name='Microsoft-Windows-Disk' or @Name='Microsoft-Windows-StorPort' or @Name='Microsoft-Windows-StorNVMe']";
                string filter="*[System[(Level=1 or Level=2 or Level=3)"+(disksOnly?" and "+providers:"")+"]]";
                List<DiskIdentity>? devices=null;
                var now=DateTime.UtcNow;
                var boot=now-TimeSpan.FromMilliseconds(Environment.TickCount64);
                fixed (char* p = path, xpath = filter)
                    cursor = query(0,p,xpath,0x200u | (target.Live ? 1u : 2u));
                if (cursor == 0) { Error("EvtQuery",Marshal.GetLastSystemError()); return rows; }
                context = create(0,0,1); // EvtRenderContextSystem for metadata.
                if (context == 0) { Error("EvtCreateRenderContext",Marshal.GetLastSystemError()); return rows; }
                const int limit = 128, recent = 16;
                var priority = new List<Finding>();
                var other = new List<Finding>();
                int skipped = 0;
                byte[] data = new byte[disksOnly?65536:32768];
                for (int i=0; i<limit; ++i)
                {
                    stop.ThrowIfCancellationRequested();
                    uint n;
                    nint one = 0;
                    if (next(cursor,1,&one,1200,0,&n) == 0)
                    {
                        int error = Marshal.GetLastSystemError();
                        if (error != 259) Error("EvtNext",error);
                        break;
                    }
                    if (one == 0 || n != 1) { skipped++; break; }
                    try
                    {
                        uint used,count;
                        fixed (byte* buffer = data)
                        {
                            if (render(context,one,0,(uint)data.Length,buffer,&used,&count) == 0)
                            {
                                Error("EvtRender",Marshal.GetLastSystemError());
                                break;
                            }
                            var values = (Variant*)buffer;
                            if (used < 9*16 || used > data.Length || count < 9 || values[0].Kind != 1 ||
                                values[2].Kind != 6 || values[4].Kind != 4)
                            { skipped++; continue; }
                            char* name = (char*)values[0].Text;
                            if ((byte*)name < buffer || (byte*)name >= buffer+used) { skipped++; continue; }
                            var chars = new ReadOnlySpan<char>(name,(int)(buffer+used-(byte*)name)/2);
                            int end = chars.IndexOf('\0');
                            if (end is < 1 or > 256) { skipped++; continue; }
                            string provider = new string(chars[..end]);
                            if (provider.Any(char.IsControl)) { skipped++; continue; }
                            DateTime? time = values[8].Kind == 17 && values[8].FileTime is > 0 and <= 2650467743999999999L
                                ? DateTime.FromFileTimeUtc(values[8].FileTime) : null;
                            var item=new LogEvent(provider,values[2].Id,values[4].Level,time,source);
                            if (channel=="System" && DiskEvents.Supports(provider))
                            {
                                if (!disksOnly) continue;
                                devices??=Storage.Identities(stop);
                                // Render only bounded storage events. Never publish XML, usernames, paths or disk GUIDs.
                                string xml=render(0,one,1,(uint)data.Length,buffer,&used,&count)!=0 &&
                                    used>=2 && used<=data.Length && used%2==0
                                    ? new string((char*)buffer,0,(int)used/2).TrimEnd('\0') : "";
                                priority.Add(DiskEvents.Relate(item,xml,devices,target.Live,boot,now));
                            }
                            else if (Rules.Priority(item)) priority.Add(Rules.Event(item));
                            else if (i<recent) other.Add(Rules.Event(item));
                        }
                    }
                    finally { close(one); }
                }
                rows.AddRange(priority);
                rows.AddRange(other);
                if (skipped > 0) rows.Add(new(State.Partial,section,$"Пропущено записей с неполными метаданными — {skipped}.",source));
                if (rows.Count==0) rows.Add(new(State.Info,section,"В выборке нет других записей уровней 1–3 по фильтру.",source));
                else if (disksOnly) rows.Insert(0,new(State.Info,section,$"До {limit} последних записей уровней 1–3 за всё время журнала. Время в UTC.",source));
                else rows.Insert(0,new(State.Info,channel,$"До {limit} событий уровней 1–3. Показаны приоритетные и последние {recent}. Время в UTC.",source));
            }
            finally
            {
                if (context != 0) close(context);
                if (cursor != 0) close(cursor);
            }
        }
        finally { NativeLibrary.Free(lib); }
        return rows;
    }
}
