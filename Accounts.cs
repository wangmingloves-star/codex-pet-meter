using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Forms;

// A slot has a stable ID. Home is its parked login location, never a task store.
internal sealed class AccountSlot
{
    internal static readonly AccountSlot Primary = new AccountSlot("主账号",null);
    internal readonly string Name,DirectoryPath;
    internal string Id {get{return DirectoryPath==null?"primary":Path.GetFileName(DirectoryPath);}}
    internal string Home { get {return DirectoryPath==null ? null : Path.Combine(DirectoryPath,"codex");} }
    internal string Browser { get {return DirectoryPath==null ? null : Path.Combine(DirectoryPath,"web");} }
    internal AccountSlot(string name,string path) {Name=name;DirectoryPath=path;}
}

internal sealed class AccountBook
{
    internal readonly string Root;
    internal static string AppRoot {get{return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"CodexPetMeter","profiles");}}
    internal AccountBook(string root){Root=root;}
    internal static void LocalFolder(string path)
    {
        if(!Directory.Exists(path)) Directory.CreateDirectory(path);
        if((File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0)
            throw new IOException("账号目录是链接，请检查后再试。");
    }
    internal static bool LabelOk(string name)
    {
        return name!=null && Regex.IsMatch(name,@"\A[\p{L}\p{Nd} _-]{1,8}\z") && name.Trim().Length!=0;
    }
    string PrimaryLabel {get{return Path.Combine(Root,"primary-label.txt");}}
    static string ReadName(string file)
    {
        if((File.GetAttributes(file)&FileAttributes.ReparsePoint)!=0 || new FileInfo(file).Length>96)
            throw new IOException("账号名称文件异常。");
        string name=File.ReadAllText(file,Encoding.UTF8).Trim();
        if(!LabelOk(name)) throw new IOException("账号名称不合法。");
        return name;
    }
    internal AccountSlot ReadPrimary()
    {
        if(!Directory.Exists(Root)) return AccountSlot.Primary;
        LocalFolder(Root);
        return File.Exists(PrimaryLabel) ? new AccountSlot(ReadName(PrimaryLabel),null) : AccountSlot.Primary;
    }
    internal List<AccountSlot> Read()
    {
        var result=new List<AccountSlot>{ReadPrimary()};
        if(!Directory.Exists(Root)) return result;
        foreach(string path in Directory.GetDirectories(Root))
        {
            Guid id;
            if(!Guid.TryParseExact(Path.GetFileName(path),"N",out id)) continue;
            LocalFolder(path);
            string f=Path.Combine(path,"label.txt");
            if(!File.Exists(f)) continue;
            result.Add(new AccountSlot(ReadName(f),path));
        }
        result.Sort(delegate(AccountSlot a, AccountSlot b){
            if(a==b) return 0;
            if(a.Home==null) return -1;
            if(b.Home==null) return 1;
            return StringComparer.CurrentCultureIgnoreCase.Compare(a.Name,b.Name);
        });
        return result;
    }
    static string Validate(string label,List<AccountSlot> slots,AccountSlot editing)
    {
        label=(label??"").Trim();
        if(!LabelOk(label)) throw new ArgumentException("名称限 1 到 8 个字，可用中文、字母或数字。");
        if(label==AccountSlot.Primary.Name && (editing==null || editing.Home!=null))
            throw new ArgumentException("“主账号”是首个账号的保留名称，请换一个。");
        foreach(var slot in slots)
            if(slot!=editing && StringComparer.OrdinalIgnoreCase.Equals(slot.Name,label))
                throw new ArgumentException("这个名称已经用过，请换一个。");
        return label;
    }
    internal AccountSlot Rename(AccountSlot original,string label)
    {
        var slots=Read();
        var current=slots.Find(s=>s.DirectoryPath==original.DirectoryPath);
        if(current==null || current.Name!=original.Name)
            throw new ArgumentException("账号列表已变化，请重新打开修改窗口。");
        label=Validate(label,slots,current);
        if(current.Name==label) return current;

        // Replace only the display label. Never move the profile or its login data.
        LocalFolder(Root);
        string dest=current.Home==null?PrimaryLabel:Path.Combine(current.DirectoryPath,"label.txt");
        string temp=Path.Combine(Path.GetDirectoryName(dest),Path.GetRandomFileName());
        using(var stream=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None))
        using(var writer=new StreamWriter(stream,new UTF8Encoding(false))) writer.Write(label);
        if(File.Exists(dest)) File.Replace(temp,dest,null);
        else File.Move(temp,dest);
        return new AccountSlot(label,current.DirectoryPath);
    }
    internal AccountSlot RemoveFromMenu(AccountSlot original)
    {
        if(original==null || original.Home==null) throw new ArgumentException("主账号不能删除。");
        var slots=Read();
        var current=slots.Find(s=>s.DirectoryPath==original.DirectoryPath);
        if(current==null || current.Name!=original.Name)
            throw new ArgumentException("账号列表已变化，请重新打开删除窗口。");
        // Only label.txt registers a slot in the menu. Keep the client folders intact.
        string path=current.DirectoryPath;
        File.Move(Path.Combine(path,"label.txt"),Path.Combine(path,"removed-label.txt"));
        return slots[0];
    }
    internal AccountSlot Add(string label)
    {
        label=Validate(label,Read(),null);
        LocalFolder(Root);
        string path=Path.Combine(Root,Guid.NewGuid().ToString("N"));
        if(Directory.Exists(path)) throw new IOException("账号目录已存在。");
        LocalFolder(path);
        var account=new AccountSlot(label,path);
        LocalFolder(account.Home);
        File.WriteAllText(Path.Combine(path,"label.txt"),label,new UTF8Encoding(false));
        return account;
    }
}

