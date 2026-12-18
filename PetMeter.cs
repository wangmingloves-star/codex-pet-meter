using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Windows.Forms;
using System.Drawing;
using System.Threading;
using System.Threading.Tasks;
using System.Runtime.InteropServices;
using System.Windows.Automation;

internal static class App
{
    internal const string Name="Codex 桌宠额度";
    static readonly string Folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"CodexPetMeter");
    public static readonly string Preferences = Path.Combine(Folder,"appearance.txt");
    static string lastStatus;
    static bool startedByTask;
    static string launcherCheck;
    private static bool reportStatus;
    // One bounded switch report, replaced on the next attempt. Diagnostics
    // must never interrupt a handoff after the old desktop has been closed.
    internal static void SwitchStatus(string stages)
    {
        if(!reportStatus) return;
        try
        {
            File.WriteAllText(Path.Combine(Folder,"last-switch.txt"),DateTime.Now.ToString("yyyy-MM-dd")+
                Environment.NewLine+stages,Encoding.UTF8);
        }
        catch(Exception e)
        {
            if(!PetMeter.Expected(e)) throw;
            Trace.WriteLine(e.GetType().Name);
        }
    }
    // One current, local diagnostic line. Never keep a history, account data or prompts.
    public static void Status(string state)
    {
        if (!reportStatus) return;
        if (state==lastStatus) return;
        try
        {
            Directory.CreateDirectory(Folder);
            File.WriteAllText(Path.Combine(Folder,"status.txt"),DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss")+(startedByTask?" 启动任务 ":" 手动启动 ")+state+launcherCheck,Encoding.UTF8);
            lastStatus=state;
        }
        catch (IOException e) { Trace.WriteLine(e.GetType().Name); }
        catch (UnauthorizedAccessException e) { Trace.WriteLine(e.GetType().Name); }
    }

    [STAThread]
    public static void Main(string[] args)
    {
        startedByTask=args.Length==1 && args[0]==CodexStart.Arg;
        Layer.SetProcessDpiAwarenessContext(new IntPtr(-4));
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException);
        if(!startedByTask && CodexStart.Migrating)
        {
            using(var setup=new StartSettings(true))
                if(setup.ShowDialog()!=DialogResult.Ignore) return;
        }
        bool first;
        using (var guard = new Mutex(true,@"Local\CodexPetMeter_6C1F11F3",out first))
        using (var signal = new EventWaitHandle(false,EventResetMode.AutoReset,@"Local\CodexPetMeter_6C1F11F3_Show"))
        {
            if (!first) { if(!startedByTask) signal.Set(); return; }
            launcherCheck=File.Exists(AccountLauncher.Alias)?" · 已找到账号窗口启动入口":" · 请检查窗口启动别名";
            reportStatus=true;
            App.Status("启动");
            try
            {
                using (var meter = new PetMeter(signal)) Application.Run();
                App.Status("已退出");
            }
            catch (Exception e)
            {
                App.Status("启动或显示出错 "+e.GetType().Name+" "+e.HResult);
                MessageBox.Show("桌宠额度组件遇到问题，请重新打开。"+Environment.NewLine+e.GetType().Name,App.Name);
            }
            finally { guard.ReleaseMutex(); }
        }
    }
}

