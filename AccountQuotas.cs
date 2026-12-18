using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

// All dictionary access is on the UI thread. The CLI itself runs on a worker.
internal sealed class AccountQuotas
{
    sealed class Entry
    {
        internal Task<QuotaSnapshot> Pending;
        internal QuotaSnapshot Value;
        internal DateTime At;
    }
    readonly Dictionary<string,Entry> entries=new Dictionary<string,Entry>(StringComparer.OrdinalIgnoreCase);
    readonly Func<string,string,QuotaSnapshot> reader;
    internal AccountQuotas(Func<string,string,QuotaSnapshot> read){reader=read;}
    internal void Forget(string home){if(home!=null) entries.Remove(home);}
    internal void Clear(){entries.Clear();}
    internal static bool Fresh(QuotaSnapshot value,DateTime time,DateTime now)
    {
        return value!=null && now>=time && now-time<TimeSpan.FromSeconds(60)
            && (!value.FiveReset.HasValue || value.FiveReset.Value>now)
            && (!value.WeekReset.HasValue || value.WeekReset.Value>now);
    }
    internal Task<QuotaSnapshot> Read(string exe,string home,bool force)
    {
        string key=home??String.Empty;
        Entry entry;
        if(!entries.TryGetValue(key,out entry)) entries.Add(key,entry=new Entry());
        if(entry.Pending!=null) return entry.Pending;
        if(!force && Fresh(entry.Value,entry.At,DateTime.Now)) return Task.FromResult(entry.Value);
        entry.Pending=Query(entry,exe,home);
        return entry.Pending;
    }
    async Task<QuotaSnapshot> Query(Entry entry,string exe,string home)
    {
        // Ensure the task is assigned even for an instant response.
        await Task.Yield();
        entry.Value=null;
        try
        {
            var result=await Task.Run(()=>reader(exe,home));
            entry.At=DateTime.Now;
            entry.Value=result;
            return result;
        }
        finally {entry.Pending=null;}
    }
}

internal sealed class AccountCommand : ToolStripMenuItem
{
    internal enum Kind { Refresh, Add, Rename, Remove }
    readonly float scale;
    readonly Kind kind;
    internal AccountCommand(Kind command,float zoom,int width,EventHandler action)
        :base(command==Kind.Refresh?"刷新全部额度":command==Kind.Add?"添加账号…":
              command==Kind.Rename?"修改账号名称…":"删除账号…",null,action)
    {
        scale=zoom;
        kind=command;
        AutoSize=false;
        Size=new Size(width,Px(32));
    }
    int Px(float n){return (int)Math.Round(n*scale);}
    internal bool IsRefresh {get{return kind==Kind.Refresh;}}
    protected override void OnPaint(PaintEventArgs e)
    {
        var g=e.Graphics;
        g.SmoothingMode=SmoothingMode.AntiAlias;
        var hover=kind==Kind.Remove?Color.FromArgb(255,236,237):Color.FromArgb(216,235,252);
        using(var bg=new SolidBrush(Enabled && Selected?hover:Color.White))
            g.FillRectangle(bg,0,0,Width,Height);
        int x=Px(15),y=Height/2,r=Px(5);
        var ink=!Enabled?Color.FromArgb(148,156,166):kind==Kind.Remove?Color.FromArgb(174,43,55):
            kind==Kind.Add?Color.FromArgb(8,117,96):Color.FromArgb(49,78,115);
        using(var pen=new Pen(ink,1.5f*scale))
        {
            if(IsRefresh)
            {
                g.DrawArc(pen,x-r,y-r,r*2,r*2,15,302);
                g.DrawLines(pen,new[]{new Point(x+r,y-r-Px(1)),new Point(x+r,y-Px(2)),new Point(x,y-Px(2))});
            }
            else if(kind==Kind.Remove)
            {
                g.DrawLine(pen,x-r-Px(1),y-Px(4),x+r+Px(1),y-Px(4));
                g.DrawLine(pen,x-Px(2),y-Px(6),x+Px(2),y-Px(6));
                g.DrawLines(pen,new[]{new Point(x-Px(4),y-Px(2)),new Point(x-Px(3),y+r),
                    new Point(x+Px(3),y+r),new Point(x+Px(4),y-Px(2))});
                g.DrawLine(pen,x,y-Px(1),x,y+Px(3));
            }
            else if(kind==Kind.Rename)
            {
                g.DrawPolygon(pen,new[]{new Point(x-r,y+r),new Point(x-r+Px(1),y+Px(1)),
                    new Point(x+Px(2),y-r),new Point(x+r,y-Px(2)),new Point(x-Px(1),y+r-Px(1))});
                g.DrawLine(pen,x,y-Px(3),x+Px(3),y);
            }
            else
            {
                g.DrawLine(pen,x-r,y,x+r,y);g.DrawLine(pen,x,y-r,x,y+r);
            }
        }
        using(var font=new Font("Microsoft YaHei UI",12.5f*scale,GraphicsUnit.Pixel))
            TextRenderer.DrawText(g,Text,font,new Rectangle(Px(28),0,Width-Px(35),Height),ink,
                TextFormatFlags.NoPrefix|TextFormatFlags.SingleLine|TextFormatFlags.VerticalCenter|TextFormatFlags.NoPadding);
    }
}