internal static class AccountLauncher
{
    internal static string Alias {get{return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Microsoft","WindowsApps","chatgpt-desktop.exe");}}
    internal static ProcessStartInfo Build(string threadId)
    {
        var start=new ProcessStartInfo(Alias){
            UseShellExecute=false,
            WorkingDirectory=Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)
        };
        var keys=new List<string>();
        foreach(string key in start.EnvironmentVariables.Keys)
            if(key.StartsWith("ELECTRON_",StringComparison.OrdinalIgnoreCase) ||
               key.StartsWith("CODEX_",StringComparison.OrdinalIgnoreCase)) keys.Add(key);
        foreach(string key in keys) start.EnvironmentVariables.Remove(key);
        start.EnvironmentVariables.Remove("OPENAI_API_KEY");
        Guid thread;
        if(Guid.TryParseExact(threadId,"D",out thread) && thread!=Guid.Empty)
            start.Arguments="--single-argument \"codex://threads/"+thread.ToString("D")+"\"";
        return start;
    }
    internal static void Open(string threadId)
    {
        var start=Build(threadId);
        try
        {
            using(var p=Process.Start(start))
                if(p==null) throw new InvalidOperationException("没有打开窗口，请检查 ChatGPT 桌面版。");
        }
        catch(Win32Exception e)
        {
            throw new InvalidOperationException("无法打开窗口。请检查 Windows 的应用执行别名 chatgpt-desktop.exe 是否开启。错误码 "+e.NativeErrorCode+"。");
        }
    }
}

internal sealed class AccountDialog : Form
{
    readonly TextBox label=new TextBox();
    readonly Label notice=new Label();
    readonly AccountBook book;
    readonly System.Windows.Forms.Timer outside=new System.Windows.Forms.Timer{Interval=40};
    readonly float scale;
    internal AccountSlot SavedSlot;
    internal AccountSlot PrimaryAfterRemoval;
    void CancelOutside()
    {
        if(Modal && Visible && DialogResult==DialogResult.None && SavedSlot==null)
            DialogResult=DialogResult.Cancel;
    }
    protected override void Dispose(bool disposing)
    {
        if(disposing) outside.Dispose();
        base.Dispose(disposing);
    }
    int Px(int n){return (int)Math.Round(n*scale);}
    void Place(Control c,int x,int y,int w,int h){c.Bounds=new Rectangle(Px(x),Px(y),Px(w),Px(h));Controls.Add(c);}
    internal AccountDialog(AccountBook storage,AccountSlot selected=null,bool remove=false,bool protectCurrent=false,Func<AccountSlot,string> hint=null)
    {
        book=storage;
        bool manage=selected!=null;
        bool rename=manage && !remove;
        var slots=manage?book.Read():null;
        if(remove) slots=slots.FindAll(s=>s.Home!=null);
        AccountSlot editing=null;
        Text=remove?"删除账号":rename?"修改账号名称":"添加账号";
        BackColor=Color.FromArgb(248,250,252);
        ForeColor=Color.FromArgb(28,40,58);
        FormBorderStyle=FormBorderStyle.FixedDialog;
        StartPosition=FormStartPosition.CenterScreen;
        AutoScaleMode=AutoScaleMode.None;
        MaximizeBox=MinimizeBox=false;
        Font=new Font("Microsoft YaHei UI",10);
        Icon=MeterArt.TrayIcon();
        using(var g=CreateGraphics()) scale=g.DpiX/96f;
        int height=manage?356:316;
        ClientSize=new Size(Px(418),Px(height));
        Place(new Label{Text=remove?"从切换菜单删除账号":rename?"选择要改名的账号":"给新账号起个名字",Font=new Font("Microsoft YaHei UI",14,FontStyle.Bold)},23,18,380,36);
        var open=new Button{Text=remove?"确认删除":rename?"保存名称":"添加并切换",Enabled=!remove,
            BackColor=remove?Color.FromArgb(178,44,54):Color.FromArgb(21,102,95),ForeColor=Color.White,FlatStyle=FlatStyle.Flat};
        label.MaxLength=8;
        label.AccessibleName=rename?"新名称":"账号名称";
        if(manage)
        {
            Place(new Label{Text=remove?"请选择一个附加账号。主账号始终保留。":"只修改本机显示的名称，不影响登录和额度。"},24,58,375,28);
            var list=new ListBox{AccessibleName="选择账号",IntegralHeight=false,BorderStyle=BorderStyle.FixedSingle};
            Place(list,25,91,365,90);
            foreach(var slot in slots)
            {
                string primary=slot.Home==null && slot.Name!=AccountSlot.Primary.Name?"  ·  主账号":"";
                string active=slot.Home==selected.Home?"  ·  当前":"";
                string address=hint==null?"":hint(slot);
                list.Items.Add(slot.Name+primary+active+(address.Length==0?"":"  ·  "+address));
            }
            if(remove)
            {
                var question=new Label{ForeColor=Color.FromArgb(154,37,46),Font=new Font(Font,FontStyle.Bold)};
                Place(question,24,190,375,27);
                Place(new Label{Text="仅移除菜单项，保留本机登录资料和对话。不会注销官方账号，也不会关闭已打开的窗口。",ForeColor=Color.FromArgb(64,80,103)},24,220,375,48);
                list.SelectedIndexChanged+=delegate{
                    editing=list.SelectedIndex<0?null:slots[list.SelectedIndex];
                    question.Text=editing==null?"":"确认从列表删除“"+editing.Name+"”？";
                    bool active=editing!=null && editing.Id==selected.Id;
                    notice.Text=active?(protectCurrent?"请先切换到其他账号，再移除当前账号。":"删除后，浮窗将显示主账号的额度。"):"";
                    open.Enabled=editing!=null && !(protectCurrent && active);
                };
                list.SelectedIndex=-1;
                if(slots.Count==0) notice.Text="暂无可删除的附加账号。";
            }
            else
            {
                list.SelectedIndexChanged+=delegate{
                    editing=list.SelectedIndex<0?null:slots[list.SelectedIndex];
                    label.Text=editing==null?"":editing.Name;
                    notice.Text="";
                    label.SelectAll();
                };
                list.SelectedIndex=slots.FindIndex(s=>s.Home==selected.Home);
                list.Click+=delegate{label.Focus();label.SelectAll();};
                Place(new Label{Text="新名称（1 到 8 个字）"},24,193,375,28);
                Place(label,25,222,365,32);
            }
        }
        else
        {
            Place(new Label{Text="例如“工作”或“个人”。这里只填昵称，不填密码。"},24,60,375,30);
            Place(label,25,95,365,32);
            Place(new Label{Text="请先等当前任务结束。切换会重启桌面应用，所有账号共用本机任务。首次在官方窗口登录后，便可点昵称切换。",ForeColor=Color.FromArgb(64,80,103)},24,140,366,80);
        }
        notice.ForeColor=Color.FromArgb(172,60,42);
        Place(notice,24,height-87,375,26);
        var back=new Button{Text="取消",DialogResult=DialogResult.Cancel,CausesValidation=false};
        Place(back,155,height-53,95,36);
        open.FlatAppearance.BorderSize=0;
        Place(open,260,height-53,130,36);
        if(!remove) AcceptButton=open;
        CancelButton=back;
        Shown+=delegate{
            Activate();
            if(remove) back.Focus(); else label.Focus();
            if(rename) label.SelectAll();
            if(Modal) outside.Start();
        };
        Deactivate+=delegate{CancelOutside();};
        outside.Tick+=delegate{
            if(MouseButtons!=MouseButtons.None && !Bounds.Contains(Cursor.Position)) CancelOutside();
        };
        FormClosing+=delegate{outside.Stop();};
        open.Click+=delegate{
            if(manage && editing==null) {notice.Text="请先选择账号。";return;}
            try
            {
                if(remove)
                {
                    PrimaryAfterRemoval=book.RemoveFromMenu(editing);
                    SavedSlot=editing;
                }
                else SavedSlot=rename?book.Rename(editing,label.Text):book.Add(label.Text);
                DialogResult=DialogResult.OK;
            }
            catch(ArgumentException ex){notice.Text=ex.Message;}
            catch(IOException){notice.Text=remove?"删除失败，请检查账号目录。":rename?"无法保存名称，请检查本地账号目录。":"无法保存账号，请检查磁盘和目录。";}
            catch(UnauthorizedAccessException){notice.Text="没有写入账号目录的权限。";}
        };
    }
}