internal sealed class Options
{
    public int Zoom=100, Alpha=96;
    public Point Offset=Point.Empty;
    public static Options Load()
    {
        var s=new Options();
        try
        {
            if(!File.Exists(App.Preferences)) return s;
            string[] values=File.ReadAllText(App.Preferences).Trim().Split(',');
            int z,a,x,y;
            if(values.Length==4 && Int32.TryParse(values[0],out z) && Int32.TryParse(values[1],out a)
                && Int32.TryParse(values[2],out x) && Int32.TryParse(values[3],out y))
            {
                s.Zoom=PetDock.Limit(z,80,135); s.Alpha=PetDock.Limit(a,65,100);
                s.Offset=new Point(PetDock.Limit(x,-4000,4000),PetDock.Limit(y,-4000,4000));
            }
        }
        catch(IOException e) { App.Status("无法读取外观 "+e.GetType().Name); }
        catch(UnauthorizedAccessException e) { App.Status("无法读取外观 "+e.GetType().Name); }
        return s;
    }
    public bool Save()
    {
        try {
            Directory.CreateDirectory(Path.GetDirectoryName(App.Preferences));
            File.WriteAllText(App.Preferences,String.Join(",",Zoom,Alpha,Offset.X,Offset.Y));
            return true;
        }
        catch(IOException e) { App.Status("保存失败 "+e.GetType().Name); return false; }
        catch(UnauthorizedAccessException e) { App.Status("保存失败 "+e.GetType().Name); return false; }
    }
}