internal sealed class BalanceRow : ToolStripMenuItem
{
    internal readonly AccountSlot Slot;
    internal QuotaSnapshot Snapshot {get;private set;}
    internal string LoginHint="";
    internal bool Loading {get;private set;}
    internal bool Failed {get;private set;}
    readonly float scale;
    internal bool FiveSoon {get;private set;}
    internal bool WeekSoon {get;private set;}
    DateTime? refreshAfter;
    internal bool ResetDue(DateTime now)
    {
        // Only schedule a boundary we observed in the future. If the server
        // returns an expired time, keep the normal refresh cadence.
        return refreshAfter.HasValue && now>=refreshAfter.Value && (now-refreshAfter.Value).TotalSeconds>=2;
    }
    internal void RefreshSoon(DateTime now)
    {
        bool five=Snapshot!=null && ResetPanel.Soon(Snapshot.FiveReset,now);
        bool week=Snapshot!=null && ResetPanel.Soon(Snapshot.WeekReset,now);
        if(five==FiveSoon && week==WeekSoon) return;
        FiveSoon=five;WeekSoon=week;
        Invalidate();
    }
    static readonly Color Ink=Color.FromArgb(32,45,65), Quiet=Color.FromArgb(84,103,126);
    internal BalanceRow(AccountSlot slot,float zoom,bool current) : base(slot==null?"账号    5 小时剩余    7 天剩余":slot.Name)
    {
        Slot=slot;scale=zoom;
        Checked=current;
        AutoSize=false;
        Size=new Size(Px(342),Px(slot==null?34:38));
        Enabled=slot!=null;
        if(slot!=null) Set(null,false);
    }
    int Px(float n){return (int)Math.Round(n*scale);}
    public override Size GetPreferredSize(Size proposedSize)
    {
        return scale==0?base.GetPreferredSize(proposedSize):Size;
    }
    static string Percent(int? number){return number.HasValue ? number.Value+"%" : "—";}
    internal void Set(QuotaSnapshot value,bool failed)
    {
        Snapshot=value;
        Failed=failed;
        Loading=value==null && !failed;
        string summary=Loading?"查询中":failed?"暂不可用，请检查登录和网络":
            "5 小时剩余 "+Percent(value.Five)+"，7 天剩余 "+Percent(value.Week);
        DateTime now=DateTime.Now;
        refreshAfter=null;
        if(value!=null)
            foreach(var reset in new[]{value.FiveReset,value.WeekReset})
                if(reset>now && (!refreshAfter.HasValue || reset<refreshAfter)) refreshAfter=reset;
        RefreshSoon(now);
        if(value!=null)
            summary+="，5 小时重置 "+ResetPanel.Stamp(value.FiveReset,now,true)+"，7 天重置 "+ResetPanel.Stamp(value.WeekReset,now,true);
        AccessibleName=Text+"，"+summary+(Checked?"，已选择":"");
        Invalidate();
    }
    void Write(Graphics g,string s,int left,int width,Color color,bool bold,bool center,float size)
    {
        using(var font=new Font("Microsoft YaHei UI",size*scale,bold?FontStyle.Bold:FontStyle.Regular,GraphicsUnit.Pixel))
        {
            var flags=TextFormatFlags.NoPrefix|TextFormatFlags.SingleLine|TextFormatFlags.VerticalCenter|TextFormatFlags.EndEllipsis|TextFormatFlags.NoPadding;
            if(center) flags|=TextFormatFlags.HorizontalCenter;
            TextRenderer.DrawText(g,s,font,new Rectangle(Px(left),0,Px(width),Height),color,flags);
        }
    }
    void Number(Graphics g,int x,int? value,Color normal,bool soon)
    {
        Color ink=!value.HasValue?Quiet:value<10?Color.FromArgb(181,41,54):
            value<20?Color.FromArgb(154,82,9):normal;
        Write(g,Percent(value),x,94,ink,true,true,13);
        if(soon)
            using(var dot=new SolidBrush(ResetPanel.Orange))
                g.FillEllipse(dot,Px(x+72),Height/2-Px(3),Px(6),Px(6));
        if(value.HasValue)
        {
            var bar=new Rectangle(Px(x+21),Height-Px(7),Px(52),Math.Max(2,Px(2)));
            using(var neutral=new SolidBrush(Color.FromArgb(218,227,235)))g.FillRectangle(neutral,bar);
            bar.Width=(int)Math.Round(bar.Width*value.Value/100.0);
            if(bar.Width>0)using(var fill=new SolidBrush(ink))g.FillRectangle(fill,bar);
        }
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        var g=e.Graphics;
        g.SmoothingMode=SmoothingMode.AntiAlias;
        Color bg=Slot==null?Color.FromArgb(242,246,250):Selected?Color.FromArgb(216,235,252):
            Checked?Color.FromArgb(232,248,244):Color.White;
        using(var b=new SolidBrush(bg)) g.FillRectangle(b,0,0,Width,Height);
        if(Slot==null)
        {
            Write(g,"账号",28,110,Quiet,true,false,12);
            Write(g,"5 小时剩余",144,94,Quiet,true,true,12);
            Write(g,"7 天剩余",239,94,Quiet,true,true,12);
            return;
        }
        if(Checked)
        {
            int y=Height/2;
            using(var pen=new Pen(Color.FromArgb(13,121,98),Math.Max(1.8f,2*scale)))
                g.DrawLines(pen,new[]{new Point(Px(9),y),new Point(Px(13),y+Px(4)),new Point(Px(21),y-Px(5))});
        }
        Write(g,Slot.Name,28,115,Ink,Checked,false,13);
        if(Loading || Failed)
            Write(g,Loading?"查询中…":"暂不可用",144,189,Failed?Color.FromArgb(156,78,12):Quiet,false,true,12);
        else
        {
            Number(g,144,Snapshot.Five,Color.FromArgb(8,117,96),FiveSoon);
            Number(g,239,Snapshot.Week,Color.FromArgb(33,95,166),WeekSoon);
        }
    }
}

