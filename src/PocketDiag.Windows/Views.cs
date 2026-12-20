using PocketDiag.Core;
namespace PocketDiag;

internal static unsafe partial class Desktop
{
    private const int White=0xFFFFFF, Ink=0x182B3C, Muted=0x42596B, Line=0xDCE5EC, Tint=0xEBF7F6,
        Bg=0xF3F6F9, Dark=0x12283D, Accent=0x00766E, Mint=0x5DE3C3;
    private const string Icons="Segoe MDL2 Assets";
    private static bool showAll;
    private static readonly Dictionary<string,int> measured=new();
    private static int measuredWidth;
    private static readonly string[] Glyphs=["\uE80F","\uEDA2","\uE7F4","\uE9D9","\uE7E8","\uE8A5","\uE83F","\uE950","\uE9D9","\uE968"];
    private static int Tone(State state) => state switch
    {
        State.Critical => 0xB12F40, State.Attention => 0x9A4C08, State.Normal => Accent,
        State.Partial or State.Unknown => 0x635A93, _ => 0x41678E
    };
    private static void Button(Canvas c,int id,string label,int x,int y,int w,int h,bool solid=false)
    {
        hits.Add((x,y,w,h,id));
        c.Box(x,y,w,h,solid ? hover==id ? 0x005D56 : Accent : hover==id ? 0xD9EFEC : White,7,solid ? -1 : 0xC5DAD9);
        c.Text(label,x+4,y,w-8,h,14,solid ? White : Accent,600,1);
    }

    private static void Paint(nint dc,int width,int height)
    {
        using var c=new Canvas(dc,width,height,zoom);
        int W=(int)Math.Ceiling(width/zoom), H=(int)Math.Ceiling(height/zoom);
        int rail=W<930 ? 178 : 205;
        int pad=W<930 ? 21 : 30;
        int x=rail+pad, w=W-rail-2*pad;
        hits.Clear();
        c.Box(0,0,W+2,H+2,Bg);
        c.Box(0,0,rail,H+2,Dark);
        c.Box(20,26,34,34,Mint,10);
        c.Stroke(25,43,31,43,Dark,2); c.Stroke(31,43,35,35,Dark,2); c.Stroke(35,35,40,51,Dark,2);
        c.Stroke(40,51,44,43,Dark,2); c.Stroke(44,43,49,43,Dark,2);
        c.Text("PocketDiag",64,23,rail-65,38,rail<200 ? 19 : 21,White,650);
        c.Text("ДИАГНОСТИКА",21,88,rail-30,20,11,0xACC5D8,700);
        int step=Math.Clamp((H-196)/10,31,46), item=step-3;
        for (int i=0;i<Session.Names.Length;i++)
        {
            int y=111+i*step;
            bool active=(int)page==i;
            if (active || hover==i) c.Box(10,y,rail-20,item,active ? 0x204858 : 0x1A374D,7);
            if (active) c.Box(10,y+(item-20)/2,3,20,Mint,1);
            int fg=active ? Mint : 0xC1D2E0;
            c.Text(Glyphs[i],22,y,22,item,17,fg,400,1,Icons);
            c.Text(Session.Names[i],51,y,rail-55,item,15,active ? White : fg,active ? 600 : 400);
            if (!Busy) hits.Add((10,y,rail-20,item,i));
        }
        c.Stroke(20,H-82,rail-20,H-82,0x345063);
        c.Box(21,H-58,8,8,Mint,4);
        c.Text("Локальный режим",36,H-66,rail-44,23,14,White,600);
        c.Text($"v{Session.Version}   ·   {Session.Language.ToUpperInvariant()}   ·   x64",21,H-42,rail-24,20,12,0xB4CBDB);
        c.Text(Session.Names[(int)page],x,21,w-220,40,29,Ink,650);
        c.Text(Busy ? "Получение данных Windows" : $"{session.Host.Name} {session.Host.Version}   /   {session.TargetName}",
               x,64,w-5,23,14,Muted);
        Button(c,10,Busy ? "Остановить" : "Быстрая диагностика",x+w-204,25,204,40,true);

        if (Busy)
        {
            int cy=H/2;
            c.Box(x,cy-69,w,138,White,12,Line);
            c.Text(progress+"…",x+10,cy-42,w-20,30,18,Ink,600,1);
            c.Text(verifying ? "Без ремонта  ·  до 30 минут  ·  Esc для остановки" : "Ожидание каждого модуля ограничено 8 секундами",x+10,cy-10,w-20,23,14,Muted,400,1);
            int left=x+(w-240)/2;
            c.Box(left,cy+29,240,5,Line,2);
            c.Box(left+(int)(Environment.TickCount64/8%180),cy+29,60,5,Accent,2);
        }
        else DrawPage(c,x,w,H);
        c.Present(dc,width,height);
    }