internal sealed partial class PetMeter : Layer
{
    readonly System.Windows.Forms.Timer tick = new System.Windows.Forms.Timer();
    readonly Stopwatch clock = Stopwatch.StartNew();
    readonly NotifyIcon tray = new NotifyIcon();
    readonly ContextMenuStrip actions = new ContextMenuStrip();
    readonly ToolStripMenuItem info = new ToolStripMenuItem();
    readonly Options prefs = Options.Load();
    readonly Icon icon=MeterArt.TrayIcon();
    readonly EventWaitHandle showSignal;
    readonly Func<PetWindow> findPet;
    readonly Func<PetWindow,bool> updatePet;
    readonly AccountQuotas quotas;
    readonly SemaphoreSlim menuWorkers=new SemaphoreSlim(2,2);
    CancellationTokenSource menuSession;
    readonly System.Windows.Forms.Timer menuLife=new System.Windows.Forms.Timer();
    long nextMenuCheck,nextResetCheck;
    ResetPanel resets;
    readonly AccountBook book;
    readonly Action<AccountSlot> openWindow;
    readonly ContextMenuStrip accountMenu=new ContextMenuStrip();
    AccountSlot selected=AccountSlot.Primary;
    int selectionVersion;
    bool onHeader,choosing;
    readonly Func<bool> isDesktopRunning;
    DesktopLifetime lifetime=new DesktopLifetime();
    long nextDesktopCheck;
    PetWindow target;
    Rectangle? image;
    Rectangle lastHost;
    float lastDpi, lastScale;
    long nextImage, nextFetch, nextDraw, hoverStart, lastMove;
    bool busy, scanning, stale, dragging, moved, expanded, dirty=true, wasAbove;
    volatile bool quitting;
    readonly SingleDesktop single;
    Task checkingDesktop;
    long nextInventory;
    Point startMouse, startPos, lastPos;
    Rectangle card, work;
    QuotaSnapshot data;
    DateTime updated;
    string note="正在读取额度";
    internal PetMeter(EventWaitHandle signal)
        : this(signal,PetWindow.Find,window=>window.Update(),null,PetWindow.DesktopRunning) { }
    internal PetMeter(EventWaitHandle signal, Func<PetWindow> find, Func<PetWindow,bool> update,
                      Func<string,string,QuotaSnapshot> read, Func<bool> desktop,
                      AccountBook accounts=null, Action<AccountSlot> launch=null,
                      SharedLogins sessions=null,DesktopActions controls=null)
    {
        book=accounts??new AccountBook(AccountBook.AppRoot);
        logins=sessions;
        if(read==null)
        {
            single=new SingleDesktop();
            logins=new SharedLogins(book,SharedLogins.DefaultHome,QuotaReader.Identify);
            read=logins.ReadQuota;
        }
        if(logins!=null)
        {
            desktopActions=controls??new DesktopActions();
            if(single!=null) desktopActions.Focus=single.Focus;
            confirmed=false;
        }
        try {selected=logins==null?book.ReadPrimary():logins.Last();}
        catch(IOException){App.Status("无法读取主账号名称");}
        catch(UnauthorizedAccessException){App.Status("没有读取主账号名称的权限");}
        openWindow=launch;
        findPet=find;
        updatePet=update;
        quotas=new AccountQuotas(read);
        isDesktopRunning=desktop;
        showSignal=signal;
        // Bind the native handle and synchronization context before a worker can finish.
        CreateHandle();
        actions.ShowImageMargin=false;
        actions.ShowCheckMargin=true;
        info.Enabled=false;
        actions.Items.Add(info);
        actions.Items.Add("切换账号…",null,delegate{BeginInvoke((Action)ShowAccounts);});
        actions.Items.Add("立即刷新",null,delegate{RefreshNow();});
        actions.Items.Add("还原位置",null,delegate{prefs.Offset=Point.Empty; Persist();});
        AddSizes("大小",new int[]{85,100,115,130},true);
        AddSizes("不透明度",new int[]{70,85,96,100},false);
        actions.Items.Add(new ToolStripSeparator());
        actions.Items.Add("随 Codex 启动…",null,delegate{using(var settings=new StartSettings(false)) settings.ShowDialog();});
        if(logins!=null) actions.Items.Add("退出 ChatGPT 和组件",null,delegate{CloseDesktop(true);});
        actions.Items.Add("仅退出组件",null,delegate{if(!transition) Quit();});
        actions.Opening+=delegate(object sender,System.ComponentModel.CancelEventArgs e){e.Cancel=transition;};
        actions.Opening+=delegate {info.Text=target==null?"等待桌宠出现":note;};
        actions.Opened+=delegate {HideForMenu();};
        // WinForms raises ItemClicked and Closing before the command's Click.
        bool refreshingMenu=false;
        accountMenu.ItemClicked+=delegate(object sender,ToolStripItemClickedEventArgs e){
            var command=e.ClickedItem as AccountCommand;
            refreshingMenu=command!=null && command.IsRefresh;
        };
        accountMenu.Closing+=delegate(object sender,ToolStripDropDownClosingEventArgs e){
            if(refreshingMenu && e.CloseReason==ToolStripDropDownCloseReason.ItemClicked) e.Cancel=true;
            refreshingMenu=false;
        };
        // Time details stay inside this menu, so no native tooltip covers other rows.
        accountMenu.ShowItemToolTips=false;
        accountMenu.Opened+=delegate {HideForMenu();menuLife.Start();LoadRows(false);};
        accountMenu.Closed+=delegate {menuLife.Stop();EndRows();};
        menuLife.Interval=50;
        menuLife.Tick+=delegate{
            if(!accountMenu.Visible) return;
            if(MouseButtons!=MouseButtons.None && !accountMenu.Bounds.Contains(Cursor.Position))
                accountMenu.Close();
            else
            {
                long ms=clock.ElapsedMilliseconds;
                if(ms>=nextMenuCheck) LoadRows(false);
                else if(ms>=nextResetCheck)
                {
                    nextResetCheck=ms+1000;
                    DateTime now=DateTime.Now;
                    foreach(ToolStripItem item in accountMenu.Items)
                    {
                        var row=item as BalanceRow;
                        if(row==null || row.Slot==null) continue;
                        row.RefreshSoon(now);
                        if(row.ResetDue(now)) LoadRow(row,target==null?null:target.AppPath,false,menuSession.Token);
                    }
                    resets.UpdateTimes(now);
                }
            }
        };
        tray.Icon=icon;
        tray.ContextMenuStrip=actions;
        tray.Text=App.Name+" · 等待桌宠";
        tray.DoubleClick+=delegate {Reveal();};
        tray.Visible=true;
        MouseDown+=Down;
        MouseUp+=Up;
        MouseDoubleClick+=delegate(object s,MouseEventArgs e){if(e.Button==MouseButtons.Left && !onHeader) RefreshNow();};
        tick.Tick+=delegate {Step();};
        tick.Interval=50;
        tick.Start();
    }
    internal ContextMenuStrip PrepareAccounts()
    {
        EndRows();
        while(accountMenu.Items.Count>0)
        {
            var old=accountMenu.Items[0];
            accountMenu.Items.RemoveAt(0);
            old.Dispose();
        }
        accountMenu.ShowImageMargin=false;accountMenu.ShowCheckMargin=false;
        accountMenu.BackColor=Color.White;
        float scale=target!=null?target.Scale:Math.Max(1,DeviceDpi/96f);
        var header=new BalanceRow(null,scale,false);
        accountMenu.MinimumSize=new Size(header.Width+3,0);
        accountMenu.Items.Add(header);
        resets=new ResetPanel(scale,header.Width);
        var slots=book.Read();
        foreach(var slot in slots)
        {
            var pick=slot;
            var item=new BalanceRow(pick,scale,confirmed && pick.Home==selected.Home);
            if(logins!=null) item.LoginHint=logins.Hint(pick);
            item.MouseEnter+=delegate{resets.Preview(item);};
            item.MouseLeave+=delegate{resets.LeaveRow(item);};
            item.Click+=delegate{SelectAccount(pick);};
            accountMenu.Items.Add(item);
        }
        accountMenu.Items.Add(resets);
        accountMenu.Items.Add(new ToolStripSeparator());
        accountMenu.Items.Add(new AccountCommand(AccountCommand.Kind.Refresh,scale,header.Width,delegate{LoadRows(true);}));
        foreach(var operation in new[]{AccountCommand.Kind.Add,AccountCommand.Kind.Rename,AccountCommand.Kind.Remove})
        {
            var kind=operation;
            var command=new AccountCommand(kind,scale,header.Width,delegate{BeginInvoke((Action)(()=>EditAccount(kind)));});
            command.Enabled=kind!=AccountCommand.Kind.Remove || slots.Count>1;
            accountMenu.Items.Add(command);
        }
        return accountMenu;
    }
    void EndRows()
    {
        if(menuSession==null) return;
        menuSession.Cancel();
        menuSession.Dispose();
        menuSession=null;
    }
    void LoadRows(bool force)
    {
        EndRows();
        nextMenuCheck=clock.ElapsedMilliseconds+60000;
        nextResetCheck=clock.ElapsedMilliseconds+1000;
        menuSession=new CancellationTokenSource();
        var token=menuSession.Token;
        string exe=target==null ? null : target.AppPath;
        foreach(ToolStripItem item in accountMenu.Items)
        {
            var row=item as BalanceRow;
            if(row!=null && row.Slot!=null) LoadRow(row,exe,force,token);
        }
    }
    async void LoadRow(BalanceRow row,string exe,bool force,CancellationToken token)
    {
        row.Set(null,false);
        resets.UpdateTimes(DateTime.Now);
        try
        {
            await menuWorkers.WaitAsync(token);
            try
            {
                if(token.IsCancellationRequested) return;
                // A forced refresh of the checked row also refreshes the floating
                // meter. Both consumers await the same in-flight profile query.
                if(force && !busy && target!=null && selected.Home==row.Slot.Home) Fetch(target);
                var snapshot=await quotas.Read(exe,row.Slot.Home,force);
                if(!token.IsCancellationRequested && !quitting && !row.IsDisposed)
                {
                    if(logins!=null) row.LoginHint=logins.Hint(row.Slot);
                    row.Set(snapshot,false);
                    resets.UpdateTimes(DateTime.Now);
                }
            }
            finally {menuWorkers.Release();}
        }
        catch(OperationCanceledException) {if(!token.IsCancellationRequested) throw;}
        catch(InvalidOperationException)
        {
            if(!token.IsCancellationRequested && !quitting && !row.IsDisposed)
            {
                if(logins!=null) row.LoginHint=logins.Hint(row.Slot);
                row.Set(null,true);
                resets.UpdateTimes(DateTime.Now);
            }
        }
    }
    // The card and the menus are separate topmost windows. Keep the pet and
    // quota attached, but let only the menu draw until it has been dismissed.
    void HideForMenu()
    {
        if(dragging) EndDrag();
        expanded=false;
        hoverStart=0;
        dirty=true;
        Hide();
    }
    void ShowAccounts()
    {
        if(quitting || choosing || transition || accountMenu.Visible) return;
        try {PrepareAccounts().Show(Cursor.Position);}
        catch(IOException){AccountError("无法读取本地账号列表，请检查账号目录。");}
        catch(UnauthorizedAccessException){AccountError("无法访问本地账号目录。");}
    }
    void AccountError(string message)
    {
        MessageBox.Show(message,App.Name,MessageBoxButtons.OK,MessageBoxIcon.Warning);
    }
    void EditAccount(AccountCommand.Kind kind)
    {
        if(quitting || choosing || transition) return;
        choosing=true;
        HideForMenu();
        try
        {
            using(var form=new AccountDialog(book,kind==AccountCommand.Kind.Add?null:selected,kind==AccountCommand.Kind.Remove,logins!=null,logins==null?null:new Func<AccountSlot,string>(logins.Hint)))
            {
                if(form.ShowDialog()!=DialogResult.OK) return;
                if(kind==AccountCommand.Kind.Add) {SelectAccount(form.SavedSlot);return;}
                if(kind==AccountCommand.Kind.Remove)
                {
                    quotas.Forget(form.SavedSlot.Home);
                    if(form.SavedSlot.Home==selected.Home) ShowBalanceFor(form.PrimaryAfterRemoval);
                    return;
                }
                if(form.SavedSlot.Home!=selected.Home) return;
                selected=form.SavedSlot;
                dirty=true;
                UpdateTray();
            }
        }
        catch(IOException){AccountError("无法读取本地账号列表，请检查账号目录。");}
        catch(UnauthorizedAccessException){AccountError("无法访问本地账号目录。");}
        finally {choosing=false;}
    }
    void UpdateTray()
    {
        string summary=data==null || stale ? note : "5 小时 "+Format(data.Five)+"   7 天 "+Format(data.Week);
        tray.Text=App.Name+" · "+DisplayName+" · "+summary;
    }
    internal void SelectAccount(AccountSlot slot)
    {
        if(quitting || transition) return;
        if(logins!=null){SwitchAccount(slot);return;}
        if(openWindow==null || slot.Id==selected.Id) return;
        try {openWindow(slot);}
        catch(InvalidOperationException e){AccountError(e.Message);return;}
        catch(IOException){AccountError("独立窗口的目录不可用，已保留原账号。");return;}
        catch(UnauthorizedAccessException){AccountError("当前用户无法访问此账号目录。");return;}
        ShowBalanceFor(slot);
    }
    void ShowBalanceFor(AccountSlot slot)
    {
        selectionVersion++;
        busy=false;
        selected=slot;
        data=null;
        updated=DateTime.MinValue;
        stale=false; dirty=true;
        note=confirmed?"正在读取额度":"请在官方窗口登录";
        UpdateTray();
        nextFetch=clock.ElapsedMilliseconds+(logins!=null || slot.Home==null?0:1500);
    }
    internal string SelectedName {get{return selected.Name;}}
    internal QuotaSnapshot ShownQuota {get{return data;}}
    void AddSizes(string label,int[] values,bool zoom)
    {
        var item=new ToolStripMenuItem(label);
        foreach(int option in values)
        {
            int choice=option;
            var child=new ToolStripMenuItem(choice+"%");
            child.Checked=(zoom?prefs.Zoom:prefs.Alpha)==choice;
            child.Click+=delegate {
                if(zoom) prefs.Zoom=choice;
                else prefs.Alpha=choice;
                foreach(ToolStripMenuItem entry in item.DropDownItems) entry.Checked=entry==child;
                Persist();
            };
            item.DropDownItems.Add(child);
        }
        actions.Items.Add(item);
    }
    void Persist()
    {
        dirty=true;
        if(!prefs.Save()) tray.ShowBalloonTip(3000,App.Name,"没有保存外观设置，本次更改仍然有效。",ToolTipIcon.Warning);
    }
    void Reveal()
    {
        if(target==null)
            tray.ShowBalloonTip(3500,App.Name,"等待桌宠出现。在 Codex 输入 /pet 即可显示桌宠。",ToolTipIcon.Info);
        else
        {
            RefreshNow();
            MoveTo(lastPos);
            tray.ShowBalloonTip(2500,App.Name,"额度条已跟随桌宠。右键可调节大小和位置。",ToolTipIcon.Info);
        }
    }
    void Quit()
    {
        quitting=true;
        tick.Stop();
        Hide();
        tray.Visible=false;
        Application.ExitThread();
    }
    protected override void Dispose(bool disposing)
    {
        if(disposing)
        {
            quitting=true;
            tick.Dispose();
            tray.Visible=false;
            tray.Dispose();
            icon.Dispose();
            actions.Dispose();
            menuLife.Dispose();
            EndRows();
            accountMenu.Dispose();
        }
        base.Dispose(disposing);
    }
    void Down(object sender,MouseEventArgs e)
    {
        if(e.Button!=MouseButtons.Left || target==null) return;
        startMouse=Cursor.Position;
        onHeader=startMouse.Y>=card.Top && startMouse.Y<card.Top+35*lastScale;
        startPos=card.Location;
        dragging=true; moved=false;
        Capture=true;
    }
    void Up(object sender,MouseEventArgs e)
    {
        if(e.Button==MouseButtons.Right) {actions.Show(Cursor.Position); return;}
        if(!dragging || e.Button!=MouseButtons.Left) return;
        EndDrag();
        if(onHeader && !moved && card.Contains(Cursor.Position)) ShowAccounts();
    }
    void EndDrag()
    {
        Capture=false;
        dragging=false;
        if(moved && target!=null)
        {
            var basis=PetDock.Locate(target.Anchor(image),work,card.Size,target.Scale,Point.Empty);
            prefs.Offset=new Point((int)Math.Round((card.X-basis.X)/target.Scale),(int)Math.Round((card.Y-basis.Y)/target.Scale));
            Persist();
        }
        hoverStart=0;
    }