// Fixed-height, non-clickable preview. The menu and the hit targets never move.
internal sealed class ResetPanel : ToolStripMenuItem
{
    internal static readonly Color Orange=Color.FromArgb(232,126,23);
    static readonly Color Ink=Color.FromArgb(32,49,72),Muted=Color.FromArgb(84,103,126);
    readonly float scale;
    BalanceRow hovered;
    string heading="",hint="",footer="";
    readonly string[] names=new string[2],times=new string[2],left=new string[2];
    readonly bool[] soon=new bool[2];
    internal ResetPanel(float zoom,int width) : base("额度重置时间")
    {
        scale=zoom;
        Enabled=false;
        AutoSize=false;
        Size=new Size(width,Px(106));
    }
    int Px(int n){return (int)Math.Round(n*scale);}
    internal static bool Soon(DateTime? at,DateTime now)
    {
        return at.HasValue && at.Value>now && (at.Value-now).TotalMinutes<=60;
    }
    internal static string Stamp(DateTime? at,DateTime now,bool detail)
    {
        if(!at.HasValue) return "暂无时间";
        int day=(at.Value.Date-now.Date).Days;
        string prefix=day==0?"今天 ":day==1?"明天 ":"";
        string format=detail?"MM/dd HH:mm:ss":prefix.Length==0?"MM/dd HH:mm":"HH:mm";
        if(at.Value.Year!=now.Year && detail) format="yyyy/MM/dd HH:mm:ss";
        return prefix+at.Value.ToString(format,CultureInfo.InvariantCulture);
    }
    internal static string Remaining(DateTime? at,DateTime now)
    {
        if(!at.HasValue) return "—";
        if(at.Value<=now) return "待更新";
        double seconds=(at.Value-now).TotalSeconds;
        if(seconds<60) return "剩 "+Math.Ceiling(seconds)+" 秒";
        return "剩 "+MeterArt.Until(at,now);
    }
    internal void Preview(BalanceRow row)
    {
        hovered=row;
        UpdateTimes(DateTime.Now);
    }
    internal void LeaveRow(BalanceRow row)
    {
        if(hovered==row) Preview(null);
    }
    static DateTime? Reset(BalanceRow row,int i)
    {
        if(row==null || row.Snapshot==null) return null;
        return i==0?row.Snapshot.FiveReset:row.Snapshot.WeekReset;
    }
    internal void UpdateTimes(DateTime now)
    {
        if(Owner==null || IsDisposed) return;
        bool detail=hovered!=null;
        heading=detail?hovered.Slot.Name+" · 重置时间":"最早重置";
        hint=detail?hovered.LoginHint:"移到账号上查看两档时间";
        footer=detail?(hovered.Checked?"当前账号 · 点击返回当前窗口":"点击切换会重启桌面应用，请先等任务结束"):
            "橙点表示 1 小时内重置 · 按本机时间显示";
        string summary=heading;
        for(int i=0;i<2;i++)
        {
            var row=hovered;
            bool pending=false,failed=false,expired=false;
            if(!detail)
            {
                foreach(ToolStripItem item in Owner.Items)
                {
                    var candidate=item as BalanceRow;
                    if(candidate==null || candidate.Slot==null) continue;
                    pending|=candidate.Loading;
                    failed|=candidate.Failed;
                    DateTime? at=Reset(candidate,i);
                    if(!at.HasValue) continue;
                    if(at<=now){expired=true;continue;}
                    if(row==null || at<Reset(row,i)) row=candidate;
                }
                if(pending) hint="正在查询其他账号…";
                else if(failed) hint="部分账号暂不可用";
            }
            DateTime? reset=Reset(row,i);
            names[i]=detail || row==null?"":row.Slot.Name;
            times[i]=Stamp(reset,now,detail);
            if(row==null)
                times[i]=pending?"查询中…":expired?"待更新":failed?"暂无数据":"暂无时间";
            else if(row.Loading || row.Failed) times[i]=row.Loading?"查询中…":"暂不可用";
            left[i]=Remaining(reset,now);
            soon[i]=Soon(reset,now);
            summary+=(i==0?"，5 小时 ":"，7 天 ")+names[i]+" "+times[i]+" "+left[i]+(soon[i]?" 即将重置":"");
        }
        summary+=" "+hint+" "+footer;
        if(AccessibleName==summary) return;
        AccessibleName=summary;
        Invalidate();
    }
    void Label(Graphics g,string s,int x,int y,int width,Color ink,bool bold,bool right,int size)
    {
        using(var font=new Font("Microsoft YaHei UI",size*scale,bold?FontStyle.Bold:FontStyle.Regular,GraphicsUnit.Pixel))
        {
            var flags=TextFormatFlags.NoPrefix|TextFormatFlags.NoPadding|TextFormatFlags.VerticalCenter|
                TextFormatFlags.SingleLine|TextFormatFlags.EndEllipsis;
            if(right) flags|=TextFormatFlags.Right;
            TextRenderer.DrawText(g,s,font,new Rectangle(Px(x),Px(y),Px(width),Px(22)),ink,flags);
        }
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        var g=e.Graphics;
        using(var b=new SolidBrush(Color.FromArgb(241,246,251))) g.FillRectangle(b,0,0,Width,Height);
        using(var p=new Pen(Color.FromArgb(216,226,237))) g.DrawLine(p,0,0,Width,0);
        bool detail=hovered!=null;
        Label(g,heading,15,4,detail?167:92,Ink,true,false,12);
        Label(g,hint,detail?184:108,4,detail?143:219,Muted,false,true,11);
        for(int i=0;i<2;i++)
        {
            int y=30+i*24;
            var color=i==0?Color.FromArgb(8,117,96):Color.FromArgb(33,95,166);
            Label(g,i==0?"5 小时":"7 天",15,y,46,color,true,false,12);
            if(!detail) Label(g,names[i],63,y,94,Ink,false,false,11);
            Label(g,times[i],detail?65:159,y,detail?168:86,Ink,true,false,12);
            Label(g,left[i],244,y,83,soon[i]?Color.FromArgb(163,74,7):Muted,soon[i],true,12);
        }
        Label(g,footer,15,81,312,Muted,false,false,11);
    }
}
