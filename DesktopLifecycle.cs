using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Management;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Threading;

// Only the signed-in user's Store desktop in this Windows session. Never kill
// by image name or recursively follow arbitrary user programs spawned by Codex.
internal static class DesktopLifecycle
{
    internal const string Family="OpenAI.Codex_2p2nqsd0c76g0";
    const string Unverified="无法核实 ChatGPT 桌面进程。请从官方托盘退出后再试。";
    const string Busy="原窗口仍在使用、等待确认或已重新打开。请处理窗口提示后重试。";
    const string Pending="ChatGPT 后台尚未完全退出。请从官方托盘退出后再试。";
    const uint Query=0x1000, Synchronize=0x100000, Terminate=1;
    [DllImport("kernel32.dll",SetLastError=true)] static extern IntPtr OpenProcess(uint rights,bool inherit,uint pid);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr process);
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode)] static extern bool QueryFullProcessImageName(IntPtr process,int flags,StringBuilder path,ref int size);
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)] static extern int GetPackageFamilyName(IntPtr process,ref int size,StringBuilder name);
    [DllImport("kernel32.dll")] static extern bool GetProcessTimes(IntPtr process,out long start,out long end,out long kernel,out long user);
    [DllImport("kernel32.dll")] static extern bool TerminateProcess(IntPtr process,uint code);
    [DllImport("kernel32.dll")] static extern uint WaitForSingleObject(IntPtr process,uint milliseconds);
    [DllImport("advapi32.dll")] static extern bool OpenProcessToken(IntPtr process,uint rights,out IntPtr token);
    delegate bool EnumProc(IntPtr h,IntPtr arg);
    [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc callback,IntPtr arg);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h,out uint pid);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern int GetClassName(IntPtr h,StringBuilder name,int n);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] static extern bool IsWindowEnabled(IntPtr h);
    [DllImport("user32.dll")] static extern IntPtr GetWindow(IntPtr h,uint command);
    [DllImport("user32.dll")] static extern int GetWindowLongW(IntPtr h,int key);
    [DllImport("user32.dll")] static extern bool IsIconic(IntPtr h);
    [DllImport("user32.dll")] static extern bool ShowWindowAsync(IntPtr h,int command);
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("user32.dll")] static extern bool PostMessageW(IntPtr h,uint message,IntPtr w,IntPtr l);

    internal sealed class Client
    {
        internal uint Pid,Parent;
        internal long Start;
        internal string Image;
        internal bool Root,Server;
        internal bool Same(Client other) {return Pid==other.Pid && Start==other.Start && Equal(Image,other.Image);}
    }
    internal sealed class Windows
    {
        internal readonly Dictionary<IntPtr,Client> Main=new Dictionary<IntPtr,Client>();
        internal readonly Dictionary<IntPtr,Client> Pets=new Dictionary<IntPtr,Client>();
        internal bool Prompt;
        internal bool Empty {get{return !Prompt && Main.Count==0;}}
    }
    static bool Equal(string a,string b) {return String.Equals(a,b,StringComparison.OrdinalIgnoreCase);}
    internal static bool DesktopImage(string path)
    {
        if(!PetWindow.IsApp(path)) return false;
        string package=Path.GetDirectoryName(Path.GetDirectoryName(path));
        return Equal(Path.GetDirectoryName(package),Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),"WindowsApps"));
    }
    internal static List<Client> SelectClients(List<Client> candidates)
    {
        var desktop=candidates.Where(p=>DesktopImage(p.Image)).ToList();
        var result=new List<Client>(desktop);
        foreach(var p in candidates)
        {
            var parent=desktop.Find(d=>d.Pid==p.Parent && d.Start<=p.Start);
            if(DesktopImage(p.Image))
                p.Root=parent==null || !Equal(parent.Image,p.Image);
            else if(parent!=null && Equal(p.Image,Path.Combine(Path.GetDirectoryName(parent.Image),"resources","codex.exe")))
            {
                // Only a direct child of this packaged Electron client.
                p.Server=true;
                result.Add(p);
            }
        }
        return result.OrderBy(p=>p.Root ? 0 : p.Server ? 2 : 1).ToList();
    }
    static long Creation(IntPtr process)
    {
        long start,end,kernel,user;
        if(!GetProcessTimes(process,out start,out end,out kernel,out user)) throw new InvalidOperationException(Unverified);
        return start;
    }
    static bool SameUser(IntPtr process,SecurityIdentifier sid)
    {
        IntPtr token;
        if(!OpenProcessToken(process,8,out token)) return false; // TOKEN_QUERY for Windows SID only
        try {using(var owner=new WindowsIdentity(token)) return sid.Equals(owner.User);}
        finally {CloseHandle(token);}
    }
    static Client ReadClient(uint pid,uint parent,SecurityIdentifier sid)
    {
        var handle=OpenProcess(Query,false,pid);
        if(handle==IntPtr.Zero) return null;
        try
        {
            var name=new StringBuilder(2048);
            int size=name.Capacity;
            if(!QueryFullProcessImageName(handle,0,name,ref size)) return null;
            string image=name.ToString();
            bool desktop=DesktopImage(image);
            if(!desktop && !image.EndsWith(@"\app\resources\codex.exe",StringComparison.OrdinalIgnoreCase)) return null;
            size=name.Capacity;
            if(desktop && (GetPackageFamilyName(handle,ref size,name)!=0 || !Equal(name.ToString(),Family))) return null;
            if(!SameUser(handle,sid)) return null;
            return new Client{Pid=pid,Parent=parent,Image=image,Start=Creation(handle)};
        }
        finally {CloseHandle(handle);}
    }
    // WMI returns numbers only, never command lines, window text or account data.
    static void QueryRows(string filter,Action<ManagementObject> read)
    {
        try
        {
            using(var search=new ManagementObjectSearcher("SELECT ProcessId,ParentProcessId FROM Win32_Process WHERE "+filter))
            {
                search.Options.Timeout=TimeSpan.FromSeconds(3);
                using(var rows=search.Get())
                    foreach(ManagementObject row in rows) using(row) read(row);
            }
        }
        catch(ManagementException e){throw new InvalidOperationException(Unverified,e);}
        catch(UnauthorizedAccessException e){throw new InvalidOperationException(Unverified,e);}
        catch(COMException e){throw new InvalidOperationException(Unverified,e);}
    }
    internal static List<Client> Snapshot()
    {
        var candidates=new List<Client>();
        using(var self=Process.GetCurrentProcess())
        using(var user=WindowsIdentity.GetCurrent())
        {
            QueryRows("SessionId="+self.SessionId+" AND (Name='ChatGPT.exe' OR Name='Codex.exe')",delegate(ManagementObject row){
                var p=ReadClient((uint)row["ProcessId"],(uint)row["ParentProcessId"],user.User);
                if(p!=null) candidates.Add(p);
            });
        }
        return SelectClients(candidates);
    }
    internal static Windows Inspect(List<Client> clients)
    {
        var result=new Windows();
        if(!EnumWindows(delegate(IntPtr h,IntPtr unused){
            uint pid;
            if(!IsWindowVisible(h) || GetWindowThreadProcessId(h,out pid)==0) return true;
            var owner=clients.Find(p=>p.Pid==pid && !p.Server);
            if(owner==null) return true;
            var cls=new StringBuilder(96);
            GetClassName(h,cls,cls.Capacity);
            if(cls.ToString()=="#32770") result.Prompt=true;
            if(cls.ToString()!="Chrome_WidgetWin_1") return true;
            int ex=GetWindowLongW(h,-20),style=GetWindowLongW(h,-16);
            if(PetWindow.MainStyle(ex,style))
            {
                result.Main.Add(h,owner);
                if(!IsWindowEnabled(h) || GetWindow(h,4)!=IntPtr.Zero) result.Prompt=true; // GW_OWNER
            }
            else if(PetWindow.OverlayStyle(ex,style))
            {
                if(owner.Root && new PetWindow{Handle=h,Pid=pid}.Update()) result.Pets.Add(h,owner);
            }
            else if((style&0x00C00000)!=0 && (ex&0x08000080)==0) result.Prompt=true;
            return true;
        },IntPtr.Zero)) throw new InvalidOperationException(Unverified);
        return result;
    }
    static bool StillMain(IntPtr h,Client owner)
    {
        uint pid;
        return GetWindowThreadProcessId(h,out pid)!=0 && pid==owner.Pid && PetWindow.MainCandidate(h)
            && IsWindowEnabled(h) && Alive(owner);
    }
    static bool Alive(Client client)
    {
        var process=OpenProcess(Query|Synchronize,false,client.Pid);
        if(process==IntPtr.Zero)
        {
            if(Marshal.GetLastWin32Error()==87) return false; // PID no longer exists
            throw new InvalidOperationException(Unverified);
        }
        try {return Creation(process)==client.Start && WaitForSingleObject(process,0)!=0;}
        finally {CloseHandle(process);}
    }
    internal static void RequestClose(IntPtr window,Client client)
    {
        if(!StillMain(window,client)) return;
        if(!PostMessageW(window,0x10,IntPtr.Zero,IntPtr.Zero)) throw new InvalidOperationException(Busy); // WM_CLOSE
    }
    internal static void RequestPetClose(IntPtr window,Client client)
    {
        if(!Alive(client) || !new PetWindow{Handle=window,Pid=client.Pid}.Update()) return;
        if(!PostMessageW(window,0x10,IntPtr.Zero,IntPtr.Zero)) throw new InvalidOperationException(Busy);
    }
    // A detached service can disappear from a fresh Snapshot before it exits.
    // Do not allow a second launcher to override this stronger evidence.
    internal sealed class ExitPending : InvalidOperationException
    {
        internal readonly bool Accepted;
        internal ExitPending(bool accepted=false) : base(Pending) {Accepted=accepted;}
    }
    static void Finish(Client client)
    {
        // Revalidate the creation time on the very handle used for termination,
        // so a recycled PID can never target the replacement process.
        var process=OpenProcess(Query|Synchronize|Terminate,false,client.Pid);
        if(process==IntPtr.Zero)
        {
            if(Alive(client)) throw new ExitPending();
            return;
        }
        try
        {
            if(Creation(process)!=client.Start || WaitForSingleObject(process,0)==0) return;
            if(!TerminateProcess(process,0) && WaitForSingleObject(process,0)!=0)
                throw new ExitPending();
            uint wait=WaitForSingleObject(process,1500);
            if(wait!=0) throw new ExitPending(wait==258); // WAIT_TIMEOUT
        }
        finally {CloseHandle(process);}
    }
    static bool DefaultProfile(Client client)
    {
        bool found=false;
        QueryRows("ProcessId="+client.Pid+" AND CommandLine IS NOT NULL AND NOT CommandLine LIKE '%--user-data-dir%'",row=>found=true);
        return found && Alive(client);
    }
    internal static bool CanReuseSharedWindow()
    {
        var clients=Snapshot();
        var windows=Inspect(clients);
        if(!Reusable(clients,windows)) return false;
        return DefaultProfile(windows.Main.Values.First());
    }
    internal static bool Running() {return PetWindow.DesktopRunning() || Snapshot().Count!=0;}
    internal static bool Reusable(List<Client> clients,Windows windows)
    {
        return !windows.Prompt && windows.Main.Count==1 && windows.Main.Values.First().Root && clients.Count(p=>p.Root)==1;
    }
    internal static bool FocusExisting()
    {
        return FocusExisting(IntPtr.Zero,null);
    }
    internal static bool FocusExisting(IntPtr preferred,Client expected)
    {
        var clients=Snapshot();
        var windows=Inspect(clients);
        if(clients.Count==0) return false;
        if(windows.Prompt || windows.Main.Count==0) throw new InvalidOperationException(Busy);
        // A second desktop launched externally must never turn a click on the
        // current account into "close all". Prefer the pinned, verified owner.
        var first=windows.Main.OrderByDescending(pair=>pair.Key==preferred && expected!=null && expected.Same(pair.Value))
            .ThenBy(pair=>pair.Value.Start).First();
        if(!first.Value.Root || !StillMain(first.Key,first.Value)) throw new InvalidOperationException(Busy);
        if(!DefaultProfile(first.Value))
        {
            if(!Reusable(clients,windows)) throw new InvalidOperationException(Busy);
            return false;
        }
        if(IsIconic(first.Key)) ShowWindowAsync(first.Key,9); // SW_RESTORE
        SetForegroundWindow(first.Key);
        // Windows may just flash the taskbar. Never launch a duplicate in response.
        return true;
    }

    internal static void CloseForSwitch()
    {
        if(!Close(true,new Desktop())) throw new InvalidOperationException(Busy);
    }
    internal static bool CloseAfterLastWindow() {return Close(false,new Desktop());}
    internal sealed class Desktop
    {
        internal Func<List<Client>> Capture=Snapshot;
        internal Func<List<Client>,Windows> Check=Inspect;
        internal Func<bool> AnyMain=PetWindow.DesktopRunning;
        internal Action<IntPtr,Client> Request=RequestClose;
        internal Func<Client,bool> Running=Alive;
        internal Action<Client> Stop=Finish;
        internal Action<int> Pause=Thread.Sleep;
    }
    // Process enumeration can briefly report a departed renderer. Require
    // two consecutive clear checks, and keep checking the original handles'
    // identities too: the server may no longer be listed after its parent exits.
    static bool ConfirmExit(List<Client> clients,Desktop os)
    {
        bool clear=false;
        for(int i=0;i<=8;i++)
        {
            if(i!=0) os.Pause(250);
            var snapshot=os.Capture();
            if(snapshot.Any(now=>!clients.Exists(old=>old.Same(now))) ||
                os.AnyMain() || !os.Check(clients).Empty) return false;
            bool empty=snapshot.Count==0 && !clients.Any(os.Running);
            if(clear && empty) return true;
            clear=empty;
        }
        throw new ExitPending();
    }
    internal static bool Close(bool switching,Desktop os)
    {
        var clients=os.Capture();
        var before=os.Check(clients);
        if(before.Prompt || (!switching && !before.Empty)) return false;
        if(before.Empty && os.AnyMain()) throw new InvalidOperationException(Unverified);
        // A second launch may have happened during the passive grace period
        // without a visible window yet. Leave that process untouched.
        long recent=DateTime.UtcNow.AddSeconds(-5).ToFileTimeUtc();
        if(clients.Any(c=>c.Root && c.Start>recent && !before.Main.Values.Contains(c))) return false;
        foreach(var pair in before.Main)
        {
            if(os.Check(clients).Prompt) return false;
            os.Request(pair.Key,pair.Value);
        }
        // Do not force a visible window, even when a close request times out.
        for(int i=0;!before.Empty;i++)
        {
            os.Pause(150);
            var current=os.Check(clients);
            if(current.Empty) break;
            if(i>=39 || current.Prompt || current.Main.Keys.Any(h=>!before.Main.ContainsKey(h))) return false;
        }
        // Give Electron time to persist state. Passive exit already follows the
        // meter's five-second grace period after the last window disappeared.
        if(switching && clients.Count>0) os.Pause(1800);
        if(os.Capture().Any(now=>!clients.Exists(old=>old.Same(now)))) return false;
        if(os.AnyMain() || !os.Check(clients).Empty) return false;
        bool stoppedRoot=false;
        foreach(var client in clients)
        {
            if(stoppedRoot && !client.Root) {os.Pause(850);stoppedRoot=false;}
            if(!os.Running(client)) continue;
            if(os.AnyMain() || !os.Check(clients).Empty) return false;
            try {os.Stop(client);}
            catch(ExitPending e)
            {
                if(!switching || !e.Accepted) throw;
                // Give a slow exit a chance to finish. No further termination
                // requests once the wait on a verified process has timed out.
                return ConfirmExit(clients,os);
            }
            if(client.Root) stoppedRoot=true;
        }
        if(switching) return ConfirmExit(clients,os);
        if(os.AnyMain()) return false;
        if(clients.Any(os.Running) || os.Capture().Count>0) throw new InvalidOperationException(Pending);
        return true;
    }
}
