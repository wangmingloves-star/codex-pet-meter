using System;
using System.Diagnostics;
using System.IO;
using System.Drawing;
using System.Drawing.Imaging;
using System.Threading;
using System.Windows.Forms;

// Drive the same handlers as a header or right click, only on the test form.
internal sealed partial class PetMeter
{
    internal ContextMenuStrip OpenTestMenu(MouseButtons button)
    {
        var point=PointToClient(Cursor.Position);
        var click=new MouseEventArgs(button,1,point.X,point.Y,0);
        OnMouseDown(click);
        OnMouseUp(click);
        return button==MouseButtons.Left?accountMenu:actions;
    }
}

internal static class Checks
{
    static int passes;
    static void Verify(bool ok,string message)
    {
        if(!ok) throw new Exception("Failed: "+message);
        ++passes;
    }
    static void Reject(string input)
    {
        try { QuotaReader.Parse(input); }
        catch(InvalidOperationException) {++passes;return;}
        throw new Exception("Expected rejection");
    }
    const string payload=@"{""rateLimitsByLimitId"":{""codex"":{""limitId"":""codex"",""primary"":{""usedPercent"":20,""windowDurationMins"":300,""resetsAt"":1704067200},""secondary"":{""usedPercent"":40,""windowDurationMins"":10080,""resetsAt"":1704672000}}},""rateLimits"":{""primary"":{""usedPercent"":100,""windowDurationMins"":300}}}";
    const string response=@"{""id"":2,""result"":"+payload+"}";
    static int FakeCli()
    {
        string expected=Environment.GetEnvironmentVariable("METER_TEST_HOME");
        if(expected!=null && Environment.GetEnvironmentVariable("CODEX_HOME")!=expected) return 7;
        if(!Console.ReadLine().Contains("initialize")) return 3;
        if(Environment.GetEnvironmentVariable("METER_FIXTURE")=="slow") { Thread.Sleep(10000); return 6; }
        Console.WriteLine(@"{""id"":1,""result"":{}}");
        if(!Console.ReadLine().Contains("initialized")) return 4;
        string call=Console.ReadLine();
        if(call.Contains("accountSession/list"))
        {
            if(!call.Contains("\"refreshWorkspaceMetadata\":false")) return 9;
            if(Environment.GetEnvironmentVariable("METER_FIXTURE")=="legacy")
                Console.WriteLine(@"{""id"":4,""error"":{""code"":-32601}}");
            else Console.WriteLine(@"{""id"":4,""result"":{""sessions"":[{""userId"":""other-user"",""isActive"":false},{""userId"":""fake-user"",""isActive"":true}]}}");
            call=Console.ReadLine();
        }
        if(call!=null && call.Contains("account/read"))
        {
            if(!call.Contains("\"refreshToken\":false")) return 8;
            Console.WriteLine(@"{""id"":3,""result"":{""account"":{""type"":""chatgpt""},""userId"":""fake-user""}}");
            call=Console.ReadLine();
        }
        if(call==null || !call.Contains("account/rateLimits/read")) return 5;
        Console.WriteLine(@"{""method"":""testevent""}");
        Console.WriteLine(response);
        return 0;
    }
    static void ReadTests()
    {
        var data=QuotaReader.Parse(response);
        Verify(data.Five==80 && data.Week==60,"prefer multi-bucket");
        Verify(data.FiveReset==DateTimeOffset.FromUnixTimeSeconds(1704067200).LocalDateTime && data.WeekReset.HasValue,"reset local time");
        var older=QuotaReader.Parse(@"{""rateLimits"":{""primary"":{""usedPercent"":49.5,""windowDurationMins"":10080}}}");
        Verify(older.Week==51 && older.Five==null && older.WeekReset==null,"weekly only");
        var limits=QuotaReader.Parse(@"{""rateLimits"":{""primary"":{""usedPercent"":104,""windowDurationMins"":300},""secondary"":{""usedPercent"":-8,""windowDurationMins"":10080}}}");
        Verify(limits.Five==0 && limits.Week==100,"clamp");
        Reject("{}"); Reject("not JSON");
        Reject(@"{""error"":{""message"":""test""}}");
        Reject(@"{""rateLimits"":{""primary"":{""usedPercent"":null,""windowDurationMins"":300}}}");
        Reject(@"{""rateLimits"":{""primary"":{""usedPercent"":0,""windowDurationMins"":30}}}");
        Reject(@"{""rateLimits"":{""limitId"":""other"",""primary"":{""usedPercent"":0,""windowDurationMins"":300}}}");
        string self=Application.ExecutablePath;
        Verify(QuotaReader.Query(self,4000).Week==60,"stdio handshake");
        var metadata=new System.Collections.Generic.Dictionary<string,object>{
            {"account",new System.Collections.Generic.Dictionary<string,object>{{"type","chatgpt"}}},
            {"userId","fake-user"}};
        var info=(System.Collections.Generic.Dictionary<string,object>)metadata["account"];
        info["email"]="person22@example.test";
        string key=QuotaReader.Fingerprint(metadata);
        Verify(QuotaReader.Hint(key)=="p***22@example.test","account hints only use masked email");
        info["email"]="renamed@example.test";
        Verify(QuotaReader.Fingerprint(metadata)==key,"a changed email does not override stable user ID");
        Verify(key.Length==64 && QuotaReader.Query(self,4000,null,key).Five==80,"quota tied to non-refreshing public identity");
        Environment.SetEnvironmentVariable("METER_FIXTURE","legacy");
        try {Verify(QuotaReader.Query(self,4000,null,key).Five==80,"older server identity fallback");}
        finally {Environment.SetEnvironmentVariable("METER_FIXTURE",null);}
        metadata["userId"]="other-user";
        bool refused=false;
        try {QuotaReader.Query(self,4000,null,QuotaReader.Fingerprint(metadata));}
        catch(InvalidOperationException){refused=true;}
        Verify(refused,"never show another user's balance");
        Environment.SetEnvironmentVariable("METER_FIXTURE","slow");
        var watch=Stopwatch.StartNew();
        try {QuotaReader.Query(self,400);throw new Exception("No timeout");}
        catch(InvalidOperationException e) {Verify(e.Message.Contains("超时") && watch.ElapsedMilliseconds<4000,"timeout");}
        finally {Environment.SetEnvironmentVariable("METER_FIXTURE",null);}
        Console.WriteLine("Reader OK (simulated stdio, parsing, timeout and cleanup)");
    }
    static void Geometry()
    {
        Verify(PetWindow.OverlayStyle(0x2800A8,0) && PetWindow.OverlayStyle(0x280088,0),"two pet styles");
        Verify(!PetWindow.OverlayStyle(0x240100,0) && !PetWindow.OverlayStyle(0x2800A8,0xC00000),"exclude main");
        Verify(PetWindow.MainStyle(0x240100,0) && PetWindow.MainStyle(0,0x20060000),"visible app and minimized resizable window");
        Verify(!PetWindow.MainStyle(0x2800A8,0) && !PetWindow.MainStyle(0x08040000,0x60000)
            && !PetWindow.MainStyle(0x40000,0x40060000) && !PetWindow.MainStyle(0,0),"no pet, non-activating popup, child or tray helper");
        using(var appWindow=new Form())
        {
            appWindow.Show();Application.DoEvents();
            Verify(PetWindow.MainCandidate(appWindow.Handle),"native app window accepted");
            appWindow.WindowState=FormWindowState.Minimized;Application.DoEvents();
            Verify(PetWindow.MainCandidate(appWindow.Handle),"minimize retains host");
            appWindow.Hide();Application.DoEvents();
            Verify(!PetWindow.MainCandidate(appWindow.Handle),"hidden window with live process no longer counts");
        }
        string pf=Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        Verify(PetWindow.IsApp(pf+@"\WindowsApps\OpenAI.Codex_26.1212.2500.0_x64__2p2nqsd0c76g0\app\ChatGPT.exe"),"app");
        Verify(!PetWindow.IsApp(@"C:\Other\ChatGPT.exe"),"ignore look-alike");
        foreach (float scale in new[]{1f,1.25f,1.5f,2f})
        foreach (int origin in new[]{-1920,0,1920})
        foreach (int x in new[]{0,390,900,1800})
        foreach(int y in new[]{0,420,950})
        {
            var area=new Rectangle(origin,0,1920,1040);
            var pet=new Rectangle(origin+x,y,120,110);
            var size=MeterArt.Measure(scale,false);
            var pt=PetDock.Locate(pet,area,size,scale,Point.Empty);
            var card=new Rectangle(pt,size);
            Verify(area.Contains(card) && !card.IntersectsWith(pet),"dock on screen");
            var far=PetDock.Locate(pet,area,size,scale,new Point(-3000,3000));
            Verify(area.Contains(new Rectangle(far,size)),"drag clamp");
        }
        Verify(MeterArt.Accent(20,MeterArt.Mint)==MeterArt.Mint
            && MeterArt.Accent(19,MeterArt.Mint)!=MeterArt.Mint
            && MeterArt.Accent(9,MeterArt.Mint)!=MeterArt.Accent(10,MeterArt.Mint),"alert colors");
        Console.WriteLine("DPI, side-switch, multi-monitor, alert transitions OK");
    }
    internal sealed class Trial:Layer
    {
        public void Place(Bitmap b,Point pt) {Present(b,pt,96);}
    }
    static bool WaitFor(Func<bool> predicate,int max)
    {
        var sw=Stopwatch.StartNew();
        do
        {
            Application.DoEvents();
            if(predicate()) return true;
            Thread.Sleep(10);
        } while(sw.ElapsedMilliseconds<max);
        return predicate();
    }
    static void Reconnect()
    {
        PetWindow live=new PetWindow {Pid=111,Scale=1.5f,Host=new Rectangle(680,350,480,540)};
        int calls=0,updates=0;
        using(var signal=new EventWaitHandle(false,EventResetMode.AutoReset))
        using(var meter=new PetMeter(signal,()=>live,old=>{updates++;return old==live;},delegate(string path,string home){
            Interlocked.Increment(ref calls);return QuotaReader.Parse(payload);
        },()=>true))
        {
            Verify(WaitFor(()=>meter.Visible && calls==1,3000),"attach and query");
            var firstLocation=meter.Location;
            live.Host.Offset(120,0);
            bool moved=WaitFor(()=>meter.Left==firstLocation.X+120,1700);
            Console.WriteLine("Move: "+firstLocation+" -> "+meter.Location+"; native location "+meter.PointToScreen(Point.Empty)+"; polls "+updates+"; host "+live.Host+"; area "+Screen.PrimaryScreen.WorkingArea);
            Verify(moved && meter.PointToScreen(Point.Empty)==meter.Location,"track drag in WinForms and on screen");
            live=null;
            Verify(WaitFor(()=>!meter.Visible,1700),"hide on exit");
            WaitFor(()=>false,1750);
            Verify(!meter.Visible && calls==1,"no query when absent");
            live=new PetWindow {Pid=234,Scale=1.5f,Host=new Rectangle(490,150,480,540)};
            Verify(WaitFor(()=>meter.Visible && calls==2 && meter.Location!=firstLocation,3500),"new pet and fresh query after restart");
            WaitFor(()=>false,250);
        }
        Console.WriteLine("Lifecycle OK (simulated pet move, close and restart under a new PID)");
    }
    static void StartupTests()
    {
        Verify(CodexStart.SameSubscription(CodexStart.Query),"subscription roundtrip");
        Verify(!CodexStart.SameSubscription(CodexStart.Query.Replace("Codex_","Unrelated_")),"no unrelated application");
        Verify(!CodexStart.SameSubscription(CodexStart.Query.Replace("201","211")),"no extra event type");
        var life=new DesktopLifetime();
        Verify(!life.ShouldStop(false,0) && !life.ShouldStop(false,4800),"allow startup");
        Verify(!life.ShouldStop(true,6000) && !life.ShouldStop(false,9800),"new session clears absence");
        Verify(!life.ShouldStop(false,14799) && life.ShouldStop(false,14800),"close with host");
        Verify(!life.ShouldStop(true,20000),"host recovered");
        var slow=new DesktopLifetime();
        Verify(!slow.ShouldStop(false,0) && !slow.ShouldStop(false,24999) && slow.ShouldStop(false,25000),"startup grace and abandoned launch");
        Verify(!life.ShouldStop(false,21000) && !life.ShouldStop(true,25500) && !life.ShouldStop(false,26000)
            && !life.ShouldStop(false,30999) && life.ShouldStop(false,31000),"another account window resets close timer");
        Console.WriteLine("Event filter, launch grace period and shutdown OK");
    }
    static void AccountTests()
    {
        string testFolder=Path.Combine(Application.StartupPath,"测试","账号 切换");
        var book=new AccountBook(testFolder);
        passes+=DialogChecks.Run(book);
        using(var dialog=new AccountDialog(book))
        {
            dialog.Show();
            Application.DoEvents();
            using(var shot=new Bitmap(dialog.Width,dialog.Height))
            {
                dialog.DrawToBitmap(shot,new Rectangle(0,0,dialog.Width,dialog.Height));
                shot.Save("add-dialog.png",ImageFormat.Png);
            }
            Verify(dialog.Visible && dialog.SavedSlot==null,"dialog opens without creating a profile");
            foreach(Control part in dialog.Controls)
                Verify(dialog.ClientRectangle.Contains(part.Bounds),"dialog content fits");
            dialog.Close();
        }
        string original=Environment.GetEnvironmentVariable("CODEX_HOME");
        Verify(!AccountBook.LabelOk("") && !AccountBook.LabelOk("..") &&
            !AccountBook.LabelOk("A/B") && !AccountBook.LabelOk("   ") &&
            !AccountBook.LabelOk("a@b.test") && !AccountBook.LabelOk("123456789"),"safe short labels");
        var a=book.Read().Find(x=>x.Name=="工作")??book.Add("工作");
        var b=book.Read().Find(x=>x.Name=="个人")??book.Add("个人");
        MenuTests(book,a,b);
        Verify(a.Home!=b.Home && a.Browser!=b.Browser && a.Home!=a.Browser,"distinct login paths and legacy browser paths");
        Verify(new AccountBook(testFolder).Read().Find(x=>x.Name=="工作").Home==a.Home,"stable re-open");
        foreach(string label in new[]{"主账号"," 工作 ","..\\other","a&b"})
        {
            bool failed=false;
            try{book.Add(label);}catch(ArgumentException){failed=true;}
            Verify(failed,"bad or duplicate name rejected");
        }
        string local=Guid.NewGuid().ToString("D");
        var shared=AccountLauncher.Build(local);
        Verify(!shared.UseShellExecute && shared.FileName==AccountLauncher.Alias &&
            shared.Arguments=="--single-argument \"codex://threads/"+local+"\"" &&
            shared.EnvironmentVariables["CODEX_HOME"]==null &&
            shared.EnvironmentVariables["CODEX_ELECTRON_USER_DATA_PATH"]==null &&
            shared.EnvironmentVariables["OPENAI_API_KEY"]==null,"single launch shares task and desktop directories");
        Verify(AccountLauncher.Build(local+" --user-data-dir=bad").Arguments=="","reject injected launch parameters");
        var primary=AccountLauncher.Build(null);
        Verify(primary.Arguments=="" && primary.EnvironmentVariables["CODEX_HOME"]==null &&
            primary.EnvironmentVariables["CODEX_ELECTRON_USER_DATA_PATH"]==null,"primary has no profile override");
        Verify(original==Environment.GetEnvironmentVariable("CODEX_HOME"),"parent process unaffected");
        Environment.SetEnvironmentVariable("METER_TEST_HOME",a.Home);
        try{Verify(QuotaReader.Query(Application.ExecutablePath,4500,a.Home).Five==80,"query uses selected home");}
        finally{Environment.SetEnvironmentVariable("METER_TEST_HOME",null);}
        PetWindow live=new PetWindow{Pid=512,Scale=1.5f,Host=new Rectangle(510,300,480,560)};
        int launched=0;
        AccountSlot opened=null;
        using(var signal=new EventWaitHandle(false,EventResetMode.AutoReset))
        using(var gate=new ManualResetEvent(false))
        using(var pending=new ManualResetEvent(false))
        using(var meter=new PetMeter(signal,()=>live,old=>true,delegate(string path,string home){
            if(home==a.Home) {pending.Set();gate.WaitOne(5500);}
            return new QuotaSnapshot{Five=home==a.Home?25:home==b.Home?63:88,Week=51};
        },()=>true,book,delegate(AccountSlot slot){opened=slot;launched++;}))
        {
            Verify(WaitFor(()=>meter.ShownQuota!=null && meter.ShownQuota.Five==88,3000),"primary displayed");
            var menu=meter.PrepareAccounts();
            Verify(menu.Items.Count==10 && menu.Items[4] is ResetPanel && menu.Items[0] is BalanceRow && menu.Items[1].Text=="主账号" && ((ToolStripMenuItem)menu.Items[1]).Checked && menu.Items[6].Text=="刷新全部额度" && menu.Items[7].Text.Contains("添加账号") && menu.Items[8].Text.Contains("修改账号名称") && menu.Items[9].Text=="删除账号…" && menu.Items[9].Enabled,"account menu");
            ToolStripItem choose=null;
            foreach(ToolStripItem item in menu.Items) if(item.Text=="工作") choose=item;
            choose.PerformClick();
            Verify(launched==1 && opened.Home==a.Home && meter.ShownQuota==null,"click clears old quota");
            Verify(WaitFor(()=>pending.WaitOne(0),3200),"account A query started");
            meter.SelectAccount(b);
            gate.Set();
            WaitFor(()=>false,330);
            Verify(meter.SelectedName=="个人" && meter.ShownQuota==null,"late A cannot replace B");
            Verify(WaitFor(()=>meter.ShownQuota!=null && meter.ShownQuota.Five==63,3400),"B displayed");
            meter.PrepareAccounts().Items[1].PerformClick();
            Verify(launched==3 && opened.Home==null && WaitFor(()=>meter.ShownQuota!=null && meter.ShownQuota.Five==88,1600),"primary restored");
        }
        Console.WriteLine("Account menu, aliases, per-profile quota, delayed results and primary restore OK");
    }
    static void RenameViaMenu(PetMeter meter,Action<AccountDialog,ListBox,TextBox> edit)
    {
        ManageViaMenu(meter,false,delegate(AccountDialog dialog,ListBox list){
            TextBox input=null;
            foreach(Control c in dialog.Controls) if(c is TextBox) input=(TextBox)c;
            Verify(input!=null && input.Text==meter.SelectedName && list.SelectedIndex>=0,"rename preselects active profile");
            edit(dialog,list,input);
        });
    }
    static void ManageViaMenu(PetMeter meter,bool remove,Action<AccountDialog,ListBox> edit)
    {
        var menu=meter.PrepareAccounts();
        menu.Show(new Point(35,70));
        bool handled=false;
        Exception failure=null;
        using(var drive=new System.Windows.Forms.Timer{Interval=80})
        {
            drive.Tick+=delegate{
                AccountDialog dialog=null;
                foreach(Form form in Application.OpenForms) if(form is AccountDialog && form.Visible) dialog=(AccountDialog)form;
                if(dialog==null) return;
                drive.Stop();
                try
                {
                    Verify(!menu.Visible && dialog.Text==(remove?"删除账号":"修改账号名称"),"editor activated after menu closed");
                    Verify(!meter.Visible,"account editor stays clear of the topmost card");
                    ListBox list=null;
                    foreach(Control c in dialog.Controls)
                    {
                        if(c is ListBox) list=(ListBox)c;
                        Verify(dialog.ClientRectangle.Contains(c.Bounds),"management control fits");
                    }
                    Verify(list!=null,"management list present");
                    edit(dialog,list);
                    Verify(dialog.DialogResult!=DialogResult.None,"management dialog finished");
                }
                catch(Exception e){failure=e;dialog.Close();}
                finally{handled=true;}
            };
            drive.Start();
            menu.Items[menu.Items.Count-(remove?1:2)].PerformClick();
            Verify(WaitFor(()=>handled,3000),"menu opens editor");
        }
        if(failure!=null) throw new InvalidOperationException("Account interaction failed",failure);
    }
    static Button PickRemoval(AccountDialog dialog,ListBox list,string name)
    {
        Button confirm=null;
        foreach(Control c in dialog.Controls) if(c is Button && c.Text=="确认删除") confirm=(Button)c;
        Verify(confirm!=null && !confirm.Enabled && list.SelectedIndex<0 && dialog.AcceptButton==null,"no implicit deletion");
        for(int i=0;i<list.Items.Count;i++)
        {
            var item=list.Items[i].ToString();
            Verify(!item.Contains("主账号") && !item.Contains("日常"),"primary never removable");
            if(item==name || item.StartsWith(name+"  ·")) list.SelectedIndex=i;
        }
        bool named=false;
        foreach(Control c in dialog.Controls) if(c is Label && c.Text.Contains("“"+name+"”")) named=true;
        Verify(list.SelectedIndex>=0 && confirm.Enabled && named,"named deletion confirmation");
        return confirm;
    }
    static void RemovalTests()
    {
        var book=new AccountBook(Path.Combine(Application.StartupPath,"测试","菜单移除",Guid.NewGuid().ToString("N")));
        var primary=book.Rename(book.ReadPrimary(),"日常");
        var a=book.Add("工作");
        var old=book.Add("个人");
        var b=book.Rename(old,"旧账号");
        Directory.CreateDirectory(b.Browser); // Legacy browser data must survive removal.
        foreach(var invalid in new[]{primary,old,new AccountSlot(a.Name,book.Root)})
        {
            bool refused=false;
            try{book.RemoveFromMenu(invalid);}catch(ArgumentException){refused=true;}
            Verify(refused && book.Read().Count==3,"reject primary, stale or unknown removal");
        }
        var pet=new PetWindow{Pid=771,Scale=1.5f,Host=new Rectangle(480,320,420,540)};
        int launches=0;
        bool delayed=false;
        using(var signal=new EventWaitHandle(false,EventResetMode.AutoReset))
        using(var hold=new ManualResetEvent(false))
        using(var pending=new ManualResetEvent(false))
        using(var meter=new PetMeter(signal,()=>pet,oldPet=>true,delegate(string exe,string home){
            if(delayed && home==a.Home){pending.Set();hold.WaitOne(6000);}
            return new QuotaSnapshot{Five=home==null?93:11,Week=66};
        },()=>true,book,s=>{launches++;}))
        {
            Verify(WaitFor(()=>meter.ShownQuota!=null,2200),"balance ready for removal");
            var initial=meter.ShownQuota;
            ManageViaMenu(meter,true,delegate(AccountDialog d,ListBox list){
                Verify(list.Items.Count==2,"only secondary entries");
                PickRemoval(d,list,b.Name);
                d.CancelButton.PerformClick();
            });
            using(var other=new Form())
                ManageViaMenu(meter,true,delegate(AccountDialog d,ListBox list){
                    PickRemoval(d,list,b.Name);other.Show();other.Activate();Application.DoEvents();
                });
            Verify(book.Read().Count==3 && launches==0,"cancel and focus loss leave menu intact");
            ManageViaMenu(meter,true,delegate(AccountDialog d,ListBox list){
                var button=PickRemoval(d,list,b.Name);
                using(var shot=new Bitmap(d.Width,d.Height))
                {
                    d.DrawToBitmap(shot,new Rectangle(0,0,d.Width,d.Height));
                    shot.Save("remove-dialog.png",ImageFormat.Png);
                }
                button.PerformClick();
            });
            Verify(launches==0 && meter.SelectedName=="日常" && meter.ShownQuota==initial,"inactive removal leaves current meter alone");
            var after=new AccountBook(book.Root).Read();
            Verify(after.Count==2 && after[1].Home==a.Home && File.Exists(Path.Combine(b.DirectoryPath,"removed-label.txt"))
                && Directory.Exists(b.Browser) && Directory.Exists(b.Home),"persist removal and retain client folders");
            delayed=true;
            meter.SelectAccount(a);
            Verify(WaitFor(()=>pending.WaitOne(0),3500),"removed account has live quota request");
            ManageViaMenu(meter,true,delegate(AccountDialog d,ListBox list){
                Verify(list.Items.Count==1,"inactive account removed from selection");
                PickRemoval(d,list,a.Name).PerformClick();
            });
            Verify(meter.SelectedName=="日常" && launches==1 && WaitFor(()=>meter.ShownQuota!=null && meter.ShownQuota.Five==93,2200),
                "active removal restores renamed primary before stale response, no window launched");
            hold.Set();
            WaitFor(()=>false,300);
            var menu=meter.PrepareAccounts();
            Verify(meter.ShownQuota.Five==93 && menu.Items.Count==8 && !menu.Items[7].Enabled && book.Read().Count==1,"late result ignored, removal disabled");
            var next=book.Add(b.Name);
            Verify(next.Home!=b.Home && book.Read().Count==2,"same label can be registered afresh without touching retained folders");
        }
        Console.WriteLine("Menu removal OK: explicit choice, cancel, active and inactive, stale reply, preserved data, restart, re-add");
    }
    static void RenameTests()
    {
        var book=new AccountBook(Path.Combine(Application.StartupPath,"测试","账号改名"));
        if(book.ReadPrimary().Name!="主账号") book.Rename(book.ReadPrimary(),"主账号");
        var other=book.Read().Find(s=>s.Home!=null)??book.Add("工作");
        if(other.Name!="工作") other=book.Rename(other,"工作");
        var pet=new PetWindow{Pid=601,Scale=1.5f,Host=new Rectangle(580,380,420,540)};
        int launches=0;
        Func<string,string,QuotaSnapshot> read=(exe,home)=>new QuotaSnapshot{Five=home==null?92:36,Week=55};
        using(var signal=new EventWaitHandle(false,EventResetMode.AutoReset))
        {
            using(var meter=new PetMeter(signal,()=>pet,old=>true,read,()=>true,book,s=>{launches++;}))
            {
                Verify(WaitFor(()=>meter.ShownQuota!=null,2500),"meter ready before renames");
                var balance=meter.ShownQuota;
                RenameViaMenu(meter,delegate(AccountDialog d,ListBox list,TextBox input){
                    Verify(list.Items.Count==2 && list.SelectedIndex==0,"choose any saved profile");
                    using(var shot=new Bitmap(d.Width,d.Height))
                    {
                        d.DrawToBitmap(shot,new Rectangle(0,0,d.Width,d.Height));
                        shot.Save("rename-dialog.png",ImageFormat.Png);
                    }
                    list.SelectedIndex=1;
                    Verify(input.Text=="工作","selecting another profile prefills its own name");
                    foreach(string bad in new[]{" ","../","主账号"})
                    {
                        input.Text=bad;
                        d.AcceptButton.PerformClick();
                        Verify(d.DialogResult==DialogResult.None && d.SavedSlot==null && book.Read()[1].Name=="工作","invalid rename not committed");
                    }
                    input.Text=" Team ";
                    d.AcceptButton.PerformClick();
                });
                var saved=book.Read()[1];
                Verify(saved.Home==other.Home && saved.Browser==other.Browser && saved.Name=="Team","rename keeps both profile directories");
                Verify(launches==0 && meter.ShownQuota==balance && meter.SelectedName=="主账号","inactive rename does not select it");
                bool blocked=false;
                try{book.Rename(other,"过期名称");}catch(ArgumentException){blocked=true;}
                Verify(blocked && book.Read()[1].Name=="Team","stale rename refused");
                RenameViaMenu(meter,delegate(AccountDialog d,ListBox list,TextBox input){
                    input.Text="team";d.AcceptButton.PerformClick();
                    Verify(d.DialogResult==DialogResult.None && d.SavedSlot==null,"collision ignoring case");
                    input.Text="日常";d.AcceptButton.PerformClick();
                });
                Verify(meter.SelectedName=="日常" && meter.ShownQuota==balance && launches==0,"primary rename retains balance and session");
                Verify(((ToolStripMenuItem)meter.PrepareAccounts().Items[1]).Checked && FindRow(meter.PrepareAccounts(),"日常").Slot.Home==null,"renamed primary menu");
                foreach(string bad in new[]{"主账号","日常","team"})
                {
                    blocked=false;
                    try{book.Add(bad);}catch(ArgumentException){blocked=true;}
                    Verify(blocked && book.Read().Count==2,"add respects reserved and renamed labels");
                }
                meter.SelectAccount(saved);
                Verify(WaitFor(()=>meter.ShownQuota!=null && meter.ShownQuota.Five==36,3100),"renamed account keeps quota association");
                balance=meter.ShownQuota;
                RenameViaMenu(meter,delegate(AccountDialog d,ListBox list,TextBox input){
                    input.Text="工作项目";d.AcceptButton.PerformClick();
                });
                Verify(meter.SelectedName=="工作项目" && meter.ShownQuota==balance && launches==1,"current secondary renamed with no extra launch");
                RenameViaMenu(meter,delegate(AccountDialog d,ListBox list,TextBox input){
                    input.Text="放弃修改";d.CancelButton.PerformClick();
                });
                Verify(book.Read()[1].Name=="工作项目" && meter.SelectedName=="工作项目" && launches==1,"cancel does not save");
            }
            var reopened=new AccountBook(book.Root);
            using(var meter=new PetMeter(signal,()=>pet,old=>true,read,()=>true,reopened,s=>{launches++;}))
            {
                var menu=meter.PrepareAccounts();
                Verify(meter.SelectedName=="日常" && FindRow(menu,"工作项目").Slot.Home==other.Home && menu.Items.Count==9,"renamed labels survive restart");
                Verify(reopened.Rename(reopened.ReadPrimary(),"主账号").Name=="主账号","restore primary default");
                Verify(reopened.Rename(reopened.Read()[1],"工作").Home==other.Home,"restore secondary label");
            }
        }
        Console.WriteLine("Rename menu OK: current, inactive, primary, cancel, invalid, duplicate, stale, persistence and quota identity");
    }
    static BalanceRow FindRow(ContextMenuStrip menu,string name)
    {
        foreach(ToolStripItem i in menu.Items)
            if(i.Text==name && i is BalanceRow) return (BalanceRow)i;
        throw new InvalidOperationException("Missing test row: "+name);
    }
    static void CaptureMenu(ContextMenuStrip menu,string path)
    {
        using(var b=new Bitmap(menu.Width,menu.Height))
        {
            menu.DrawToBitmap(b,new Rectangle(Point.Empty,b.Size));
            b.Save(path,ImageFormat.Png);
        }
    }
    static void ResetTests()
    {
        var now=new DateTime(2026,12,17,23,55,20);
        Verify(ResetPanel.Stamp(now.AddMinutes(3),now,true)=="今天 12/17 23:58:20","local reset time includes seconds");
        Verify(ResetPanel.Stamp(now.AddMinutes(10),now,true)=="明天 12/18 00:05:20","cross-midnight reset");
        Verify(ResetPanel.Stamp(now.AddDays(6),now,true)=="12/23 23:55:20","weekly reset date");
        Verify(ResetPanel.Stamp(now.AddDays(16),now,true)=="2027/01/02 23:55:20","year boundary");
        Verify(ResetPanel.Soon(now.AddHours(1),now) && !ResetPanel.Soon(now.AddHours(1).AddSeconds(1),now)
            && !ResetPanel.Soon(null,now) && !ResetPanel.Soon(now,now),"one-hour boundary excludes past and unknown");
        Verify(ResetPanel.Remaining(now.AddSeconds(20),now)=="剩 20 秒" &&
            ResetPanel.Remaining(now.AddMinutes(-5),now)=="待更新" && ResetPanel.Stamp(null,now,true)=="暂无时间","seconds, expired and missing");
        using(var row=new BalanceRow(AccountSlot.Primary,1f,true))
        {
            var normal=DateTime.Now;
            row.Set(new QuotaSnapshot{Five=0,Week=55,FiveReset=normal.AddMinutes(5),WeekReset=normal.AddMinutes(90)},false);
            Verify(row.FiveSoon && !row.WeekSoon && !row.ResetDue(normal.AddMinutes(5)) &&
                row.ResetDue(normal.AddMinutes(5).AddSeconds(2)),"two second grace before selective reload");
            row.RefreshSoon(normal.AddMinutes(35));
            Verify(row.WeekSoon && !row.FiveSoon,"near reset indicators update across a deadline");
            row.Set(new QuotaSnapshot{Five=0,FiveReset=normal.AddMinutes(-1)},false);
            Verify(!row.ResetDue(normal.AddMinutes(1)),"a stale server timestamp cannot trigger a reload loop");
        }
    }
    static void Hover(ContextMenuStrip menu,ToolStripItem item,ResetPanel panel,string expected)
    {
        var rect=item.Bounds;
        Cursor.Position=menu.PointToScreen(new Point(rect.Left+32,rect.Top+rect.Height/2));
        Verify(WaitFor(()=>panel.AccessibleName.Contains(expected),1200),"hover on "+item.Text+" updates preview to "+expected+
            ", visible="+menu.Visible+", cursor in row="+rect.Contains(menu.PointToClient(Cursor.Position)));
    }
    static void MenuOverlay()
    {
        var book=new AccountBook(Path.Combine(Path.GetTempPath(),"Meter popup "+Guid.NewGuid().ToString("N")));
        var other=book.Add("工作");
        var pet=new PetWindow{Pid=722,Scale=1.5f,Host=new Rectangle(620,240,480,520)};
        var start=Cursor.Position;
        int requests=0;
        using(var signal=new EventWaitHandle(false,EventResetMode.AutoReset))
        using(var meter=new PetMeter(signal,()=>pet,old=>true,delegate(string app,string home){
            if(home==null) Interlocked.Increment(ref requests);
            return new QuotaSnapshot{Five=75,Week=25,FiveReset=DateTime.Now.AddMinutes(18),WeekReset=DateTime.Now.AddDays(2)};
        },()=>true,book))
        try
        {
            Cursor.Position=new Point(8,8);
            Verify(WaitFor(()=>meter.Visible && meter.ShownQuota!=null,2200),"attach before popup test");
            var compact=meter.Bounds;
            Cursor.Position=new Point(compact.Right-32,compact.Top+20);
            Verify(WaitFor(()=>meter.Height>compact.Height,1800),"expand by hovering over the switch header");
            var expanded=meter.Bounds;
            var menu=meter.OpenTestMenu(MouseButtons.Left);
            Verify(menu.Visible && menu.Bounds.IntersectsWith(expanded),"reproduce overlapping menu geometry");
            Verify(!meter.Visible,"expanded topmost card must disappear immediately when the menu opens");
            var panel=(ResetPanel)menu.Items[3];
            var row=FindRow(menu,other.Name);
            Verify(WaitFor(()=>menu.Visible && row.Snapshot!=null && !meter.Visible,1600),"rows load while the expanded card is hidden");
            Hover(menu,row,panel,"工作 · 重置时间");
            menu.Items[menu.Items.Count-4].PerformClick();
            Verify(WaitFor(()=>requests==2 && meter.ShownQuota!=null,1800),"quota refresh continues behind the menu");
            Verify(!WaitFor(()=>meter.Visible || !menu.Visible,520),"refresh and timer cannot raise the card over account rows");
            Cursor.Position=new Point(8,8);
            menu.Close();
            Verify(WaitFor(()=>meter.Visible && meter.Bounds==compact,1200),"close restores the compact card at its anchor");
            Cursor.Position=new Point(compact.Left+30,compact.Top+20);
            var options=meter.OpenTestMenu(MouseButtons.Right);
            Verify(options.Visible && !meter.Visible,"right-click menu also takes precedence");
            options.Items[1].PerformClick();
            Verify(WaitFor(()=>menu.Visible && !options.Visible,1200) && !meter.Visible,"right-click to account menu stays unobstructed");
            pet.Host.Offset(36,0);
            Verify(!WaitFor(()=>meter.Visible,360),"pet movement must not raise the card over a menu");
            Cursor.Position=new Point(8,8);
            menu.Close();
            Verify(WaitFor(()=>meter.Visible && meter.Size==compact.Size && meter.Left==compact.Left+36,1200),
                "dismissal tracks the current pet position without stale expansion");
            Verify(requests==2 && meter.ShownQuota.Five==75,"hiding a popup never drops cached data");
        }
        finally {Cursor.Position=start;}
        Console.WriteLine("Popup overlap, hover, refresh, right-click, moving pet and compact restore OK");
    }
    static void MenuTests(AccountBook book,AccountSlot a,AccountSlot b)
    {
        var now=DateTime.Now;
        var q=new QuotaSnapshot{Five=0,Week=100,FiveReset=now.AddSeconds(5)};
        Verify(AccountQuotas.Fresh(q,now,now.AddSeconds(4)) && !AccountQuotas.Fresh(q,now,now.AddSeconds(5)),"expire on reset");
        q.FiveReset=null;
        Verify(!AccountQuotas.Fresh(q,now,now.AddSeconds(60)) && !AccountQuotas.Fresh(q,now,now.AddSeconds(-1)),"expire on age or clock change");
        int mainCalls=0,aCalls=0,bCalls=0,launches=0;
        PetWindow pet=new PetWindow{Pid=718,Scale=1.5f,Host=new Rectangle(580,380,420,540)};
        using(var signal=new EventWaitHandle(false,EventResetMode.AutoReset))
        using(var hold=new ManualResetEvent(false))
        using(var meter=new PetMeter(signal,()=>pet,old=>true,delegate(string path,string home){
            if(home==null) {int n=Interlocked.Increment(ref mainCalls);return new QuotaSnapshot{Five=n==1?98:82,Week=52,FiveReset=now.AddHours(3),WeekReset=now.AddDays(4)};}
            if(home==a.Home) {
                int attempt=Interlocked.Increment(ref aCalls);
                hold.WaitOne(6000);
                if(attempt==2) throw new InvalidOperationException("offline");
                return new QuotaSnapshot{Five=0,Week=19,FiveReset=now.AddMinutes(12),WeekReset=now.AddDays(5).AddHours(3)};
            }
            if(home!=b.Home) throw new Exception("Unexpected profile");
            Interlocked.Increment(ref bCalls);return new QuotaSnapshot{Week=100,WeekReset=now.AddDays(2)};
        },()=>true,book,slot=>{launches++;}))
        {
            Verify(WaitFor(()=>meter.ShownQuota!=null,2200),"initial reading");
            var menu=meter.PrepareAccounts();
            Verify(aCalls==0 && bCalls==0,"no background login scanning");
            menu.Show(new Point(40,50));
            Verify(WaitFor(()=>aCalls==1 && FindRow(menu,b.Name).Snapshot!=null,2400),"slow account doesn't block others");
            Verify(FindRow(menu,a.Name).Loading && !FindRow(menu,b.Name).Snapshot.Five.HasValue && FindRow(menu,b.Name).Snapshot.Week==100,"partial and loading");
            Verify(FindRow(menu,"主账号").Snapshot.Five==98 && mainCalls==1,"reuse current balance");
            menu.Close();
            menu=meter.PrepareAccounts();
            menu.Show(new Point(50,64));
            hold.Set();
            Verify(WaitFor(()=>FindRow(menu,a.Name).Snapshot!=null,2500),"reopen while querying");
            Verify(aCalls==1 && bCalls==1 && mainCalls==1,"in-flight coalescing and fresh reuse");
            Verify(FindRow(menu,a.Name).Snapshot.Five==0 && FindRow(menu,a.Name).Snapshot.Week==19,"real zero and low quota");
            Verify(launches==0 && meter.SelectedName=="主账号","preview does not switch");
            var panel=(ResetPanel)menu.Items[4];
            var original=Cursor.Position;
            try
            {
                var work=FindRow(menu,a.Name);
                work.LoginHint="w***rk@example.test";
                Hover(menu,work,panel,"工作 · 重置时间");
                Verify(panel.AccessibleName.Contains(work.LoginHint) && panel.AccessibleName.Contains(now.AddMinutes(12).ToString("HH:mm:ss"))
                    && panel.AccessibleName.Contains(now.AddDays(5).AddHours(3).ToString("HH:mm:ss")),"hover includes masked address and both deadlines");
                CaptureMenu(menu,"menu-hover.png");
                Hover(menu,FindRow(menu,b.Name),panel,"个人 · 重置时间");
                Verify(panel.AccessibleName.Contains("暂无时间") && !panel.AccessibleName.Contains(work.LoginHint),"no previous time or account hint on a partial result");
                Hover(menu,menu.Items[1],panel,"主账号 · 重置时间");
                Verify(panel.AccessibleName.Contains("当前账号") && !panel.AccessibleName.Contains("切换会重启"),"current login action hint retained");
                Hover(menu,menu.Items[0],panel,"最早重置");
                Verify(panel.AccessibleName.Contains("5 小时 工作") && panel.AccessibleName.Contains("7 天 个人")
                    && work.FiveSoon && !work.WeekSoon,"independent earliest reset for each bucket");
                Verify(menu.Visible && launches==0 && aCalls==1 && bCalls==1 && mainCalls==1,"hover never launches or queries again");
                CaptureMenu(menu,"menu-preview.png");
            }
            finally {Cursor.Position=original;}
            Console.WriteLine("Menu "+menu.Size+" row "+menu.Items[1].Bounds+" header "+menu.Items[0].Bounds);
            Verify(menu.Width>=480 && menu.Height>=200,"unclipped 150% menu");
            menu.Items[6].PerformClick();
            Verify(WaitFor(()=>FindRow(menu,a.Name).Failed && FindRow(menu,b.Name).Snapshot!=null,2500),"failed account marked individually");
            Verify(aCalls==2 && bCalls==2 && mainCalls==2 && FindRow(menu,a.Name).Snapshot==null,"force refresh without stale quota");
            Verify(menu.Visible && launches==0 && meter.SelectedName=="主账号","refresh keeps menu open without account change");
            Verify(WaitFor(()=>meter.ShownQuota.Five==82,1000) && FindRow(menu,"主账号").Snapshot.Five==82 && mainCalls==2,"menu and meter share forced reading");
            panel.Preview(FindRow(menu,a.Name));
            Verify(panel.AccessibleName.Contains("暂不可用") && !panel.AccessibleName.Contains("剩 "),"failed refresh never displays outdated resets");
            CaptureMenu(menu,"menu-offline.png");
            panel.Preview(null);
            menu.Close();
            menu=meter.PrepareAccounts();
            menu.Show(new Point(40,50));
            Verify(WaitFor(()=>FindRow(menu,a.Name).Snapshot!=null,2500) && aCalls==3 && mainCalls==2 && bCalls==2,"recover missing row without re-reading fresh rows");
            menu.Close();
            pet.Scale=1f;
            menu=meter.PrepareAccounts();
            menu.Show(new Point(40,50));
            Application.DoEvents();
            var compact=(ResetPanel)menu.Items[4];
            compact.Preview(FindRow(menu,a.Name));
            CaptureMenu(menu,"menu-hover-100.png");
            compact.Preview(null);
            CaptureMenu(menu,"menu-100.png");
            FindRow(menu,b.Name).PerformClick();
            Verify(!menu.Visible && meter.SelectedName==b.Name && launches==1,"choosing a row closes the menu and switches once");
        }
        Console.WriteLine("Menu quota isolation, cache, rapid reopen, async loading and failure recovery OK");
    }
    static void SwitchingUi()
    {
        string root=Path.Combine(Path.GetTempPath(),"Meter UI "+Guid.NewGuid().ToString("N"));
        string dir=Directory.CreateDirectory(Path.Combine(root,"shared")).FullName;
        var book=new AccountBook(Path.Combine(root,"profiles"));
        var other=book.Add("工作");
        var primary=book.ReadPrimary();
        string auth=Path.Combine(dir,"auth.json");
        File.WriteAllBytes(auth,new byte[1]);
        File.WriteAllBytes(Path.Combine(other.Home,"auth.json"),new byte[2]);
        var sessions=new SharedLogins(book,dir,(app,path)=>
            new string(new FileInfo(Path.Combine(path,"auth.json")).Length==1?'A':'B',64));
        var pet=new PetWindow{Pid=543,Scale=1.2f,Host=new Rectangle(675,260,480,540)};
        string thread=Guid.NewGuid().ToString("D");
        int launches=0,closes=0,focus=0;
        bool visible=true;
        using(var signal=new EventWaitHandle(false,EventResetMode.AutoReset))
        using(var gate=new ManualResetEvent(false))
        {
            var controls=new DesktopActions{
                Available=()=>true,Running=()=>visible,SharedWindow=()=>visible,Route=path=>path==dir?thread:null,
                Launch=id=>{if(id!=thread) throw new Exception("Invalid route");Interlocked.Increment(ref launches);},
                Focus=()=>{Interlocked.Increment(ref focus);return true;},
                Close=()=>{Interlocked.Increment(ref closes);gate.WaitOne(4500);visible=false;},
                Cleanup=()=>{throw new Exception("Do not run passive shutdown inside a switch");}};
            using(var meter=new PetMeter(signal,()=>visible?pet:null,old=>visible,
                (app,path)=>new QuotaSnapshot{Five=path==null?88:35,Week=66},()=>visible,book,null,sessions,controls))
            {
                Verify(WaitFor(()=>meter.ShownQuota!=null && meter.ShownQuota.Five==88,3500),"match active before querying quota");
                meter.SelectAccount(other);
                meter.SelectAccount(primary);
                Verify(WaitFor(()=>closes==1,3000) && launches==0 && meter.ShownQuota==null,"pending switch clears stale values and blocks extra clicks");
                gate.Set();
                Verify(WaitFor(()=>Interlocked.CompareExchange(ref launches,0,0)==1,3000),"UI switch passes the saved route and launches once");
                Verify(meter.SelectedName==primary.Name && meter.ShownQuota==null,"launch request alone cannot confirm the new selection");
                meter.SelectAccount(other);
                visible=true;
                WaitFor(()=>false,150);
                visible=false;
                WaitFor(()=>false,350);
                Verify(closes==1 && launches==1 && focus==0 && meter.SelectedName==primary.Name && meter.ShownQuota==null,
                    "a transient window cannot confirm the switch or admit another click");
                visible=true;
                Verify(WaitFor(()=>meter.SelectedName=="工作" && meter.ShownQuota!=null && meter.ShownQuota.Five==35,3600),
                    "new UI quota follows the selected identity after window confirmation");
                meter.SelectAccount(other);
                Verify(WaitFor(()=>focus==1 && meter.ShownQuota!=null,3000) && closes==1 && launches==1,"current account only focuses");
                File.Move(auth,Path.Combine(root,"signed-out"));
                Verify(WaitFor(()=>meter.ShownQuota==null && !((BalanceRow)meter.PrepareAccounts().Items[1]).Checked,3200),"manual logout clears the checked identity");
                File.WriteAllBytes(auth,new byte[1]);
                Verify(WaitFor(()=>meter.ShownQuota!=null && meter.ShownQuota.Five==88 && meter.SelectedName=="主账号",3400),
                    "detect re-login to another previously bound identity without opening a window");
                Verify(closes==1 && launches==1,"re-login never opens another desktop");
            }
        }
        Console.WriteLine("Real UI loop with isolated storage: sign-in, switch, double-click, route, manual login change OK");
    }