    void Drop()
    {
        Hide();
        if (dragging) {dragging=false; Capture=false;}
        target=null;
        image=null;
        data=null;
        updated=DateTime.MinValue;
        stale=expanded=false;
        note="等待桌宠出现";
        hoverStart=0;
        lastHost=Rectangle.Empty;
        nextImage=nextFetch=0;
        dirty=true;
        tray.Text=App.Name+" · 等待桌宠";
        App.Status("等待桌宠，额度查询暂停");
    }
    async Task InspectDesktop()
    {
        try
        {
            bool soon=await Task.Run(()=>single.Observe(clock.ElapsedMilliseconds,()=>transition || quitting));
            nextInventory=clock.ElapsedMilliseconds+(soon?900:15000);
        }
        catch(Exception e)
        {
            if(!Expected(e)) throw;
            nextInventory=clock.ElapsedMilliseconds+5000;
            if(!quitting && !transition) App.Status("暂缓清理重复窗口 "+e.GetType().Name);
        }
    }
    async Task CheckPendingStartup()
    {
        try
        {
            bool alive=await Task.Run(desktopActions.Running);
            if(!quitting && !transition && protectStartup && !alive && !isDesktopRunning()) Quit();
        }
        catch(Exception e)
        {
            if(!Expected(e)) throw;
            App.Status("等待核实启动状态 "+e.GetType().Name);
        }
    }
    void Step()
    {
        if(quitting || transition) return;
        long now=clock.ElapsedMilliseconds;
        // The pet and tray helpers can outlive the last application window.
        if(now>=nextDesktopCheck)
        {
            nextDesktopCheck=now+900;
            bool multiple=false;
            bool running=single==null?isDesktopRunning():PetWindow.DesktopRunning(out multiple);
            if(lifetime.ShouldStop(running,now))
            {
                if(protectStartup)
                {
                    // The old lifetime must not retire a slow new client, even
                    // if it has already displayed the pet but not its main UI.
                    if(now>=nextInventory && (checkingDesktop==null || checkingDesktop.IsCompleted))
                    {
                        nextInventory=now+5000;
                        checkingDesktop=CheckPendingStartup();
                    }
                }
                else if(logins==null || (!lifetime.Seen && target==null)) Quit();
                else CloseDesktop(false);
                return;
            }
            if(running)
            {
                protectStartup=false;
                exitWarning=false;
                // Cheap window observation runs with the existing timer. Full
                // process inventory runs off the UI thread only when needed.
                if(single!=null && !choosing && (multiple || now>=nextInventory) &&
                    (checkingDesktop==null || checkingDesktop.IsCompleted))
                    checkingDesktop=InspectDesktop();
                if(logins!=null && !choosing) WatchLogin(now);
            }
        }
        if(showSignal.WaitOne(0)) Reveal();
        if(target!=null && !updatePet(target)) Drop();
        if(target==null)
        {
            target=findPet();
            if(target==null)
            {
                if(tick.Interval!=950) {tick.Interval=950; Drop();}
                return;
            }
            dirty=true;
            note="正在读取额度";
            App.Status("检测到桌宠");
        }
        bool changed = target.Host!=lastHost || target.Scale!=lastDpi;
        if(changed)
        {
            if (target.Host.Size!=lastHost.Size || target.Scale!=lastDpi)
            {
                image=null; nextImage=0; dirty=true;
            }
            lastHost=target.Host;
            lastDpi=target.Scale;
            lastMove=now;
        }
        var pointer=Cursor.Position;
        bool moving = dragging || now-lastMove<350 || (MouseButtons & MouseButtons.Left)!=0;
        int delay=moving?32:135;
        if(tick.Interval!=delay) tick.Interval=delay;
        if(!scanning && now>=nextImage && (!moving || image==null)) MeasurePet(target);
        if(confirmed && !busy && now>=nextFetch) Fetch(target);
        // Present() shows the card and raises it even when only data changed.
        // On dismissal the next tick recalculates the current anchor and DPI.
        if(accountMenu.Visible || actions.Visible || choosing) return;
        Rectangle anchor=target.Anchor(image);
        work=Screen.FromRectangle(anchor).WorkingArea;
        float scale=target.Scale*prefs.Zoom/100f;
        Size compact=MeterArt.Measure(scale,false);
        bool oldOpen=expanded;
        if(dragging && (MouseButtons & MouseButtons.Left)==0) EndDrag();
        if(dragging)
        {
            int dx=pointer.X-startMouse.X,dy=pointer.Y-startMouse.Y;
            if(Math.Abs(dx)+Math.Abs(dy)>4*target.Scale) moved=true;
            if(moved)
            {
                expanded=false;
                card=new Rectangle(PetDock.Fit(new Point(startPos.X+dx,startPos.Y+dy),compact,work),compact);
            }
        }
        else card=new Rectangle(PetDock.Locate(anchor,work,compact,target.Scale,prefs.Offset),compact);
        bool hit=Visible && (expanded ? new Rectangle(lastPos,MeterArt.Measure(lastScale,true)).Contains(pointer) : card.Contains(pointer));
        if(!dragging)
        {
            if(hit)
            {
                if(hoverStart==0) hoverStart=now;
                if(now-hoverStart>260) expanded=true;
            }
            else {hoverStart=0;expanded=false;}
        }
        Size total=MeterArt.Measure(scale,expanded);
        bool above=expanded && card.Top+total.Height>work.Bottom && card.Bottom-total.Height>=work.Top;
        var origin=PetDock.Fit(new Point(card.X,above?card.Bottom-total.Height:card.Y),total,work);
        if(oldOpen!=expanded || wasAbove!=above || lastScale!=scale || (expanded && now>=nextDraw)) dirty=true;
        if(dirty || !Visible)
        {
            using(var b=MeterArt.Draw(scale,expanded,above,data,DateTime.Now,note,stale,busy,DisplayName))
                Present(b,origin,prefs.Alpha);
            dirty=false;
            nextDraw=now+5000;
            wasAbove=above;
            lastScale=scale;
            Report();
        }
        else if(origin!=lastPos) MoveTo(origin);
        lastPos=origin;
    }
    void Report()
    {
        string state=stale?"额度读取失败 "+note:(data==null?"查询中":(data.Five.HasValue&&data.Week.HasValue?"两档额度已读取":"单档额度已读取"));
        App.Status("浮窗已显示 "+(image.HasValue?"图像定位":"窗口定位")+" "+state+" DPI="+(int)Math.Round(target.Scale*96)
            +(lifetime.Seen?" · 已检测到主窗口":" · 等待主窗口"));
    }

