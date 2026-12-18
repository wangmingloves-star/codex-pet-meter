using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

internal sealed class DesktopActions
{
    internal Func<bool> Available=()=>File.Exists(AccountLauncher.Alias);
    internal Func<bool> Focus=DesktopLifecycle.FocusExisting;
    internal Func<bool> Running=DesktopLifecycle.Running;
    internal Func<bool> SharedWindow=DesktopLifecycle.CanReuseSharedWindow;
    internal Action Close=DesktopLifecycle.CloseForSwitch;
    internal Func<bool> Cleanup=DesktopLifecycle.CloseAfterLastWindow;
    internal Action<string> Launch=AccountLauncher.Open;
    internal Func<string,string> Route=ThreadRoute.Read;
    internal Action<int> Pause=Thread.Sleep;
}

// Runs on the switch worker. A launch request, a live process and a usable
// desktop are separate events. Never issue a second request over a live client.
internal sealed class DesktopLaunch
{
    readonly DesktopActions os;
    readonly Func<bool> main;
    readonly SharedLogins sessions;
    bool pending;
    string stages="";
    internal bool Closing {get;private set;}
    internal bool Recovered {get;private set;}

    internal DesktopLaunch(DesktopActions actions,Func<bool> visible,SharedLogins logins)
    {
        os=actions;main=visible;sessions=logins;
    }
    void Record(string stage)
    {
        // Only fixed stage names and local times, never arguments or exception text.
        stages+=DateTime.Now.ToString("HH:mm:ss")+" "+stage+Environment.NewLine;
        App.SwitchStatus(stages);
    }
    internal SharedLogins.Current Switch(string app,AccountSlot slot,bool protectStartup=false)
    {
        Record("核对登录");
        try
        {
            if(!os.Available())
                throw new InvalidOperationException("未找到桌面启动入口，请开启 chatgpt-desktop.exe 应用执行别名。");
            if(protectStartup && !main() && os.Running())
                throw new InvalidOperationException("上一次启动的后台仍在运行，已暂停切换。请先从官方托盘唤起 ChatGPT。");
            var result=sessions.Switch(app,slot,os.Focus,delegate{
                Closing=true;
                Record("等待原窗口和后台退出");
                os.Close();
                Record("原窗口和后台已退出");
            },()=>pending || os.Running(),Start,()=>os.Route(sessions.Home),Recover);
            Record(Closing?"主窗口已确认":"已唤起原窗口");
            return result;
        }
        catch(Exception e)
        {
            Record("切换中止 "+e.GetType().Name);
            throw;
        }
    }
    // Return false only after two empty inventories. If the app is slow,
    // continue watching it instead of falling through to launch or rollback.
    bool WaitForWindow(int grace)
    {
        var clock=Stopwatch.StartNew();
        int stable=0,unverified=0;
        long nextProbe=grace;
        bool empty=false;
        for(int waited=0;waited<=30000;waited+=200)
        {
            if(waited!=0) os.Pause(200);
            long elapsed=Math.Max(waited,clock.ElapsedMilliseconds);
            if(main())
            {
                if(++stable>=3)
                {
                    bool shared=os.SharedWindow();
                    if(main())
                    {
                        if(shared) return true;
                        if(++unverified>=3)
                        {
                            Record("无法确认共享主窗口");
                            throw new InvalidOperationException("检测到窗口，但暂时无法确认是共用的主窗口。已停止重复启动，请处理窗口提示并核对当前账号。");
                        }
                    }
                    stable=0;
                }
                empty=false;
            }
            else
            {
                stable=unverified=0;
                if(elapsed>=nextProbe)
                {
                    bool absent=!os.Running() && !main();
                    if(empty && absent) return false;
                    empty=absent;
                    nextProbe=Math.Max(waited,clock.ElapsedMilliseconds)+1000;
                }
            }
            if(clock.ElapsedMilliseconds>=30000) break;
        }
        Record("后台仍在或窗口未稳定");
        throw new InvalidOperationException("ChatGPT 已有后台，但主窗口迟迟未就绪。已保留当前登录并停止重复启动。请从官方托盘唤起窗口。");
    }
    bool Attempt(string thread,int grace)
    {
        pending=true;
        // A manual launch may have landed between the last snapshot and now.
        if(!os.Running() && !main())
        {
            try {os.Launch(thread);}
            catch(Exception e)
            {
                if(!PetMeter.Expected(e)) throw;
                Record("启动请求未完成 "+e.GetType().Name);
                grace=1000;
            }
        }
        else Record("检测到已有实例，等待窗口");
        if(WaitForWindow(grace)) return true;
        pending=false;
        Record("未发现窗口和后台");
        return false;
    }
    void Start(string thread)
    {
        Record("启动目标账号");
        if(Attempt(thread,5000)) return;
        if(sessions.Changed)
            throw new InvalidOperationException("启动期间登录有变化，已停止重试。");
        // Retry once without the deep link, like opening the app normally.
        Record("普通启动重试");
        if(!Attempt(null,7000))
            throw new InvalidOperationException("重试后仍未打开 ChatGPT 主窗口。");
    }
    void Recover(Exception failure)
    {
        if(!PetMeter.Expected(failure) || failure is DesktopLifecycle.ExitPending || main()) return;
        Record("核对恢复条件");
        // A failed close can race with the last helper exiting. Allow it to
        // leave on its own, never terminate or launch over a surviving process.
        for(int i=0;os.Running();i++)
        {
            if(i>=4 || main()) return;
            os.Pause(500);
        }
        os.Pause(400);
        if(main() || os.Running()) return;
        // Called only before any moves or after a complete rollback. Never
        // recurse into Switch or reload a route from the interrupted client.
        Record("重新打开原登录窗口");
        try
        {
            if(!Attempt(null,7000))
                throw new InvalidOperationException("恢复窗口时未检测到桌面应用。");
            Recovered=true;
            Record("恢复窗口已确认");
        }
        catch(Exception e)
        {
            if(!PetMeter.Expected(e)) throw;
            Record("恢复窗口未确认");
            throw new InvalidOperationException(PetMeter.Issue(failure)+"\n未能确认恢复窗口。"+PetMeter.Issue(e)+
                "\n请从任务栏或开始菜单打开 ChatGPT 核对账号。",e);
        }
    }
}