    private static void DrawPage(Canvas c,int x,int w,int height)
    {
        if (page==Section.Monitor) { MonitorPage(c,x,w,height); return; }
        var rows=(page,focused) switch
        {
            (Section.Storage,true)=>session.SmartRows(),
            (Section.Events,true)=>session.DiskEventRows(),
            _=>session.Rows(page)
        };
        int y=102;
        if (page==Section.Overview)
        {
            var (issues,gaps)=session.Totals();
            int n=session.Inventory.Volumes.Count(v => v.Local);
            int tile=(w-28)/3;
            var labels=new[]{"Тома","Замечания","Нет данных"};
            var values=new[]{n.ToString(),issues.ToString(),gaps.ToString()};
            for (int i=0;i<3;i++)
            {
                int left=x+(tile+14)*i;
                int tw=i==2 ? w-(tile+14)*2 : tile;
                c.Box(left,y,tw,96,White,10,Line);
                c.Text(labels[i],left+17,y+13,tw-30,23,14,Muted,600);
                int tone=i==0 ? Accent : i==1 ? 0xB5681A : 0x6E62A4;
                c.Text(values[i],left+17,y+36,tw-70,46,32,Ink,600);
                c.Box(left+tw-52,y+40,35,35,i==0? Tint : i==1 ? 0xFFF4E5 : 0xF0EDFA,10);
                c.Text(i==0 ? "\uEDA2" : i==1 ? "\uE7BA" : "\uE946",left+tw-52,y+40,35,35,18,tone,400,1,Icons);
            }
            y+=117;
            c.Text(session.QuickRan || issues+gaps>0 ? "Результаты проверки" : "Сведения о системе",x,y,w-150,32,19,Ink,600);
            if (session.QuickRan) c.Text($"{session.Started:HH:mm:ss}  ·  локально",x+w-150,y,150,32,13,Muted,400,2);
            if (!session.QuickRan && issues==0 && gaps==0)
            {
                rows=[new(State.Info,"Быстрая диагностика",
                    "Проверьте накопители, журналы и загрузку. Программа покажет замечания и недоступные данные.","F5"),
                    .. session.Rows(Section.Hardware), .. session.Rows(Section.Systems), .. session.Rows(Section.Storage)];
            }
            if (rows.Count==0) rows.Add(new(State.Info,"Нет замечаний в доступных данных","Подробности приведены в разделах проверки.","Сводка"));
        }
        else
        {
            string label=page switch
            {
                Section.Storage => focused ? "Показатели SMART" : "Устройства, разделы и тома",
                Section.Systems => "Установки Windows",
                Section.Events => focused ? "Накопители  ·  UTC" : "System и Application  ·  UTC",
                Section.Hardware => "Устройства текущего ПК",
                Section.Network => "Адаптеры и адреса",
                Section.Battery => "Питание и ёмкость батарей",
                Section.Boot => "Прошивка и параметры BCD",
                _ => $"Замечания — {session.Totals().Issues}   ·   Нет данных — {session.Totals().Gaps}"
            };
            c.Text(label,x,y,w-(page is Section.Network or Section.Systems ? 320 : 220),34,18,Ink,600);
            if (page==Section.Network)
            {
                var adapters=rows.Where(r=>r.Source=="GetAdaptersAddresses").ToList();
                int active=adapters.Count(r=>r.Configured);
                if (active>0 && active<adapters.Count)
                {
                    if (!showAll) rows=rows.Where(r=>r.Configured || r.Source!="GetAdaptersAddresses" || r.State!=State.Info).ToList();
                    Button(c,20,showAll ? $"С IP в сети ({active})" : $"Все ({adapters.Count})",x+w-297,y,155,34);
                }
                if (editing)
                {
                    y+=42;
                    c.Box(x,y,w-223,35,White,5,Accent);
                    c.Text("IPv4   "+destination+"|",x+10,y,w-246,35,15,Ink,600);
                    Button(c,18,"Запустить",x+w-208,y,106,35,true);
                    Button(c,19,"Отмена",x+w-93,y,93,35);
                }
                else Button(c,17,"Ping IPv4",x+w-130,y,130,34);
            }
            if (page==Section.Systems)
            {
                Button(c,23,"Целостность · SFC",x+w-309,y,154,34);
                Button(c,11,"Найти заново",x+w-146,y,146,34);
            }
            if (page is Section.Storage or Section.Events)
                Button(c,24,focused ? "Показать всё" : page==Section.Storage ? "SMART" : "Ошибки дисков",x+w-167,y,167,34,focused);
            if (page==Section.Report)
            {
                Button(c,14,"TXT",x+w-207,y,95,34);
                Button(c,15,"JSON",x+w-104,y,104,34,true);
                rows=[new(State.Info,"Экспорт TXT и JSON","Сохраняются результаты сеанса без IP-адресов, серийных номеров и содержимого событий. Выберите новый файл на надёжном носителе.","Локально")];
                foreach (var s in Session.ReportPages)
                {
                    var list=session.ReportRows(s);
                    var stats=Session.Counts(list);
                    rows.Add(new(State.Info,Session.Names[(int)s],list.Count==0 ? "Нет результатов." :
                        $"Записей — {list.Count}. С замечаниями — {stats.Issues}. Недоступно — {stats.Gaps}.","Сеанс"));
                }
            }
        }
        y+=45;
        trackY=y;
        trackX=x+w-9;
        viewport=Math.Max(1,height-y-34);
        var layout=new (int Height,int Choice,int Indent)[rows.Count];
        if (measuredWidth!=w || measured.Count>1024) { measured.Clear(); measuredWidth=w; }
        int total=0;
        int listLeft=x,width=w-18;
        for(int i=0;i<rows.Count;i++)
        {
            var row=rows[i];
            int ix=page==Section.Systems ? session.Targets.FindIndex(t=>row.Title.EndsWith(". "+t.Name,StringComparison.Ordinal)) : -1;
            int indent=page!=Section.Storage || focused || row.GroupHeader ? 0 :
                row.VolumeIndex!=null && row.PartitionNumber!=null ? 38 :
                row.DiskNumber!=null || row.VolumeIndex!=null ? 18 : 0;
            int available=width-indent-(ix>=0 ? 168 : 48);
            bool cache=page==Section.Events || page==Section.Overview;
            if (!cache || !measured.TryGetValue(row.Detail,out int h))
            {
                h=67+Math.Max(21,c.Text(row.Detail,0,0,available,200,14,Muted,wrap:true,measure:true));
                if (cache) measured[row.Detail]=h;
            }
            layout[i]=(h,ix,indent);
            total+=h+8;
        }
        limit=Math.Max(0,total-8-viewport);
        scroll=Math.Clamp(scroll,0,limit);
        y-=scroll;
        c.Clip(listLeft,trackY,width,viewport);
        for(int index=0;index<rows.Count;index++)
        {
            var row=rows[index];
            var (h,ix,indent)=layout[index];
            if (y+h<=trackY) { y+=h+8; continue; }
            if (y>=trackY+viewport) break;
            x=listLeft+indent;
            w=width-indent;
            int available=w-(ix>=0 ? 168 : 48);
            bool header=page==Section.Storage && row.GroupHeader;
            if (indent>0) c.Stroke(listLeft+6,y-8,listLeft+6,y+h,0xA6C9CA,2);
            c.Box(x,y,w,h,header ? Tint : White,9,header ? 0xA6C9CA : Line);
            int tone=Tone(row.State);
            c.Box(x+15,y+17,7,7,tone,4);
            int statusWidth=row.State switch {State.Normal or State.Partial=>215, State.Attention=>145, _=>105};
            c.Text(row.Title,x+30,y+7,w-statusWidth-50,25,16,Ink,600);
            c.Text(row.Status,x+w-statusWidth-15,y+8,statusWidth,23,13,tone,600,2);
            c.Text(row.Detail,x+30,y+34,available,Math.Max(18,h-60),14,Muted,wrap:true);
            c.Text(row.Source,x+30,y+h-25,available,20,12,0x4C6476);
            if (ix>=0)
            {
                if (session.Selected==session.Targets[ix]) c.Text("Выбрана",x+w-126,y+36,110,33,14,Accent,600,1);
                else Button(c,100+ix,"Выбрать",x+w-126,y+36,110,33);
            }
            y+=h+8;
        }
        c.Unclip();
        if (limit>0)
        {
            thumbH=Math.Clamp((int)((double)viewport*viewport/(viewport+limit)),Math.Min(32,viewport),viewport);
            thumbY=trackY+(int)Math.Round(scroll*(double)(viewport-thumbH)/limit);
            c.Box(trackX,trackY,8,viewport,Line,4);
            c.Box(trackX,thumbY,8,thumbH,dragging?Accent:0x678697,4);
        }
        if (page==Section.Overview && width>480)
            c.Text("F5  Проверить     ·     1–9, 0  Разделы     ·     Повторы учитываются отдельно",listLeft,height-30,width,24,13,Muted);
    }
}