    static void ShutdownWithHost(bool petRemains)
    {
        // Use a real WinForms message pump and the production shutdown path.
        var clock=Stopwatch.StartNew();
        bool expired=false;
        int queries=0,closed=0;
        string root=Path.Combine(Path.GetTempPath(),"Meter 关闭 "+Guid.NewGuid().ToString("N"));
        var book=new AccountBook(Path.Combine(root,"profiles"));
        var shared=Directory.CreateDirectory(Path.Combine(root,"shared")).FullName;
        File.WriteAllBytes(Path.Combine(shared,"auth.json"),new byte[1]);
        var sessions=new SharedLogins(book,shared,(exe,home)=>new string('A',64));
        var desktop=new DesktopActions{
            Cleanup=delegate{Interlocked.Increment(ref closed);return true;},
            Close=delegate{throw new Exception("Automatic shutdown must not close a visible desktop");}};
        var pet=new PetWindow {Pid=987,Scale=1.0f,Host=new Rectangle(440,300,410,520)};
        using(var signal=new EventWaitHandle(false,EventResetMode.AutoReset))
        using(var guard=new System.Windows.Forms.Timer())
        using(var window=new PetMeter(signal,()=>petRemains || clock.ElapsedMilliseconds<550?pet:null,
            old=>petRemains || clock.ElapsedMilliseconds<550,delegate(string path,string home){
                Interlocked.Increment(ref queries);return QuotaReader.Parse(payload);
            },()=>clock.ElapsedMilliseconds<550,book,null,sessions,desktop))
        {
            guard.Interval=12500;
            guard.Tick+=delegate{expired=true;Application.ExitThread();};
            guard.Start();
            Application.Run();
            Verify(!expired && clock.ElapsedMilliseconds>=5500 && queries==1 && !window.Visible,
                "message loop exits without a resident meter when desktop closes");
            Verify(closed==1,"production shutdown calls background cleanup once");
        }
        Console.WriteLine("UI shutdown OK after simulated desktop exit, pet retained="+petRemains+", elapsed "+clock.ElapsedMilliseconds+" ms");
    }
    static void Render()
    {
        var now=new DateTime(2026,12,15,15,0,0);
        var data=QuotaReader.Parse(payload);
        data.FiveReset=now.AddHours(4).AddMinutes(59);
        data.WeekReset=now.AddDays(4).AddHours(8).AddMinutes(55);
        Verify(MeterArt.Until(data.FiveReset,now)=="4时59分" && MeterArt.Until(now,now)=="待更新","countdown");
        using(var icon=MeterArt.TrayIcon())
        using(var file=File.Create("PetMeter.ico")) icon.Save(file);
        using(var sheet=new Bitmap(1000,800))
        using(var g=Graphics.FromImage(sheet))
        {
            g.Clear(Color.FromArgb(240,243,247));
            for(int i=0;i<3;i++)
            {
                var d=i==0 ? data : (i==1 ? new QuotaSnapshot {Five=16,Week=8,FiveReset=now.AddMinutes(7),WeekReset=now.AddHours(18)}:null);
                using(var b=MeterArt.Draw(1.5f,false,false,d,now,"",i==2,false)) g.DrawImageUnscaled(b,18+i*327,12);
                using(var b=MeterArt.Draw(1.5f,true,i==1,d,now,i==2?"请检查登录或网络 · 双击重试":"15:00 更新 · 双击刷新",i==2,false,i==1?"工作专用第二账号":"主账号"))
                {
                    g.DrawImageUnscaled(b,18+i*327,170);
                    Verify(b.GetPixel(0,0).A==0 && b.GetPixel(120,50).A>=200,"real alpha");
                }
            }
            using(var b=MeterArt.Draw(1,true,false,new QuotaSnapshot{Five=100,Week=0},now,"15:00 更新 · 双击刷新",false,false)) g.DrawImageUnscaled(b,17,470);
            using(var b=MeterArt.Draw(1.25f,true,false,data,now,"15:00 更新 · 双击刷新",false,false)) g.DrawImageUnscaled(b,260,470);
            using(var b=MeterArt.Draw(1.5f,true,false,new QuotaSnapshot {Week=71},now,"15:00 的读数 · 双击重试",true,false)) g.DrawImageUnscaled(b,595,470);
            sheet.Save("preview.png",ImageFormat.Png);
        }
        using(var form=new Trial())
        using(var b=MeterArt.Draw(1.5f,false,false,data,now,"",false,false))
        {
            form.Place(b,new Point(72,96));
            Application.DoEvents();
            Verify(form.Visible && form.Width==b.Width && form.Location==new Point(72,96),"layered draw");
            using(var expanded=MeterArt.Draw(1.5f,true,false,data,now,"",false,false))
            {
                var next=new Point(199,174);
                form.Place(expanded,next);
                Application.DoEvents();
                Verify(form.Size==expanded.Size && form.Location==next && form.PointToScreen(Point.Empty)==next,"simultaneous redraw and move");
            }
            form.Hide();
            Verify(!form.Visible,"hide when missing");
            form.Place(b,new Point(140,186));
            Application.DoEvents();
            Verify(form.Visible && form.Location==new Point(140,186),"reshow in new location");
        }
        Console.WriteLine("Alpha, rendering and native window show/hide/restore OK");
    }
    // Optional live check. Report counts only. No launch, switches, closes,
    // account mutations, quota or model requests. Not run by -Test.
    static void CheckWindows()
    {
        var clients=DesktopLifecycle.Snapshot();
        var windows=DesktopLifecycle.Inspect(clients);
        Console.WriteLine("Desktop groups={0}, main windows={1}, prompt={2}, startup alias={3}, shared window={4}, pets={5}",
            clients.FindAll(c=>c.Root).Count,windows.Main.Count,windows.Prompt,File.Exists(AccountLauncher.Alias),
            DesktopLifecycle.CanReuseSharedWindow(),windows.Pets.Count);
    }
    static int CheckDesktop()
    {
        CheckWindows();
        Console.WriteLine("Local route={0}",ThreadRoute.Read(SharedLogins.DefaultHome)!=null);
        var book=new AccountBook(AccountBook.AppRoot);
        var keys=new System.Collections.Generic.HashSet<string>();
        int total=0,missing=0,errors=0,verified=0;
        bool current=false;
        var selected=new SharedLogins(book,SharedLogins.DefaultHome,QuotaReader.Identify).Last();
        foreach(var slot in book.Read())
        {
            total++;
            string dir=slot.Id==selected.Id?SharedLogins.DefaultHome:slot.Home??Path.Combine(book.Root,"primary","codex");
            if(!File.Exists(Path.Combine(dir,"auth.json"))){missing++;continue;}
            try
            {
                string key=QuotaReader.Identify(null,dir);
                keys.Add(key);
                if(slot.Id==selected.Id) current=true;
                string f=Path.Combine(book.Root,slot.Id,"identity.sha256");
                if(File.Exists(f) && File.ReadAllText(f)==key) verified++;
            }
            catch(InvalidOperationException e){errors++;Console.WriteLine("Cannot verify login: "+e.Message);}
        }
        Console.WriteLine("Accounts={0}, unique identities={1}, missing={2}, errors={3}, current resolved={4}, verified bindings={5}",
            total,keys.Count,missing,errors,current,verified);
        return errors==0?0:2;
    }
    [STAThread]
    public static int Main(string[] args)
    {
        if(args.Length>0 && args[0]=="app-server") return FakeCli();
        try
        {
            Layer.SetProcessDpiAwarenessContext(new IntPtr(-4));
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            if(args.Length==1 && args[0]=="--check-desktop") return CheckDesktop();
            if(args.Length==1 && args[0]=="--windows-only"){CheckWindows();return 0;}
            if(args.Length==1 && args[0]=="--menu-overlay"){MenuOverlay();return 0;}
            if(args.Length==1 && args[0]=="--single")
            {
                LifecycleChecks.Run(Verify);
                SingleDesktopChecks.Run(Verify);
                WorkChecks.Run(Verify);
                Console.WriteLine("PASS single: "+passes);
                return 0;
            }
            ResetTests();
            ReadTests();
            StartupTests();
            LifecycleChecks.Run(Verify);
            SingleDesktopChecks.Run(Verify);
            WorkChecks.Run(Verify);
            RouteChecks.Run(Verify);
            LoginChecks.Run(Verify);
            SwitchingUi();
            Geometry();
            Render();
            Reconnect();
            MenuOverlay();
            AccountTests();
            RenameTests();
            RemovalTests();
            ShutdownWithHost(false);
            ShutdownWithHost(true);
            Console.WriteLine("PASS: "+passes);
            return 0;
        }
        catch (Exception ex) {Console.Error.WriteLine(ex.ToString()); return 1;}
    }
}
