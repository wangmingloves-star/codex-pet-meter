using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Globalization;
using System.Runtime.InteropServices;

internal static class MeterArt
{
    internal const int W=194, H=97, Tall=186;
    internal static readonly Color Mint = Color.FromArgb(104,238,200);
    internal static readonly Color Blue = Color.FromArgb(136,191,255);
    static readonly Color Label = Color.FromArgb(229,235,245), Muted = Color.FromArgb(167,181,200);
    static readonly Color Amber = Color.FromArgb(255,199,94), Red = Color.FromArgb(255,116,127);
    public static Size Measure(float scale, bool open)
    {
        return new Size((int)Math.Ceiling(W*scale),(int)Math.Ceiling((open?Tall:H)*scale));
    }
    public static Color Accent(int? pct, Color normal)
    {
        return !pct.HasValue ? Muted : pct<10 ? Red : pct<20 ? Amber : normal;
    }

    private static GraphicsPath Rounded(float x,float y,float w,float h,float radius)
    {
        var p = new GraphicsPath();
        float d=Math.Min(radius*2,Math.Min(w,h));
        p.AddArc(x,y,d,d,180,90);
        p.AddArc(x+w-d,y,d,d,270,90);
        p.AddArc(x+w-d,y+h-d,d,d,0,90);
        p.AddArc(x,y+h-d,d,d,90,90);
        p.CloseFigure();
        return p;
    }
    static void Pill(Graphics g, Color c, float x,float y,float w,float h)
    {
        if(w<=0) return;
        using(var shape=Rounded(x,y,w,h,h/2))
        using(var b=new SolidBrush(c)) g.FillPath(b,shape);
    }

    static void Text(Graphics g, string value, float x, float y, float size, Color c, bool right=false, bool number=false, bool heavy=false)
    {
        using (var font = new Font(number ? "Segoe UI" : "Microsoft YaHei UI", size, heavy?FontStyle.Bold:FontStyle.Regular,GraphicsUnit.Pixel))
        using (var brush = new SolidBrush(c))
        using (var fmt=(StringFormat)StringFormat.GenericTypographic.Clone())
        {
            fmt.Alignment = right ? StringAlignment.Far : StringAlignment.Near;
            fmt.LineAlignment = StringAlignment.Center;
            fmt.FormatFlags |= StringFormatFlags.NoWrap;
            using(var path = new GraphicsPath(FillMode.Winding))
            {
                path.AddString(value,font.FontFamily,(int)font.Style,size,new PointF(x,y),fmt);
                g.FillPath(brush,path);
            }
        }
    }
    static void Row(Graphics g, int y, string name, int? pct, Color normal)
    {
        Color c=Accent(pct,normal);
        Text(g,name,19,y,12,Label,false,false,true);
        Pill(g,Color.FromArgb(54,68,87),65,y-3.25f,68,6.5f);
        if (pct.HasValue && pct.Value>0)
        {
            float filled=Math.Max(2,68*pct.Value/100f);
            Pill(g,c,65,y-3.25f,filled,6.5f);
        }
        Text(g,pct.HasValue?pct+"%":"—",175,y-0.4f,14.5f,c,true,true,true);
    }
    public static string Until(DateTime? at, DateTime now)
    {
        if (!at.HasValue) return "—";
        int min=(int)Math.Ceiling((at.Value-now).TotalMinutes);
        if (min<=0) return "待更新";
        if (min>=1440) return (min/1440)+"天"+((min%1440)/60)+"时";
        if (min>=60) return (min/60)+"时"+(min%60)+"分";
        return min+"分钟";
    }
    static void TimeRow(Graphics g,int y,string title,DateTime? at,DateTime now,Color accent)
    {
        Text(g,title,19,y,11.4f,accent,false,true,true);
        string stamp = at.HasValue ? at.Value.ToString("MM/dd  HH:mm",CultureInfo.InvariantCulture) : "暂无数据";
        Text(g,stamp,45,y,11.8f,Label,false,at.HasValue);
        Text(g,Until(at,now),175,y,11.3f,Muted,true);
    }

