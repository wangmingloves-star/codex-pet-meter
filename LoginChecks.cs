using System;
using System.IO;

internal static class LoginChecks
{
    const string ThreadId="01900000-1234-7000-8000-abcdef123456";
    // The mock client identifies a synthetic session by its file length. No
    // credential contents, desktop processes, or real profile paths are used.
    sealed class Fixture
    {
        internal readonly string Root,Home;
        internal readonly AccountBook Book;
        internal readonly SharedLogins Logins;
        internal readonly AccountSlot Main,Other;
        internal Func<string,string> Read;
        internal Action BeforeStop,AfterStop,OnLaunch;
        internal bool Running,CanFocus=true;
        internal int Launches,Stops;
        internal string HandedOff,Order="";
        int time;

        internal Fixture()
        {
            Root=Path.Combine(Path.GetTempPath(),"Meter 模拟登录 "+Guid.NewGuid().ToString("N"));
            Home=Directory.CreateDirectory(Path.Combine(Root,"shared")).FullName;
            Book=new AccountBook(Path.Combine(Root,"profiles"));
            Main=Book.Rename(Book.ReadPrimary(),"常用");
            Other=Book.Add("工作");
            Put(Home,1);
            Put(Other.Home,2);
            Read=Identity;
            Logins=Reload();
        }
        internal SharedLogins Reload()
        {
            return new SharedLogins(Book,Home,(app,dir)=>Read(dir));
        }
        string Auth(string dir)
        {
            if(!Path.GetFullPath(dir).StartsWith(Root+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))
                throw new Exception("Fixture path escaped its private directory");
            return Path.Combine(dir,"auth.json");
        }
        internal void Put(string dir,int bytes)
        {
            string path=Auth(dir);
            File.WriteAllBytes(path,new byte[bytes]);
            File.SetLastWriteTimeUtc(path,new DateTime(2025,1,1,0,0,0,DateTimeKind.Utc).AddSeconds(++time));
        }
        internal void Logout()
        {
            File.Move(Auth(Home),Path.Combine(Root,Guid.NewGuid().ToString("N")+".signed-out"));
        }
        internal long Size(string dir)
        {
            var file=new FileInfo(Auth(dir));
            return file.Exists?file.Length:0;
        }
        internal string Identity(string dir)
        {
            // 2 and 12 emulate separate valid logins of the same user.
            long id=Size(dir)%10;
            if(id<1 || id>6) throw new Exception("Unexpected identity lookup");
            return new string((char)('A'+id-1),64);
        }
        internal SharedLogins.Current Select(AccountSlot slot)
        {
            Order="";
            return Logins.Switch(null,slot,()=>{Order+="focus";return CanFocus;},
                ()=>{Order+="stop";Stops++;if(AfterStop!=null) AfterStop();},
                ()=>Running,
                thread=>{Order+="launch";Launches++;HandedOff=thread;if(OnLaunch!=null) OnLaunch();},
                ()=>{Order+="route";if(BeforeStop!=null) BeforeStop();return ThreadId;});
        }
    }
    static bool Blocked(Action action)
    {
        try {action();}
        catch(InvalidOperationException){return true;}
        catch(IOException){return true;}
        return false;
    }
    static void RoundTrip(Action<bool,string> verify)
    {
        var f=new Fixture();
        var s=f.Logins;
        string saved=s.Park(f.Main);
        string local=Directory.CreateDirectory(Path.Combine(f.Home,"sessions")).FullName;
        string thread=Path.Combine(local,"rollout-test.jsonl"),state=Path.Combine(f.Home,"state_5.sqlite");
        File.WriteAllText(thread,"fixture thread");
        File.WriteAllText(state,"fixture index");
        var initial=s.Refresh(null);
        verify(initial.SignedIn && initial.Slot.Name=="常用" && !s.Changed,"recognize original login");
        s.Learn(null,f.Other);
        verify(f.Size(f.Home)==1 && f.Size(f.Other.Home)==2,"learning keeps legacy logins in place");
        var next=f.Select(f.Other);
        verify(next.SignedIn && next.Slot.Id==f.Other.Id && f.Size(f.Home)==2 &&
            f.Size(saved)==1 && f.Size(f.Other.Home)==0,"single active login and parked primary");
        verify(f.Order=="routestoplaunch" && f.HandedOff==ThreadId,"capture local thread before shutdown, launch once");
        var renamed=f.Book.Rename(f.Other,"工作新名");
        var reopened=f.Reload();
        verify(reopened.Last().Id==renamed.Id && reopened.Refresh(null).Slot.Name=="工作新名",
            "active nickname and identity persist across restart");
        verify(Blocked(()=>f.Select(f.Other)) && f.Stops==1,"reject stale menu without closing the desktop");
        verify(f.Select(renamed).Slot.Id==renamed.Id && f.Order=="focus" && f.Launches==1 && f.Stops==1,
            "repeat clicks only focus the shared desktop");
        f.CanFocus=false;
        verify(f.Select(renamed).SignedIn && f.Launches==2 && f.Stops==2 && f.Size(f.Home)==2,
            "consolidate legacy windows without swapping the active login");
        File.AppendAllText(thread," continued");
        verify(f.Select(f.Main).SignedIn && f.Size(f.Home)==1 && f.Size(saved)==0 &&
            f.Size(renamed.Home)==2 && s.Last().Id==f.Main.Id,"restore original login without new sign-in");
        verify(File.ReadAllText(thread)=="fixture thread continued" && File.ReadAllText(state)=="fixture index" &&
            !Directory.Exists(Path.Combine(renamed.Home,"sessions")) &&
            !File.Exists(Path.Combine(renamed.Home,"state_5.sqlite")),"shared thread and index remain in place");
    }
    static void ManualChanges(Action<bool,string> verify)
    {
        var f=new Fixture();
        var s=f.Logins;
        s.Refresh(null);
        s.Learn(null,f.Other);
        var b=f.Book.Rename(f.Other,"改名后");
        f.Logout();
        verify(s.Changed && !s.Refresh(null).SignedIn && s.Last().Id==f.Main.Id && !s.Changed,
            "logout invalidates session without forgetting identity");
        f.Put(f.Home,12);
        verify(s.Changed && s.Refresh(null).Slot.Name=="改名后" && f.Book.Read().Count==2,
            "manual sign-in under another slot resolves the original nickname");
        var added=f.Book.Add("新工作");
        var empty=f.Select(added);
        verify(!empty.SignedIn && empty.Slot.Id==added.Id && f.Size(f.Home)==0 && f.Size(b.Home)==12,
            "first login opens without credentials of the previous account");
        verify(Directory.GetFiles(b.Home,"prior-*.json").Length==1,"keep earlier login after manual reauthentication");
        f.Put(f.Home,3);
        verify(s.Refresh(null).Slot.Id==added.Id && f.Book.Read().Count==3,"initial login binds the new nickname");
        f.Logout();
        f.Put(f.Home,13);
        verify(s.Refresh(null).Slot.Id==added.Id && f.Book.Read().Count==3,"renewed login keeps name");
        f.Put(f.Home,4);
        var other=s.Refresh(null);
        verify(other.SignedIn && other.Slot.Id!=added.Id && other.Slot.Id!=b.Id && other.Slot.Id!=f.Main.Id &&
            f.Book.Read().Count==4 && f.Reload().Refresh(null).Slot.Id==other.Slot.Id,
            "unknown manual sign-in never steals an existing name");
        f.Logout();
        verify(!s.Refresh(null).SignedIn && f.Select(b).SignedIn && f.Size(f.Home)==12,
            "select existing account from signed-out desktop");
        f.Logout();
        verify(!s.Refresh(null).SignedIn && !f.Select(b).SignedIn && f.Size(f.Home)==0,
            "do not silently revive superseded sessions after explicit logout");
    }
    static void Failures(Action<bool,string> verify)
    {
        var f=new Fixture();
        var s=f.Logins;
        s.Refresh(null);
        s.Learn(null,f.Other);
        f.Read=dir=>null;
        verify(Blocked(()=>f.Select(f.Other)) && f.Stops==0 && s.Last().Id==f.Main.Id,
            "missing identity is not a logout or a valid switch");
        f.Read=dir=>"malformed";
        verify(Blocked(()=>s.Refresh(null)) && f.Book.Read().Count==2,"invalid identity cannot allocate an account");
        f.Read=dir=>{var id=f.Identity(dir);f.Put(dir,11);return id;};
        verify(Blocked(()=>f.Select(f.Other)) && f.Stops==0,"login changes while reading identity");
        f.Read=f.Identity;
        f.Put(f.Other.Home,3);
        verify(Blocked(()=>f.Select(f.Other)) && f.Stops==0 && f.Size(f.Other.Home)==3,
            "mismatched parked login blocked before shutdown");
        f.Put(f.Other.Home,2);
        f.BeforeStop=()=>f.Put(f.Home,1);
        verify(Blocked(()=>f.Select(f.Other)) && f.Stops==0,"cancel a race during route capture");
        f.BeforeStop=null;
        f.Running=true;
        verify(Blocked(()=>f.Select(f.Other)) && f.Launches==0 && f.Size(f.Home)==1,
            "no second launch while previous window is running");
        f.Running=false;
        f.AfterStop=()=>f.Put(f.Home,11);
        verify(Blocked(()=>f.Select(f.Other)) && f.Size(f.Home)==11 && f.Size(f.Other.Home)==2 && f.Launches==0,
            "client refreshed while exiting, do not move either session");
        f.AfterStop=null;
        f.OnLaunch=()=>{throw new InvalidOperationException("simulated launcher error");};
        verify(Blocked(()=>f.Select(f.Other)) && f.Size(f.Home)==11 && f.Size(f.Other.Home)==2 &&
            f.Size(s.Park(f.Main))==0 && s.Last().Id==f.Main.Id && s.Changed,"launch failure restores both logins and marker");
        f.Put(s.Park(f.Main),1);
        verify(Blocked(()=>f.Select(f.Other)) && f.Size(f.Home)==11 && f.Size(s.Park(f.Main))==1 &&
            f.Size(f.Other.Home)==2,"rollback also restores a prior parked login");
        f.OnLaunch=()=>{f.Running=true;throw new InvalidOperationException("desktop already started");};
        verify(Blocked(()=>f.Select(f.Other)) && f.Size(f.Home)==2 && f.Size(s.Park(f.Main))==11 &&
            s.Changed && f.Reload().Refresh(null).Slot.Id==f.Other.Id,"never roll back beneath a restarted desktop");
    }
    // Use the real switch worker and file transaction with an isolated desktop
    // and virtual time. No call here can launch or close a real client.
    sealed class Startup
    {
        internal readonly Fixture F=new Fixture();
        internal readonly DesktopActions Os;
        internal readonly DesktopLaunch Worker;
        internal bool Main=true,Background;
        internal int Time,Routes;
        internal Action Tick=delegate{};
        internal Action<int> OnStart=delegate{};
        internal Startup()
        {
            Os=new DesktopActions{
                Available=()=>true, Focus=()=>Main,
                Running=()=>Main || Background,
                SharedWindow=()=>Main,
                Route=delegate{Routes++;return ThreadId;},
                Close=delegate{F.Stops++;Main=false;if(F.AfterStop!=null) F.AfterStop();},
                Launch=delegate(string id){
                    if(Main || Background) throw new Exception("Duplicate launch");
                    F.HandedOff=id;
                    OnStart(++F.Launches);
                },
                Pause=ms=>{Time+=ms;Tick();},
                Cleanup=delegate{throw new Exception("Passive shutdown during startup");}
            };
            Worker=new DesktopLaunch(Os,()=>Main,F.Logins);
        }
        internal SharedLogins.Current Run(){return Worker.Switch(null,F.Other);}
        internal bool Original()
        {
            return F.Size(F.Home)==1 && F.Size(F.Other.Home)==2 && F.Logins.Last().Id==F.Main.Id;
        }
    }
    static void Launches(Action<bool,string> verify)
    {
        var d=new Startup();
        d.OnStart=n=>{d.Background=true;};
        d.Tick=()=>{d.Main=d.Time>=27000;};
        verify(d.Run().Slot.Id==d.F.Other.Id && d.F.Launches==1 && d.F.HandedOff==ThreadId &&
            d.Time>=27400 && d.F.Stops==1 && d.Routes==1,
            "slow client survives the old 25 second quit deadline and confirms a stable window");

        d=new Startup();
        d.Tick=()=>{d.Main=d.Time==200 || d.F.Launches==2;};
        verify(d.Run().SignedIn && d.F.Launches==2 && d.Time>=6400 && d.F.HandedOff==null &&
            d.F.Stops==1 && d.Routes==1 && d.F.Size(d.F.Home)==2,
            "a brief flash then no client permits just one normal retry without another login exchange");

        d=new Startup();
        d.OnStart=n=>{if(n==1) throw new InvalidOperationException("alias failed");d.Main=true;};
        verify(d.Run().SignedIn && d.F.Launches==2 && d.F.Stops==1 && d.Main,
            "a rejected request retries only after confirming the desktop is empty");

        d=new Startup();
        d.Tick=()=>{d.Background=d.Time>=5400;d.Main=d.Time>=9000;};
        verify(d.Run().SignedIn && d.F.Launches==1 && d.Main,
            "manual startup between empty checks suppresses retry");

        d=new Startup();
        d.OnStart=n=>{d.Background=true;};
        verify(Blocked(()=>d.Run()) && !d.Worker.Recovered && d.F.Launches==1 && d.F.Stops==1 &&
            d.F.Size(d.F.Home)==2 && d.F.Logins.Last().Id==d.F.Other.Id && d.Time==30000,
            "background without main is bounded and never rolled back or relaunched");
        var second=new DesktopLaunch(d.Os,()=>d.Main,d.F.Logins);
        verify(Blocked(()=>second.Switch(null,d.F.Main,true)) && d.F.Stops==1 && d.F.Launches==1 && !second.Closing,
            "a new click cannot close the slow, protected client");

        d=new Startup();
        d.F.AfterStop=()=>{throw new DesktopLifecycle.ExitPending();};
        verify(Blocked(()=>d.Run()) && d.Original() && d.F.Launches==0,
            "a detached service still exiting vetoes recovery even with a clean desktop snapshot");

        d=new Startup();
        d.Os.SharedWindow=()=>false;
        d.OnStart=n=>d.Main=true;
        verify(Blocked(()=>d.Run()) && d.F.Launches==1 && d.F.Size(d.F.Home)==2 && d.Main,
            "an unverified window is neither success nor permission to replace its login or relaunch");

        d=new Startup();
        d.OnStart=n=>d.Main=true;
        d.Os.SharedWindow=()=>{if(d.F.Launches==1) d.Main=false;return d.Main;};
        verify(d.Run().SignedIn && d.F.Launches==2 && d.Main,
            "a client that exits during shared window verification can recover");

        d=new Startup();
        d.OnStart=n=>{if(n==3){if(!d.Original()) throw new Exception("premature recovery");d.Main=true;}};
        verify(Blocked(()=>d.Run()) && d.Worker.Recovered && d.Original() && d.F.Launches==3 &&
            d.F.Stops==1 && d.Routes==1 && d.F.HandedOff==null && d.Main,
            "two no-show attempts roll back both logins before recovering the original desktop");

        d=new Startup();
        verify(Blocked(()=>d.Run()) && !d.Worker.Recovered && d.Original() && d.F.Launches==3 && d.Time<25000,
            "failed recovery does not loop and leaves the original login in place");

        d=new Startup();
        d.F.AfterStop=()=>d.F.Put(d.F.Home,11);
        d.OnStart=n=>d.Main=true;
        verify(Blocked(()=>d.Run()) && d.F.Launches==1 && d.Worker.Recovered && d.F.Size(d.F.Home)==11 &&
            d.F.Size(d.F.Other.Home)==2 && d.F.HandedOff==null,
            "shutdown refresh reopens the unchanged effective login without swapping sessions");

        d=new Startup();
        d.F.AfterStop=()=>{throw new InvalidOperationException("late close failure");};
        d.OnStart=n=>d.Main=true;
        verify(Blocked(()=>d.Run()) && d.Worker.Recovered && d.Original() && d.F.Launches==1,
            "failure in close itself can recover after two empty checks");

        d=new Startup();
        d.F.AfterStop=()=>{d.Background=true;};
        verify(Blocked(()=>d.Run()) && d.Original() && d.F.Launches==0,
            "a live process after stop vetoes both exchange and recovery");

        d=new Startup();
        d.F.AfterStop=()=>{d.Background=true;};
        d.Tick=()=>{if(d.Time>=1500) d.Background=false;};
        d.OnStart=n=>d.Main=true;
        verify(Blocked(()=>d.Run()) && d.Worker.Recovered && d.Original() && d.F.Launches==1 && !d.Background,
            "a late natural exit allows recovery only after two clear checks");

        d=new Startup();
        d.OnStart=n=>d.F.Put(d.F.Home,12);
        verify(Blocked(()=>d.Run()) && d.F.Launches==1 && d.F.Size(d.F.Home)==12 &&
            d.F.Size(d.F.Logins.Park(d.F.Main))==1 && d.F.Size(d.F.Other.Home)==0,
            "external login write during startup prevents retry and unsafe file rollback");

        d=new Startup();
        d.OnStart=n=>{d.Os.Running=delegate{throw new InvalidOperationException("unknown client state");};};
        verify(Blocked(()=>d.Run()) && d.F.Launches==1 && d.F.Size(d.F.Home)==2 && !d.Worker.Recovered,
            "unsafe process query never licenses rollback or recovery");

        d=new Startup();
        d.Os.Available=()=>false;
        verify(Blocked(()=>d.Run()) && d.F.Launches==0 && d.F.Stops==0 && !d.Worker.Closing,
            "preflight cannot trigger recovery or remove a working window");
        Console.WriteLine("Window confirmation, slow startup, safe retry, login rollback and recovery OK");
    }
    static void Paths(Action<bool,string> verify)
    {
        var f=new Fixture();
        var s=f.Logins;
        s.Refresh(null);
        string marker=Path.Combine(f.Book.Root,"active-slot.txt");
        File.WriteAllText(marker,@"..\..\foreign");
        verify(s.Last().Id==f.Main.Id && s.Refresh(null).Slot.Id==f.Main.Id,
            "persisted selection can only point to a registered slot");
        var fake=new AccountSlot("工作",Path.Combine(f.Book.Root,".."));
        verify(Blocked(()=>f.Select(fake)) && f.Stops==0,"forged target cannot start a switch");
        verify(Blocked(()=>s.Park(fake)) && !Directory.Exists(Path.Combine(f.Root,"codex")),
            "reject parent traversal in profile paths");
        File.WriteAllText(Path.Combine(f.Other.DirectoryPath,"identity.sha256"),new string('A',97));
        verify(Blocked(()=>f.Select(f.Other)) && f.Stops==0 && f.Size(f.Home)==1,
            "oversized binding cannot be used for a switch");
    }
    internal static void Run(Action<bool,string> verify)
    {
        var early=new Fixture();
        early.Logins.Refresh(null);
        early.Logout();
        early.Put(early.Home,12);
        verify(early.Logins.Refresh(null).Slot.Id==early.Other.Id && early.Book.Read().Count==2,
            "manual re-login during migration discovers an unlearned saved slot");
        RoundTrip(verify);
        ManualChanges(verify);
        Failures(verify);
        Launches(verify);
        Paths(verify);
        Console.WriteLine("Isolated login handoff, relogin, identity, failure recovery and path checks OK");
    }
}