    async void MeasurePet(PetWindow pet)
    {
        scanning=true;
        Rectangle? value=null;
        var h=pet.Handle;
        var dpi=pet.Scale;
        var pid=pet.Pid;
        var size=pet.Host.Size;
        try
        {
            value=await Task.Run(delegate{ return PetWindow.ImageOffset(h,pid,dpi); });
        }
        catch (ElementNotAvailableException) { value=null; }
        catch (COMException) { value=null; }
        catch (InvalidOperationException) { value=null; }
        catch (ArgumentException) { value=null; }
        catch (UnauthorizedAccessException) { value=null; }
        catch (NotSupportedException) { value=null; }
        catch (TimeoutException) { value=null; }
        finally {scanning=false;}
        if(quitting || pet!=target || pet.Host.Size!=size) return;
        if(value.HasValue && image!=value) { image=value; dirty=true; }
        nextImage=clock.ElapsedMilliseconds+(image.HasValue ? 15000 : 3500);
    }

    void RefreshNow()
    {
        if (target!=null && !busy) {nextFetch=0; nextImage=0;}
    }
    async void Fetch(PetWindow pet)
    {
        if(!confirmed || transition) return;
        busy=true;
        if(data==null) dirty=true;
        var path=pet.AppPath;
        int version=selectionVersion;
        var home=selected.Home;
        try
        {
            var next=await quotas.Read(path,home,true);
            if(quitting || pet!=target || version!=selectionVersion) return;
            data=next;
            updated=DateTime.Now;
            stale=false;
            note=updated.ToString("HH:mm")+" 更新 · 双击刷新";
            UpdateTray();
            long wait=60000;
            foreach(var reset in new DateTime?[]{data.FiveReset,data.WeekReset})
                if(reset.HasValue && reset.Value>updated)
                    wait=Math.Min(wait,(long)(reset.Value-updated).TotalMilliseconds+2000);
            nextFetch=clock.ElapsedMilliseconds+wait;
        }
        catch(InvalidOperationException e)
        {
            if(quitting || pet!=target || version!=selectionVersion) return;
            stale=true;
            note=data==null?(home==null?e.Message:"请检查登录或网络 · 双击重试"):updated.ToString("HH:mm")+" 的读数 · 双击重试";
            UpdateTray();
            nextFetch=clock.ElapsedMilliseconds+((home!=null && data==null)?20000:45000);
        }
        finally {if(version==selectionVersion){busy=false;dirty=true;}}
    }
    static string Format(int? number) {return number.HasValue?number.Value+"%":"—";}
}
