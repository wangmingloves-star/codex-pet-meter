using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Client=DesktopLifecycle.Client;
using Desktop=DesktopLifecycle.Desktop;
using WindowSet=DesktopLifecycle.Windows;

internal static class LifecycleChecks
{
#if LIFECYCLE_CHECKS
    public static void Main()
    {
        Run(delegate(bool ok,string name){if(!ok) throw new Exception(name); Console.WriteLine("PASS "+name);});
    }
#endif
    static readonly string App=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
        "WindowsApps",@"OpenAI.Codex_1.0.0.0_x64__2p2nqsd0c76g0\app");
    static Client Process(uint id,uint parent,string name="ChatGPT.exe",long time=100)
    {
        return new Client{Pid=id,Parent=parent,Image=Path.Combine(App,name),Start=time};
    }
    sealed class Fake
    {
        internal readonly List<Client> Clients=DesktopLifecycle.SelectClients(new List<Client>{
            Process(1,90),Process(2,1),Process(3,2,@"resources\codex.exe")});
        internal readonly WindowSet Windows=new WindowSet();
        internal readonly List<uint> Stopped=new List<uint>();
        internal readonly Desktop Os=new Desktop();
        internal int Sent;
        internal Fake()
        {
            Os.Capture=()=>new List<Client>(Clients);
            Os.Check=delegate{
                var w=new WindowSet{Prompt=Windows.Prompt};
                foreach(var entry in Windows.Main) w.Main.Add(entry.Key,entry.Value);
                return w;
            };
            Os.AnyMain=()=>Windows.Main.Count>0;
            Os.Request=delegate(IntPtr h,Client c){Sent++;Windows.Main.Remove(h);};
            Os.Running=client=>Clients.Contains(client);
            Os.Stop=delegate(Client client){Stopped.Add(client.Pid);Clients.Remove(client);};
            Os.Pause=delegate{};
        }
        internal Fake Window(int h){Windows.Main.Add((IntPtr)h,Clients[0]);return this;}
        internal bool Close(bool switching){return DesktopLifecycle.Close(switching,Os);}
    }
    static void ExitChecks(Action<bool,string> verify)
    {
        var f=new Fake().Window(1);
        int waits=0;
        f.Os.Pause=delegate(int ms){if(ms==250) waits++;};
        verify(f.Close(true) && waits==1,"clean shutdown requires two clear inventories");

        f=new Fake().Window(1);
        var old=f.Clients[0];
        waits=0;
        f.Os.Pause=delegate(int ms){if(ms==250) waits++;};
        f.Os.Capture=()=>waits==1?new List<Client>{old}:new List<Client>(f.Clients);
        verify(f.Close(true) && waits==3 && f.Stopped.Count==3,
            "stale inventory after one clear check resets the stability interval without another stop");

        f=new Fake().Window(1);
        waits=0;
        f.Os.Stop=delegate(Client c){
            f.Stopped.Add(c.Pid);
            f.Clients.Remove(c);
            if(c.Server) throw new DesktopLifecycle.ExitPending(true);
        };
        f.Os.Running=c=>f.Clients.Contains(c) || (c.Server && waits<2);
        f.Os.Pause=delegate(int ms){if(ms==250) waits++;};
        verify(f.Close(true) && waits==3 && f.Stopped.SequenceEqual(new uint[]{1,2,3}),
            "wait for an orphaned original server after an accepted stop times out");

        f=new Fake().Window(1);
        f.Os.Pause=delegate(int ms){if(ms==250) f.Clients.Add(Process(1,90,"ChatGPT.exe",101));};
        verify(!f.Close(true) && f.Clients.Count==1 && f.Stopped.Count==3,
            "new process with the same PID during final check is protected before showing a window");
        f=new Fake().Window(1);
        f.Os.Pause=delegate(int ms){if(ms==250) f.Windows.Prompt=true;};
        verify(!f.Close(true),"prompt during final check prevents exchange");
        f=new Fake().Window(1);
        f.Os.Pause=delegate(int ms){if(ms==250) f.Os.AnyMain=()=>true;};
        verify(!f.Close(true) && f.Sent==1,"late main window cancels exchange without another close request");

        f=new Fake();
        waits=0;
        f.Os.Pause=delegate(int ms){if(ms==250) waits++;};
        f.Os.Stop=delegate(Client c){f.Stopped.Add(c.Pid);throw new DesktopLifecycle.ExitPending(true);};
        bool blocked=false;
        try {f.Close(true);} catch(DesktopLifecycle.ExitPending){blocked=true;}
        verify(blocked && waits==8 && f.Stopped.Count==1,"bounded wait never issues more termination requests");
        waits=0;
        blocked=false;
        try {f.Close(false);} catch(DesktopLifecycle.ExitPending){blocked=true;}
        verify(blocked && waits==0,"passive cleanup preserves the original timeout");
        f.Os.Stop=delegate{throw new DesktopLifecycle.ExitPending();};
        blocked=false;
        try {f.Close(true);} catch(DesktopLifecycle.ExitPending){blocked=true;}
        verify(blocked && waits==0,"a rejected stop is never converted into an accepted timeout");
    }
    internal static void Run(Action<bool,string> verify)
    {
        var clients=DesktopLifecycle.SelectClients(new List<Client>{
            Process(1,60),Process(2,1),Process(3,2,@"resources\codex.exe"),
            Process(4,60,@"resources\codex.exe"),Process(5,1,"cmd.exe"),
            Process(6,2,@"resources\codex.exe",95),Process(7,3,@"resources\codex.exe"),
            Process(8,1,@"resources\codex-command-runner.exe"),
            Process(9,1,@"C:\tools\ChatGPT.exe"),Process(10,90,"Codex.exe")});
        verify(clients.Select(p=>p.Pid).SequenceEqual(new uint[]{1,10,2,3}),"scope excludes standalone CLI, user tools and unrelated programs");
        verify(!clients[0].Same(Process(1,60,"ChatGPT.exe",101)),"PID reuse cannot match");
        verify(!DesktopLifecycle.DesktopImage(Path.Combine(App,"fake","ChatGPT.exe")),"nested imitation ignored");
        verify(!DesktopLifecycle.DesktopImage(Path.Combine(App.Replace("2p2nqsd0c76g0","fake"),"ChatGPT.exe")),"other package ignored");
        var f=new Fake().Window(1);
        verify(DesktopLifecycle.Reusable(f.Clients,f.Windows),"single client with one main is a reuse candidate");
        verify(!DesktopLifecycle.Reusable(clients,f.Windows),"background second client prevents reuse");
        f.Window(2);
        verify(!DesktopLifecycle.Reusable(f.Clients,f.Windows),"multiple windows require normalization");
        verify(!f.Close(false) && f.Sent==0 && f.Stopped.Count==0,"passive exit never closes a remaining main window");
        verify(f.Close(true) && f.Sent==2 && f.Stopped.SequenceEqual(new uint[]{1,2,3}),"switch asks all mains first, then clears the verified background");
        f=new Fake();
        verify(f.Close(false) && f.Sent==0 && f.Stopped.Count==3,"last window gone, pet and background still alive");
        f=new Fake();
        f.Clients[0].Start=DateTime.UtcNow.ToFileTimeUtc();
        verify(!f.Close(false) && f.Stopped.Count==0,"fresh launch with no window yet is left alone");
        f=new Fake().Window(1);
        f.Windows.Prompt=true;
        verify(!f.Close(true) && f.Sent==0 && f.Stopped.Count==0,"confirmation blocks switch");
        f=new Fake().Window(1);
        f.Os.Request=delegate{f.Sent++;};
        verify(!f.Close(true) && f.Stopped.Count==0 && f.Sent==1,"unresponsive main never forced");
        f=new Fake().Window(1);
        f.Os.Pause=delegate(int n){if(n==1800) f.Window(2);};
        verify(!f.Close(true) && f.Stopped.Count==0,"reopening aborts switch");
        f=new Fake().Window(1);
        f.Os.Pause=delegate{f.Windows.Prompt=true;};
        verify(!f.Close(true) && f.Stopped.Count==0,"confirmation during shutdown blocks switch");
        f=new Fake().Window(1);
        f.Os.Pause=delegate(int n){if(n==1800) f.Clients.Clear();};
        verify(f.Close(true) && f.Stopped.Count==0,"graceful exit needs no termination");
        f=new Fake();
        int reads=0;
        f.Os.Capture=delegate{
            var result=new List<Client>(f.Clients);
            if(++reads==2) result.Add(Process(1,60,"ChatGPT.exe",101));
            return result;
        };
        verify(!f.Close(false) && f.Stopped.Count==0,"replacement process blocks cleanup");
        f=new Fake();
        f.Os.Stop=delegate{};
        bool blocked=false;
        try {f.Close(true);} catch(InvalidOperationException){blocked=true;}
        verify(blocked,"remaining background blocks launch");
        f=new Fake();
        f.Os.AnyMain=()=>true;
        blocked=false;
        try {f.Close(true);} catch(InvalidOperationException){blocked=true;}
        verify(blocked && f.Stopped.Count==0,"unverified desktop never terminated");
        ExitChecks(verify);
    }
}
