using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using Client=DesktopLifecycle.Client;
using Desktop=DesktopLifecycle.Desktop;
using WindowSet=DesktopLifecycle.Windows;

internal static class SingleDesktopChecks
{
    sealed class Trial
    {
        internal readonly List<Client> all=new List<Client>();
        internal readonly WindowSet windows=new WindowSet();
        internal readonly List<uint> stopped=new List<uint>();
        internal readonly List<IntPtr> sent=new List<IntPtr>(),pets=new List<IntPtr>();
        internal readonly Desktop os=new Desktop();
        internal readonly SingleDesktop observer;
        internal readonly Client original,other;
        internal bool busy,paused,refuse;
        internal int observes;
        internal Action BeforeCheck;
        internal Trial()
        {
            original=Item(1,0,100,true);other=Item(3,0,300,true);
            all.Add(original);all.Add(Item(2,1,150,false));
            windows.Main.Add((IntPtr)11,original);
            windows.Pets.Add((IntPtr)12,original);
            os.Capture=()=>new List<Client>(all);
            os.Check=delegate(List<Client> group){
                if(BeforeCheck!=null) BeforeCheck();
                var w=new WindowSet{Prompt=windows.Prompt};
                foreach(var entry in windows.Main)
                    if(group.Contains(entry.Value)) w.Main.Add(entry.Key,entry.Value);
                foreach(var entry in windows.Pets)
                    if(group.Contains(entry.Value)) w.Pets.Add(entry.Key,entry.Value);
                return w;
            };
            os.Request=delegate(IntPtr h,Client c){
                sent.Add(h);
                if(!refuse) windows.Main.Remove(h);
            };
            os.Running=c=>all.Contains(c);
            os.Stop=delegate(Client c){
                if(c==original || c.Pid==2) throw new Exception("Attempted to stop protected group");
                stopped.Add(c.Pid);
                all.Remove(c);
                if(c==other) windows.Pets.Remove((IntPtr)32);
            };
            os.Pause=delegate{};
            os.AnyMain=()=>windows.Main.Count>0;
            observer=new SingleDesktop(os,c=>busy,delegate(IntPtr h,Client c){pets.Add(h);windows.Pets.Remove(h);});
            Scan(0);
        }
        internal static Client Item(uint id,uint parent,long at,bool root)
        {
            return new Client{Pid=id,Parent=parent,Image="test.exe",Start=at,Root=root};
        }
        internal void AddOther(bool main)
        {
            all.Add(other);all.Add(Item(4,3,301,false));all.Add(Item(5,4,302,false));
            if(main) windows.Main.Add((IntPtr)31,other);
            windows.Pets.Add((IntPtr)32,other);
        }
        internal void Scan(long when)
        {
            observes++;
            observer.Observe(when,()=>paused);
        }
        internal bool Untouched()
        {
            return sent.Count==0 && stopped.Count==0 && pets.Count==0;
        }
    }
    internal static void Run(Action<bool,string> verify)
    {
        var t=new Trial();
        t.Scan(2000);
        verify(t.Untouched(),"one desktop is not touched");
        t.AddOther(false);
        t.Scan(3000);t.Scan(6999);
        verify(t.Untouched(),"transient second desktop cannot be killed");
        t.Scan(7000);
        verify(t.stopped.SequenceEqual(new uint[]{3,4,5}) && t.sent.Count==0 && t.windows.Main.Count==1 &&
            t.windows.Pets.Count==1 && t.all.Count==2,"background duplicate and its own helpers only");
        t=new Trial();t.AddOther(true);
        t.Scan(100);t.Scan(1900);
        verify(t.sent.SequenceEqual(new[]{(IntPtr)31}) && t.stopped.Count==0,"request normal close of a second instance before touching background");
        t.Scan(2000);t.Scan(6000);
        verify(t.stopped.Count==3 && t.windows.Main.ContainsKey((IntPtr)11),"old desktop survives closing a separate window and residual pet");
        t=new Trial();t.AddOther(false);t.windows.Pets.Clear();
        t.Scan(100);t.Scan(10000);
        verify(t.Untouched(),"an orphan helper is never treated as a duplicate desktop");
        t.all.Last().Server=true;
        t.Scan(11000);t.Scan(15200);
        verify(t.stopped.Count==3,"an idle second desktop with hidden pet and verified server can still retire");
        t=new Trial();t.AddOther(true);t.refuse=true;
        t.Scan(100);t.Scan(2000);t.Scan(30000);
        verify(t.stopped.Count==0 && t.sent.Count==1 && t.windows.Main.Count==2,"no repeated close or force on a refusing window");
        t=new Trial();t.AddOther(true);t.busy=true;
        t.Scan(100);t.Scan(10000);
        verify(t.Untouched(),"protect additional live work");
        t.busy=false;t.Scan(11000);t.Scan(13000);
        verify(t.sent.Count==1 && t.stopped.Count==0,"resume after work finishes");
        t=new Trial();t.AddOther(false);t.Scan(100);
        t.windows.Prompt=true;t.Scan(10000);
        t.windows.Prompt=false;t.Scan(10400);
        verify(t.Untouched(),"confirmation restarts the observation interval");
        t.paused=true;t.Scan(16000);
        verify(t.Untouched(),"account handoff blocks observer");
        t=new Trial();t.AddOther(false);t.Scan(100);
        t.windows.Main.Clear();t.Scan(9000);
        verify(t.Untouched(),"last window shutdown belongs to separate lifecycle");
        t=new Trial();t.AddOther(false);t.Scan(100);
        t.windows.Main.Add((IntPtr)31,t.other);t.Scan(4900);
        verify(t.Untouched(),"reappearing window cancels cleanup");
        t=new Trial();t.AddOther(false);t.Scan(100);
        t.all.Remove(t.other);t.all.Add(Trial.Item(3,0,400,true));t.Scan(4900);
        verify(t.Untouched(),"recycled root PID cannot inherit an old retirement");
        t=new Trial();t.AddOther(false);t.Scan(100);
        int checks=0;
        t.BeforeCheck=delegate{if(++checks==3) t.windows.Main.Add((IntPtr)31,t.other);};
        t.Scan(4900);
        verify(t.Untouched(),"final window race cannot stop a reopened instance");
        t=new Trial();t.AddOther(false);t.Scan(100);
        int rounds=0;
        t.BeforeCheck=delegate{if(++rounds==3) t.windows.Main.Clear();};
        t.Scan(4900);
        verify(t.Untouched(),"loss of original window while planning stops cleanup");
        t=new Trial();t.windows.Pets.Add((IntPtr)13,t.original);
        t.Scan(100);t.Scan(2000);
        verify(t.pets.SequenceEqual(new[]{(IntPtr)13}) && t.windows.Pets.ContainsKey((IntPtr)12)
            && t.stopped.Count==0,"same process extra pet receives only a window close");
        t=new Trial();t.other.Start=50;t.AddOther(true);
        t.Scan(100);t.Scan(2000);
        verify(t.sent.Single()==(IntPtr)31,"pinned window remains primary even when another process is older");
        RealWindows(verify);
        Console.WriteLine("Single desktop: background, multiple mains, pets, races, live work and native WM_CLOSE OK");
    }
    static void RealWindows(Action<bool,string> verify)
    {
        // Exercise the actual WM_CLOSE path on our own two disposable forms.
        using(var first=new Form())
        using(var second=new Form())
        using(var self=System.Diagnostics.Process.GetCurrentProcess())
        {
            var root=new Client{Root=true,Pid=(uint)self.Id,Start=self.StartTime.ToFileTimeUtc(),Image=self.MainModule.FileName};
            var os=new Desktop();
            os.Capture=()=>new List<Client>{root};
            os.Check=delegate{
                var state=new WindowSet();
                if(first.Visible) state.Main.Add(first.Handle,root);
                if(second.Visible) state.Main.Add(second.Handle,root);
                return state;
            };
            os.Stop=c=>{throw new Exception("Two windows must never stop their host");};
            var guard=new SingleDesktop(os,c=>false,delegate{throw new Exception("Unexpected pet");});
            first.Show();Application.DoEvents();guard.Observe(0,()=>false);
            second.Show();Application.DoEvents();guard.Observe(100,()=>false);guard.Observe(2100,()=>false);
            Application.DoEvents();
            verify(second.IsDisposed && first.Visible && !first.IsDisposed,"real duplicated window closed without stopping first window");
        }
    }
}
