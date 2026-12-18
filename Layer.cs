using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using System.ComponentModel;

internal class Layer : Form
{
    const int WS_EX_LAYERED=0x80000, WS_EX_TOOLWINDOW=0x80, WS_EX_NOACTIVATE=0x08000000;
    [StructLayout(LayoutKind.Sequential, Pack=1)] struct Blend { public byte Op,Flags,Opacity,Format; }
    [DllImport("gdi32.dll")] static extern IntPtr CreateCompatibleDC(IntPtr dc);
    [DllImport("gdi32.dll")] static extern IntPtr SelectObject(IntPtr dc, IntPtr obj);
    [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr obj);
    [DllImport("gdi32.dll")] static extern bool DeleteDC(IntPtr dc);
    [DllImport("user32.dll",SetLastError=true)] static extern bool UpdateLayeredWindow(IntPtr hwnd,IntPtr screenDC,
        ref Point location, ref Size size, IntPtr dc, ref Point source, int key, ref Blend blend, int flags);
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr hwnd,IntPtr after,int x,int y,int w,int h,int flags);
    [DllImport("user32.dll")] internal static extern bool SetProcessDpiAwarenessContext(IntPtr value);
    protected override bool ShowWithoutActivation { get {return true;} }
    protected override CreateParams CreateParams
    {
        get {
            var cp=base.CreateParams;
            cp.ExStyle |= WS_EX_LAYERED|WS_EX_TOOLWINDOW|WS_EX_NOACTIVATE;
            return cp;
        }
    }
    internal Layer()
    {
        AutoScaleMode=AutoScaleMode.None;
        FormBorderStyle=FormBorderStyle.None;
        ShowInTaskbar=false;
        StartPosition=FormStartPosition.Manual;
        TopMost=true;
        Text="Codex 桌宠额度";
        Cursor=Cursors.Hand;
    }
    protected void Present(Bitmap bitmap, Point point, int opacity)
    {
        Size size=bitmap.Size;
        Point zero = Point.Empty;
        var alpha = new Blend {Opacity=(byte)Math.Round(opacity*2.55), Format=1};
        IntPtr dc=CreateCompatibleDC(IntPtr.Zero);
        IntPtr hb=IntPtr.Zero, old=IntPtr.Zero;
        try
        {
            hb=bitmap.GetHbitmap(Color.FromArgb(0));
            old=SelectObject(dc,hb);
            if(!UpdateLayeredWindow(Handle,IntPtr.Zero,ref point,ref size,dc,ref zero,0,ref alpha,2))
                throw new Win32Exception(Marshal.GetLastWin32Error());
        }
        finally
        {
            if(old!=IntPtr.Zero) SelectObject(dc,old);
            if(hb!=IntPtr.Zero) DeleteObject(hb);
            DeleteDC(dc);
        }
        // UpdateLayeredWindow can move/resize a visible HWND without a managed
        // WM_WINDOWPOSCHANGED. Resync the WinForms bounds before hit tests.
        UpdateBounds();
        if(!Visible) Show();
        MoveTo(point);
    }
    protected void MoveTo(Point pt)
    {
        SetWindowPos(Handle,new IntPtr(-1),pt.X,pt.Y,0,0,0x01|0x10|0x200);
    }
}
