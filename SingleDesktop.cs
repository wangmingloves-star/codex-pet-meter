using System;
using System.Collections.Generic;
using System.Linq;
using Client=DesktopLifecycle.Client;
using Desktop=DesktopLifecycle.Desktop;
using WindowSet=DesktopLifecycle.Windows;

// One observer per running meter. Never infer the active session from the
// foreground window: a fresh external launch can take focus before we see it.
internal sealed class SingleDesktop
{
    readonly Desktop os;
    readonly Func<Client,bool> busy;
    readonly Action<IntPtr,Client> closePet;
    Client keeper,pending;
    IntPtr main,pet,extra;
    long since;
    bool requested;
    internal SingleDesktop() : this(new Desktop(),DesktopWork.Busy,DesktopLifecycle.RequestPetClose) {}
    internal SingleDesktop(Desktop desktop,Func<Client,bool> work,Action<IntPtr,Client> dismiss)
    {
        os=desktop; busy=work; closePet=dismiss;
    }
    internal bool Focus() {return DesktopLifecycle.FocusExisting(main,keeper);}
    static bool Owns(Dictionary<IntPtr,Client> windows,IntPtr hwnd,Client owner)
    {
        Client live;
        return owner!=null && windows.TryGetValue(hwnd,out live) && owner.Same(live);
    }
    static List<Client> Group(List<Client> all,Client root)
    {
        var group=all.Where(c=>c.Root && root.Same(c)).ToList();
        for(int i=0;i<group.Count;i++)
        {
            var parent=group[i];
            group.AddRange(all.Where(c=>!c.Root && c.Parent==parent.Pid &&
                c.Start>=parent.Start && !group.Contains(c)));
        }
        return group;
    }
    bool Stable(Client owner,IntPtr handle,long now,long grace)
    {
        if(pending==null || !pending.Same(owner) || extra!=handle || now<since)
        {
            pending=owner;extra=handle;since=now;requested=false;
            return false;
        }
        return now-since>=grace && !requested;
    }
    bool Safe(WindowSet view,Func<bool> paused)
    {
        return !paused() && !view.Prompt && Owns(view.Main,main,keeper) && os.Running(keeper);
    }
    // This method is serialized with account handoff and last-window shutdown.
    // The return value asks the UI to schedule another observation soon.
    internal bool Observe(long now,Func<bool> paused)
    {
        var all=os.Capture();
        var view=os.Check(all);
        if(paused() || view.Prompt || view.Main.Count==0 || view.Main.Values.Any(c=>!c.Root))
        {
            pending=null;
            return false;
        }
        if(!Owns(view.Main,main,keeper))
        {
            var first=view.Main.OrderByDescending(p=>keeper!=null && keeper.Same(p.Value))
                .ThenBy(p=>p.Value.Start).First();
            keeper=first.Value;main=first.Key;pet=IntPtr.Zero;pending=null;
        }
        if(!Owns(view.Pets,pet,keeper))
            pet=view.Pets.Where(p=>keeper.Same(p.Value)).Select(p=>p.Key).FirstOrDefault();

        // Multiple windows under one Electron process share the same services.
        // Only request a normal window close, never terminate this process.
        var duplicate=view.Main.FirstOrDefault(p=>p.Key!=main && keeper.Same(p.Value));
        bool overlay=duplicate.Key==IntPtr.Zero;
        if(overlay) duplicate=view.Pets.FirstOrDefault(p=>p.Key!=pet && keeper.Same(p.Value));
        if(duplicate.Key!=IntPtr.Zero)
        {
            if(Stable(keeper,duplicate.Key,now,1800))
            {
                var current=os.Check(all);
                if(Safe(current,paused) && Owns(overlay?current.Pets:current.Main,duplicate.Key,keeper) &&
                    (!overlay || Owns(current.Pets,pet,keeper)))
                {
                    if(overlay) closePet(duplicate.Key,keeper);
                    else os.Request(duplicate.Key,keeper);
                    requested=true;
                }
            }
            return true;
        }

        foreach(var other in all.Where(p=>p.Root && !keeper.Same(p)).OrderBy(p=>p.Start))
        {
            if(paused()) return false;
            var handle=view.Main.Where(p=>p.Value.Same(other)).Select(p=>p.Key).FirstOrDefault();
            // A renderer that outlived its parent can look like a root. Require
            // a desktop window, a pet, or a verified desktop server under it.
            if(handle==IntPtr.Zero && !view.Pets.Values.Any(p=>p.Same(other)) && !Group(all,other).Any(p=>p.Server)) continue;
            if(busy(other)) continue;
            if(!Stable(other,handle,now,handle==IntPtr.Zero?4000:1800)) return true;
            var current=os.Check(all);
            if(!Safe(current,paused) || !os.Running(other)) return false;
            if(handle!=IntPtr.Zero)
            {
                if(Owns(current.Main,handle,other))
                {
                    os.Request(handle,other);
                    requested=true;
                }
            }
            else
            {
                // A dismissed window can leave a pet and services indefinitely.
                // Wait for two matching inventories with no main window.
                Retire(all,other,paused);
                pending=null;
            }
            return true;
        }
        pending=null;
        return false;
    }
    void Retire(List<Client> all,Client other,Func<bool> paused)
    {
        var group=Group(all,other);
        if(group.Count==0 || group.Any(c=>keeper.Same(c)) || !os.Check(group).Empty) return;
        // Scope the existing shutdown code to the verified duplicate only.
        // Recheck the original IDs on every capture and before every stop.
        var scoped=new Desktop{
            Capture=()=>os.Capture().Where(c=>group.Any(old=>old.Same(c)) ||
                group.Any(old=>old.Pid==c.Parent && c.Start>=old.Start && !c.Root)).ToList(),
            Check=delegate(List<Client> targets){
                var state=os.Check(targets);
                // Losing the original window is an ordinary cancellation here,
                // not a failure to identify the desktop at system shutdown.
                if(!Safe(os.Check(all),paused)) state.Prompt=true;
                return state;
            },
            Running=os.Running,Pause=os.Pause,
            AnyMain=()=>!os.Check(group).Empty,
            Request=delegate{throw new InvalidOperationException("多余的窗口已重新打开，暂缓清理。");},
            Stop=delegate(Client client){
                if(!group.Any(old=>old.Same(client)) || client.Same(keeper) ||
                    (client.Root && busy(client)) || !Safe(os.Check(all),paused) || !os.Check(group).Empty)
                    throw new InvalidOperationException("窗口或任务状态有变化，暂缓清理。");
                os.Stop(client);
            }
        };
        DesktopLifecycle.Close(false,scoped);
    }
}
