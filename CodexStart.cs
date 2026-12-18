using System;
using System.ComponentModel;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Windows.Forms;
using System.Xml;

// Configure one per-user Task Scheduler event. No logon trigger, passwords,
// elevated privileges, periodic checks, or service outside the desktop app.
internal static class CodexStart
{
    internal const string Name = "CodexPetMeter-OnCodexStart";
    internal const string Arg = "--on-codex-start";
    internal const string Channel = "Microsoft-Windows-AppModel-Runtime/Admin";
    internal const string Filter = "*[System[EventID=201] and EventData[Data[@Name='ApplicationName']='OpenAI.Codex_2p2nqsd0c76g0!App' and Data[@Name='Message']='[LaunchProcess]']]";
    internal static readonly string Query = "<QueryList><Query Id=\"0\" Path=\""+Channel+"\"><Select Path=\""+Channel+"\">"+Filter+"</Select></Query></QueryList>";
    internal static bool Migrating { get {
        return File.Exists(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Startup),"CodexPetMeter.lnk"));
    } }
    static string UserSid { get { using (var user=WindowsIdentity.GetCurrent()) return user.User.Value; } }
    static dynamic Service()
    {
        dynamic service=Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service",true));
        service.Connect();
        return service;
    }
    static dynamic Existing(dynamic root)
    {
        try { return root.GetTask(Name); }
        catch (FileNotFoundException) {return null;}
        catch (COMException e) {if (e.ErrorCode==unchecked((int)0x80070002)) return null; throw;}
    }
    internal static bool SameSubscription(string query)
    {
        var xml=new XmlDocument { XmlResolver=null };
        xml.LoadXml(query);
        XmlNodeList nodes=xml.SelectNodes("/QueryList/Query/Select");
        return nodes.Count==1 && nodes[0].Attributes["Path"]!=null &&
               nodes[0].Attributes["Path"].Value==Channel && nodes[0].InnerText==Filter;
    }
    static void Verify(dynamic task)
    {
        dynamic def=task.Definition;
        string principal=(string)def.Principal.UserId;
        bool sameUser=String.Equals(principal,UserSid,StringComparison.OrdinalIgnoreCase);
        if(!sameUser && !String.IsNullOrWhiteSpace(principal))
        {
            try { sameUser=new NTAccount(principal).Translate(typeof(SecurityIdentifier)).Value==UserSid; }
            catch(IdentityNotMappedException) {sameUser=false;}
        }
        if(!sameUser || (int)def.Principal.LogonType!=3 || (int)def.Principal.RunLevel!=0 ||
           (int)def.Actions.Count!=1 || (int)def.Actions[1].Type!=0 ||
           !String.Equals((string)def.Actions[1].Path,Application.ExecutablePath,StringComparison.OrdinalIgnoreCase) ||
           (string)def.Actions[1].Arguments!=Arg || (int)def.Triggers.Count!=1 ||
           (int)def.Triggers[1].Type!=0 || !(bool)def.Triggers[1].Enabled ||
           !SameSubscription((string)def.Triggers[1].Subscription))
           throw new InvalidOperationException("存在同名但设置不同的任务，已保留原任务。");
    }
    public static bool Enabled()
    {
        dynamic service=Service();
        dynamic task=Existing(service.GetFolder(@"\"));
        if(task==null) return false;
        Verify(task);
        return (bool)task.Enabled;
    }
    public static void Configure(bool enabled,bool start)
    {
        dynamic service=Service();
        dynamic root=service.GetFolder(@"\");
        dynamic task=Existing(root);
        if(task!=null)
        {
            Verify(task);
            if((bool)task.Enabled!=enabled) task.Enabled=enabled;
        }
        else if(enabled)
        {
            dynamic def=service.NewTask(0);
            string sid=UserSid;
            def.RegistrationInfo.Description="桌面版 Codex 启动时为当前用户显示桌宠额度。";
            def.Principal.UserId=sid;
            def.Principal.LogonType=3; // interactive user only
            def.Principal.RunLevel=0;
            def.Settings.Enabled=true;
            def.Settings.Hidden=false;
            def.Settings.AllowDemandStart=true;
            def.Settings.DisallowStartIfOnBatteries=false;
            def.Settings.StopIfGoingOnBatteries=false;
            def.Settings.StartWhenAvailable=false;
            def.Settings.MultipleInstances=2;
            def.Settings.ExecutionTimeLimit="PT0S";
            dynamic trigger=def.Triggers.Create(0);
            trigger.Subscription=Query;
            trigger.Enabled=true;
            dynamic action=def.Actions.Create(0);
            action.Path=Application.ExecutablePath;
            action.Arguments=Arg;
            action.WorkingDirectory=Application.StartupPath;
            // TASK_CREATE: never replace a task that appeared concurrently.
            root.RegisterTaskDefinition(Name,def,2,sid,null,3,null);
        }
        else return;
        task=root.GetTask(Name);
        Verify(task);
        if((bool)task.Enabled!=enabled) throw new InvalidOperationException("Windows 未保存启动设置。");
        if(enabled && start) task.Run(null);
    }
}

// The old login shortcut can be retired once the trigger has been tested.
internal sealed class StartSettings : Form
{
    readonly bool first;
    readonly Label status=new Label();
    readonly Button toggle=new Button();
    readonly Button done=new Button();
    bool enabled;
    readonly float factor;
    int Px(int n){return (int)Math.Round(n*factor);}
    void Position(Control c, int x, int y, int w, int h)
    {
        c.Bounds=new Rectangle(Px(x),Px(y),Px(w),Px(h));Controls.Add(c);
    }
    public StartSettings(bool migration)
    {
        first=migration;
        Text="Codex 桌宠额度 · 启动设置";
        StartPosition=FormStartPosition.CenterScreen;
        FormBorderStyle=FormBorderStyle.FixedDialog;
        MaximizeBox=false;
        MinimizeBox=false;
        AutoScaleMode=AutoScaleMode.None;
        Icon=MeterArt.TrayIcon();
        using(var dc=CreateGraphics())factor=dc.DpiX/96f;
        Font=new Font("Microsoft YaHei UI",10f);
        ForeColor=Color.FromArgb(32,44,63);
        BackColor=Color.FromArgb(248,250,253);
        ClientSize=new Size(Px(440),Px(258));
        var title=new Label{Text="随 Codex 启动",Font=new Font("Microsoft YaHei UI",15f,FontStyle.Bold)};
        Position(title,24,20,394,36);
        var explanation=new Label{Text="在 Windows 任务计划程序中添加一条当前用户的启动任务。手动退出后，下次启动 Codex 时再显示额度。Codex 完全退出后，组件也会退出。"};
        Position(explanation,25,65,389,75);
        status.Text="正在检查设置…";
        Position(status,25,145,389,54);
        done.Text=first?"仅本次运行":"关闭";
        done.Click+=delegate{DialogResult=first&&!enabled ? DialogResult.Ignore:DialogResult.Cancel;Close();};
        Position(done,166,201,110,36);
        toggle.FlatStyle=FlatStyle.Flat;
        toggle.FlatAppearance.BorderSize=0;
        toggle.BackColor=Color.FromArgb(19,101,94);
        toggle.ForeColor=Color.White;
        toggle.Click+=delegate{Change();};
        Position(toggle,286,201,130,36);
        Shown+=delegate{
            try{enabled=CodexStart.Enabled(); State(enabled?"已启用，Windows 会在 Codex 启动时运行组件。":"当前未启用。");}
            catch(Exception e) {Failure(e);}
        };
    }
    void State(string line)
    {
        status.Text=line;
        status.ForeColor=Color.FromArgb(20,103,94);
        toggle.Text=enabled?"停用联动":(first?"启用并运行":"启用联动");
        toggle.Enabled=true;
        if(first) done.Text=enabled?"完成":"仅本次运行";
    }
    void Change()
    {
        toggle.Enabled=false;
        try
        {
            bool next=!enabled;
            CodexStart.Configure(next,first && next);
            enabled=next;
            State(enabled ? (first?"已核对启动任务，已请求 Windows 运行组件。":"已启用，下次启动 Codex 时自动运行。"):"已停用随 Codex 启动。");
        }
        catch(Exception e){Failure(e);}
    }
    void Failure(Exception e)
    {
        status.ForeColor=Color.FromArgb(154,55,42);
        status.Text=e is InvalidOperationException ? e.Message :
            "无法配置启动任务。"+e.GetType().Name+" (0x"+e.HResult.ToString("X8")+")";
        toggle.Text="重试";
        toggle.Enabled=true;
    }
}

internal sealed class DesktopLifetime
{
    long missingSince=-1;
    internal bool Seen {get;private set;}
    public bool ShouldStop(bool running,long now)
    {
        if(running){Seen=true;missingSince=-1;return false;}
        if(missingSince<0) missingSince=now;
        // The launch task may run before the desktop creates its first window.
        return now-missingSince>=(Seen?5000:25000);
    }
}