internal sealed partial class PetMeter
{
    readonly SharedLogins logins;
    readonly DesktopActions desktopActions;
    bool confirmed=true, matching, learned, exitWarning;
    volatile bool transition;
    long retryAt, checkLogin, learnAgain;
    bool protectStartup;
    string DisplayName {get{return confirmed?selected.Name:(matching?"核对登录":"未确认登录");}}

    void InvalidateLogin()
    {
        if(accountMenu.Visible) accountMenu.Close();
        EndRows();
        selectionVersion++;
        quotas.Clear();
        confirmed=busy=false;
        data=null;
        dirty=true;
        updated=DateTime.MinValue;
    }
    void AcceptLogin(SharedLogins.Current state)
    {
        confirmed=state.SignedIn;
        ShowBalanceFor(state.Slot);
        checkLogin=clock.ElapsedMilliseconds+120000;
        retryAt=0;
    }
    async void WatchLogin(long now)
    {
        if(matching || transition || now<retryAt) return;
        try
        {
            bool changed=logins.Changed;
            if(!changed && now<checkLogin && (learned || now<learnAgain)) return;
            matching=true;
            if(changed) InvalidateLogin();
            int version=selectionVersion;
            string app=target==null?null:target.AppPath;
            var state=await Task.Run(()=>logins.Refresh(app));
            if(quitting || transition || version!=selectionVersion) return;
            if(changed || state.Slot.Id!=selected.Id || state.SignedIn!=confirmed)
            {
                InvalidateLogin();
                AcceptLogin(state);
            }
            checkLogin=clock.ElapsedMilliseconds+120000;
            if(!learned)
            {
                bool complete=true;
                foreach(var slot in book.Read())
                {
                    if(transition || quitting || !isDesktopRunning()) return;
                    try {await Task.Run(()=>logins.Learn(app,slot));}
                    catch(InvalidOperationException){complete=false;}
                }
                learned=complete;
                if(!complete) learnAgain=clock.ElapsedMilliseconds+30000;
                if(!quitting && !transition && accountMenu.Visible) LoadRows(true);
            }
        }
        catch(Exception e)
        {
            if(!Expected(e)) throw;
            if(quitting || transition) return;
            retryAt=clock.ElapsedMilliseconds+5000;
            App.Status("暂时无法核对登录 "+e.GetType().Name);
        }
        finally
        {
            if(matching)
            {
                matching=false;
                if(!quitting && !transition) {dirty=true;UpdateTray();}
            }
        }
    }
    internal static bool Expected(Exception e)
    {
        return e is InvalidOperationException || e is IOException || e is UnauthorizedAccessException
            || e is System.ComponentModel.Win32Exception || e is System.Security.SecurityException;
    }
    internal static string Issue(Exception e)
    {
        if(e is InvalidOperationException) return e.Message;
        if(e is IOException || e is UnauthorizedAccessException) return "无法安全访问本机登录目录。请检查文件占用和权限。";
        return "Windows 未能完成操作，请重试。";
    }
    void PauseDesktop(string message)
    {
        transition=true;
        InvalidateLogin();
        actions.Close();
        Drop();
        tray.Text=App.Name+" · "+message;
        App.Status(message);
    }
    async void SwitchAccount(AccountSlot slot)
    {
        if(transition || quitting) return;
        var app=target==null?null:target.AppPath;
        PauseDesktop("正在切换账号");
        var launch=new DesktopLaunch(desktopActions,isDesktopRunning,logins);
        try
        {
            if(checkingDesktop!=null) await checkingDesktop;
            if(quitting) return;
            var next=await Task.Run(()=>launch.Switch(app,slot,protectStartup));
            if(quitting) return;
            AcceptLogin(next);
            protectStartup=false;
            if(launch.Closing) checkLogin=0;
        }
        catch(Exception e)
        {
            if(!Expected(e)) throw;
            if(quitting) return;
            retryAt=checkLogin=0;
            if(launch.Closing) protectStartup=true;
            AccountError(Issue(e)+(launch.Recovered?"\n已重新打开 ChatGPT，请核对账号后再试。":""));
        }
        finally
        {
            if(launch.Closing) lifetime=new DesktopLifetime();
            transition=false;nextDesktopCheck=nextInventory=0;
        }
    }
    async void CloseDesktop(bool requested)
    {
        if(transition || quitting) return;
        PauseDesktop("正在退出桌面应用");
        try
        {
            if(checkingDesktop!=null) await checkingDesktop;
            if(quitting) return;
            bool closed=await Task.Run(()=>logins.Finish(delegate{
                if(!requested) return desktopActions.Cleanup();
                desktopActions.Close();
                return true;
            }));
            if(closed){Quit();return;}
        }
        catch(Exception e)
        {
            if(!Expected(e)) throw;
            if(requested) AccountError(Issue(e));
            else if(!exitWarning){exitWarning=true;tray.ShowBalloonTip(4000,App.Name,Issue(e),ToolTipIcon.Warning);}
        }
        finally
        {
            transition=false;
            checkLogin=retryAt=0;
            nextDesktopCheck=clock.ElapsedMilliseconds+1800;
        }
    }
}
