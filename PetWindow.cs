using System;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Automation;

// Look for desktop and pet windows without reading window titles or content.
internal sealed class PetWindow
{
    public IntPtr Handle;
    public uint Pid;
    public string AppPath;
    public Rectangle Host;
    public float Scale;

    private delegate bool EnumProc(IntPtr h, IntPtr param);
    [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc callback, IntPtr arg);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] static extern bool IsIconic(IntPtr h);
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out RECT r);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll")] static extern int GetWindowLongW(IntPtr h, int key);
    [DllImport("user32.dll")] static extern uint GetDpiForWindow(IntPtr h);
    [DllImport("user32.dll", CharSet=CharSet.Unicode)] static extern int GetClassName(IntPtr h, StringBuilder value, int n);
    [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr h, int kind, out int value, int n);
    [DllImport("kernel32.dll")] static extern IntPtr OpenProcess(uint desired, bool inherit, uint id);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode)] static extern bool QueryFullProcessImageName(IntPtr p, int flags, StringBuilder value, ref int size);
    [StructLayout(LayoutKind.Sequential)] struct RECT { public int L,T,R,B; }

    internal static bool OverlayStyle(int ex, int style)
    {
        // WS_EX_LAYERED + WS_EX_TOOLWINDOW. The click-through bit toggles on hover.
        return (ex & 0x80080) == 0x80080 && (style & 0x00C00000) == 0;
    }

    internal static bool IsApp(string path)
    {
        if (String.IsNullOrEmpty(path)) return false;
        string file = Path.GetFileName(path);
        if (!String.Equals(file,"ChatGPT.exe",StringComparison.OrdinalIgnoreCase)
            && !String.Equals(file,"Codex.exe",StringComparison.OrdinalIgnoreCase)) return false;
        string dir = Path.GetDirectoryName(path);
        string programs = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        return (dir.StartsWith(Path.Combine(programs,"WindowsApps","OpenAI.Codex_"),StringComparison.OrdinalIgnoreCase)
                && dir.EndsWith(@"__2p2nqsd0c76g0\app", StringComparison.OrdinalIgnoreCase))
            || String.Equals(dir, Path.Combine(programs,"OpenAI","Codex"), StringComparison.OrdinalIgnoreCase);
    }

    private static string AppImage(uint pid)
    {
        IntPtr p = OpenProcess(0x1000, false, pid);
        if (p == IntPtr.Zero) return null;
        try
        {
            int n = 2048;
            var path = new StringBuilder(n);
            return QueryFullProcessImageName(p, 0, path, ref n) ? path.ToString() : null;
        }
        finally { CloseHandle(p); }
    }

    internal static bool MainStyle(int ex,int style)
    {
        const int ToolWindow=0x80, NoActivate=0x08000000, AppWindow=0x40000;
        const int Child=0x40000000, MinimizeBox=0x20000, ThickFrame=0x40000;
        return (ex&(ToolWindow|NoActivate))==0 && (style&Child)==0 &&
            ((ex&AppWindow)!=0 || (style&(MinimizeBox|ThickFrame))==(MinimizeBox|ThickFrame));
    }
    internal static bool MainCandidate(IntPtr h)
    {
        // Minimized windows and windows on another virtual desktop still count.
        return IsWindowVisible(h) && MainStyle(GetWindowLongW(h,-20),GetWindowLongW(h,-16));
    }
    public static bool DesktopRunning()
    {
        bool multiple;
        return DesktopRunning(out multiple);
    }
    internal static bool DesktopRunning(out bool multiple)
    {
        int mains=0,pets=0;
        uint mainPid=0,petPid=0;
        EnumWindows(delegate(IntPtr h,IntPtr unused){
            if(!IsWindowVisible(h)) return true;
            int ex=GetWindowLongW(h,-20),style=GetWindowLongW(h,-16);
            bool main=MainStyle(ex,style);
            if(!main && !OverlayStyle(ex,style)) return true;
            var cls=new StringBuilder(96);
            GetClassName(h,cls,cls.Capacity);
            if(cls.ToString()!="Chrome_WidgetWin_1") return true;
            uint pid;
            if(GetWindowThreadProcessId(h,out pid)==0 || !IsApp(AppImage(pid))) return true;
            if(main){mains++;mainPid=pid;}
            else if(new PetWindow{Handle=h,Pid=pid}.Update()){pets++;petPid=pid;}
            return mains<2 && (mains==0 || pets<2);
        },IntPtr.Zero);
        multiple=mains>1 || pets>1 || (mainPid!=0 && petPid!=0 && mainPid!=petPid);
        return mains>0;
    }

    public bool Update()
    {
        uint pid;
        int hidden;
        RECT r;
        if (!IsWindowVisible(Handle) || IsIconic(Handle)
            || GetWindowThreadProcessId(Handle, out pid) == 0 || pid != Pid
            || !OverlayStyle(GetWindowLongW(Handle, -20), GetWindowLongW(Handle, -16))
            || (DwmGetWindowAttribute(Handle, 14, out hidden, 4) == 0 && hidden != 0)
            || !GetWindowRect(Handle,out r)) return false;
        var rect = Rectangle.FromLTRB(r.L,r.T,r.R,r.B);
        uint dpi = GetDpiForWindow(Handle);
        Scale = dpi >= 72 && dpi <= 768 ? dpi/96f : 1f;
        if (rect.Width < 80 * Scale || rect.Height < 80 * Scale) return false;
        Host = rect;
        return true;
    }

    public static PetWindow Find()
    {
        PetWindow best = null;
        int bestScore = -1;
        EnumWindows(delegate(IntPtr h, IntPtr unused) {
            if (!IsWindowVisible(h)) return true;
            int ex = GetWindowLongW(h, -20);
            if (!OverlayStyle(ex,GetWindowLongW(h,-16))) return true;
            var cls = new StringBuilder(96);
            GetClassName(h,cls,cls.Capacity);
            if (cls.ToString() != "Chrome_WidgetWin_1") return true;
            uint pid;
            GetWindowThreadProcessId(h,out pid);
            string path = AppImage(pid);
            if (!IsApp(path)) return true;
            var item = new PetWindow {Handle=h, Pid=pid, AppPath=path};
            if (!item.Update()) return true;
            int score = ((ex & 8)!=0 ? 8 : 0) + ((ex & 32)!=0 ? 4 : 0)
                + (item.Host.Height >= item.Host.Width ? 2 : 0);
            if (score > bestScore) { best=item; bestScore=score; }
            return true;
        }, IntPtr.Zero);
        return best;
    }

    // No accessible text, titles or conversation data. Read just the image's
    // bounding rectangle on a background thread. The pet can move within its host.
    public static Rectangle? ImageOffset(IntPtr hwnd, uint pid, float scale)
    {
        uint current;
        RECT before, after;
        if (GetWindowThreadProcessId(hwnd,out current)==0 || current!=pid || !GetWindowRect(hwnd,out before))
            return null;
        var root = AutomationElement.FromHandle(hwnd);
        if (root == null) return null;
        var images = root.FindAll(TreeScope.Descendants,
            new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Image));
        Rectangle best = Rectangle.Empty;
        foreach (AutomationElement image in images)
        {
            var info = image.Current;
            var r = info.BoundingRectangle;
            if (r.IsEmpty || r.Width < 36*scale || r.Height < 36*scale
                || r.Width > 480*scale || r.Height > 480*scale || info.IsOffscreen) continue;
            if (r.Width*r.Height > best.Width*best.Height)
                best = new Rectangle((int)Math.Round(r.X)-before.L, (int)Math.Round(r.Y)-before.T,
                    (int)Math.Round(r.Width), (int)Math.Round(r.Height));
        }
        if (best.IsEmpty || !GetWindowRect(hwnd,out after) || !before.Equals(after)) return null;
        return best;
    }

    public Rectangle Anchor(Rectangle? measured)
    {
        if (measured.HasValue)
        {
            Rectangle box = measured.Value;
            box.Offset(Host.Location);
            if (Host.IntersectsWith(box)) return box;
        }
        int side = (int)Math.Min(126*Scale, Math.Min(Host.Width,Host.Height)*0.52);
        int cx = Host.Right - Math.Min((int)(Host.Width*0.31),(int)(166*Scale));
        int cy = Host.Bottom - Math.Min((int)(Host.Height*0.29),(int)(153*Scale));
        return new Rectangle(cx-side/2,cy-side/2,side,side);
    }
}

internal static class PetDock
{
    public static int Limit(int value,int low,int high) { return Math.Max(low,Math.Min(high,value)); }
    public static Point Fit(Point pos, Size size, Rectangle area)
    {
        return new Point(Limit(pos.X,area.Left,area.Right-size.Width),Limit(pos.Y,area.Top,area.Bottom-size.Height));
    }

    // When hovering at the bottom of a display, grow upwards instead of
    // moving out from under the pointer. Keep the compact card at the same y.
    public static Point Locate(Rectangle pet, Rectangle area, Size compact, float dpi, Point delta)
    {
        int gap = (int)Math.Round(4*dpi);
        int left = pet.Left-compact.Width-gap;
        int right = pet.Right+gap;
        int x = left>=area.Left || (right+compact.Width>area.Right && pet.Left-area.Left>=area.Right-pet.Right) ? left : right;
        int y = pet.Top + (pet.Height-compact.Height)/2;
        return Fit(new Point(x+(int)Math.Round(delta.X*dpi), y+(int)Math.Round(delta.Y*dpi)),compact,area);
    }
}