    public static Bitmap Draw(float scale, bool expanded, bool above, QuotaSnapshot data, DateTime now,
                              string status, bool stale, bool busy, string account="主账号")
    {
        int height = expanded ? Tall : H;
        Size size=Measure(scale,expanded);
        var bitmap = new Bitmap(size.Width,size.Height,PixelFormat.Format32bppPArgb);
        using (var g=Graphics.FromImage(bitmap))
        {
            g.Clear(Color.Transparent);
            g.ScaleTransform(scale,scale);
            g.SmoothingMode=SmoothingMode.AntiAlias;
            g.PixelOffsetMode=PixelOffsetMode.HighQuality;
            g.TextRenderingHint=TextRenderingHint.AntiAlias;
            for(int i=4;i>0;i--)
            using (var p=Rounded(5-i,6-i,W-10+2*i,height-11+2*i,16+i))
            using (var b=new SolidBrush(Color.FromArgb(5+(4-i)*5,3,7,15))) g.FillPath(b,p);
            using (var p=Rounded(5,5,W-10,height-10,16))
            using (var b=new LinearGradientBrush(new Rectangle(4,4,W-8,height-8),Color.FromArgb(251,32,44,63),Color.FromArgb(251,19,27,40),50f))
            using (var pen=new Pen(Color.FromArgb(76,197,217,241),0.9f))
            {
                g.FillPath(b,p);g.DrawPath(pen,p);
            }
            int rowOff = expanded && above ? Tall-H : 0;
            Text(g,account,19,rowOff+21,11.4f,Label,false,false,true);
            Text(g,"切换",160,rowOff+21,10.8f,Mint,true);
            using(var pen=new Pen(Mint,1.5f))
                g.DrawLines(pen,new[]{new PointF(166,rowOff+19.5f),new PointF(170,rowOff+23.5f),new PointF(174,rowOff+19.5f)});
            using(var line=new Pen(Color.FromArgb(49,183,202,225),0.9f))
                g.DrawLine(line,19,rowOff+34,175,rowOff+34);
            Row(g,rowOff+49,"5 小时",data==null?null:data.Five,Mint);
            Row(g,rowOff+73,"7 天",data==null?null:data.Week,Blue);
            if(stale || busy)
            {
                using(var b = new SolidBrush(stale ? Amber : Muted)) g.FillEllipse(b,179,rowOff+38,4.2f,4.2f);
            }
            if (expanded)
            {
                int y = above ? 5 : H-6;
                using(var pen=new Pen(Color.FromArgb(49,183,202,225),0.9f))
                    g.DrawLine(pen,19,above?Tall-H+5:y,175,above?Tall-H+5:y);
                Text(g,"重置时间",19,y+17,11.4f,Label,false,false,true);
                Text(g,stale ? (data==null?"读取失败":"上次数据") : (busy?"更新中":"剩余时长"),175,y+17,10.9f,stale?Amber:Muted,true);
                TimeRow(g,y+39,"5H",data==null?null:data.FiveReset,now,Mint);
                TimeRow(g,y+59,"7D",data==null?null:data.WeekReset,now,Blue);
                Text(g,status,19,y+78,10.4f,stale?Amber:Muted);
            }
        }
        return bitmap;
    }

    [DllImport("user32.dll")] static extern bool DestroyIcon(IntPtr h);
    public static Icon TrayIcon()
    {
        using (var bmp = new Bitmap(64,64,PixelFormat.Format32bppPArgb))
        {
            using (var g=Graphics.FromImage(bmp))
            {
                g.SmoothingMode=SmoothingMode.AntiAlias;
                using (var p=Rounded(1,1,62,62,17))
                using (var b=new SolidBrush(Color.FromArgb(26,37,55))) g.FillPath(b,p);
                Pill(g,Mint,12,17,40,11);
                Pill(g,Blue,12,36,27,11);
            }
            IntPtr h=bmp.GetHicon();
            try { using(var icon=Icon.FromHandle(h)) return (Icon)icon.Clone(); }
            finally { DestroyIcon(h); }
        }
    }
}
