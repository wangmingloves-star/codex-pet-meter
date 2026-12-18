using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

// The official client owns the contents of auth.json. Only rename it on the same
// volume while the desktop is stopped. Never deserialize, copy or log a login.
internal sealed class SharedLogins
{
    internal sealed class Current
    {
        internal readonly AccountSlot Slot;
        internal readonly bool SignedIn;
        internal Current(AccountSlot slot,bool signedIn){Slot=slot;SignedIn=signedIn;}
    }
    internal readonly string Home;
    readonly AccountBook book;
    readonly Func<string,string,string> identify;
    readonly ReaderWriterLockSlim access=new ReaderWriterLockSlim();
    readonly string marker;
    long stamp=-1;
    string active;
    bool signedIn;
    internal SharedLogins(AccountBook accounts,string home,Func<string,string,string> reader)
    {
        Home=Path.GetFullPath(home);
        book=accounts;
        identify=reader;
        marker=Path.Combine(book.Root,"active-slot.txt");
    }
    internal static string DefaultHome {get{return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),".codex");}}
    static void Check(string path)
    {
        if((File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0)
            throw new IOException("目录或文件为链接，已停止切换。");
    }
    static string Auth(string folder){return Path.Combine(folder,"auth.json");}
    static long VersionOf(string folder)
    {
        var f=new FileInfo(Auth(folder));
        if(!f.Exists) return 0;
        Check(f.FullName);
        return f.LastWriteTimeUtc.Ticks;
    }
    internal bool Changed
    {
        get {return Interlocked.Read(ref stamp)!=VersionOf(Home);}
    }
    string Folder(AccountSlot slot)
    {
        Guid id;
        if(slot.DirectoryPath!=null && !Guid.TryParseExact(slot.Id,"N",out id))
            throw new IOException("账号目录无效。");
        Check(book.Root);
        string path=Path.Combine(book.Root,slot.Id);
        AccountBook.LocalFolder(path);
        return path;
    }
    internal string Park(AccountSlot slot)
    {
        var dir=Path.Combine(Folder(slot),"codex");
        AccountBook.LocalFolder(dir);
        return dir;
    }
    static string Small(string path)
    {
        if(!File.Exists(path)) return null;
        Check(path);
        if(new FileInfo(path).Length>96) throw new IOException("账号标记异常。");
        return File.ReadAllText(path,Encoding.UTF8).Trim();
    }
    static void Write(string path,string value)
    {
        string temp=Path.Combine(Path.GetDirectoryName(path),Path.GetRandomFileName());
        using(var fs=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None))
        using(var w=new StreamWriter(fs,new UTF8Encoding(false)))
        {
            w.Write(value);
            w.Flush();
            fs.Flush(true);
        }
        if(File.Exists(path)){Check(path);File.Replace(temp,path,null);}
        else File.Move(temp,path);
    }
    string IdentityPath(AccountSlot s){return Path.Combine(Folder(s),"identity.sha256");}
    string Known(AccountSlot slot)
    {
        string key=Small(IdentityPath(slot));
        if(key!=null && !Regex.IsMatch(key,@"\A[A-F0-9]{64}\z")) throw new IOException("账号身份标记异常。");
        return key;
    }
    internal string Hint(AccountSlot slot)
    {
        try {return QuotaReader.Hint(Known(slot));}
        catch(IOException){return "";}
        catch(UnauthorizedAccessException){return "";}
    }
    void Bind(AccountSlot slot,string key)
    {
        if(!Regex.IsMatch(key??"",@"\A[A-F0-9]{64}\z")) throw new InvalidOperationException("无法确定登录身份。");
        string known=Known(slot);
        if(known==null) Write(IdentityPath(slot),key);
        else if(known!=key) throw new InvalidOperationException("保存的登录与昵称不匹配，未切换。");
    }
    internal AccountSlot Last()
    {
        var slots=book.Read();
        string id=Small(marker);
        return slots.Find(s=>s.Id==id)??slots[0];
    }
    void Mark(AccountSlot slot,bool loggedIn,long observed)
    {
        if(Small(marker)!=slot.Id) Write(marker,slot.Id);
        active=slot.Id;
        signedIn=loggedIn;
        Interlocked.Exchange(ref stamp,observed);
    }
    string Inspect(string app,string dir,long version)
    {
        if(version==0) return null;
        var key=identify(app,dir);
        if(!Regex.IsMatch(key??"",@"\A[A-F0-9]{64}\z") || VersionOf(dir)!=version)
            throw new InvalidOperationException("登录正在变化，请稍后再试。");
        return key;
    }
    internal Current Refresh(string app)
    {
        access.EnterWriteLock();
        try {return Resolve(app);}
        finally {access.ExitWriteLock();}
    }
    internal bool Finish(Func<bool> close)
    {
        access.EnterWriteLock();
        try {return close();}
        finally {access.ExitWriteLock();}
    }
    Current Resolve(string app)
    {
        Check(Home);
        Check(Path.GetDirectoryName(book.Root));
        AccountBook.LocalFolder(book.Root);
        var slots=book.Read();
        string id=Small(marker);
        var chosen=slots.Find(s=>s.Id==id)??slots[0];
        long observed=VersionOf(Home);
        string key=Inspect(app,Home,observed);
        // A manual logout does not erase the binding. A different known user
        // gets their original name even when they re-login in another slot.
        if(key!=null && Known(chosen)!=key)
        {
            var matching=slots.Find(s=>Known(s)==key);
            if(matching==null && id!=null)
            {
                // The user may have changed logins during first-time discovery.
                foreach(var slot in slots)
                {
                    if(Known(slot)!=null) continue;
                    LearnLocked(app,slot);
                    if(Known(slot)==key){matching=slot;break;}
                }
            }
            if(matching!=null) chosen=matching;
            else if(Known(chosen)!=null || VersionOf(Park(chosen))!=0)
            {
                // A new, unrecognised user signed in outside the menu. Never
                // transfer an existing user's nickname to them.
                int n=1;
                while(slots.Exists(s=>s.Name=="账号"+n)) n++;
                chosen=book.Add("账号"+n);
            }
            Bind(chosen,key);
        }
        Mark(chosen,key!=null,observed);
        return new Current(chosen,key!=null);
    }

    // Import only the public identity digest, without touching a legacy login.
    internal void Learn(string app,AccountSlot slot)
    {
        access.EnterWriteLock();
        try {if(slot.Id!=active && Known(slot)==null) LearnLocked(app,slot);}
        finally {access.ExitWriteLock();}
    }
    void LearnLocked(string app,AccountSlot slot)
    {
        string dir=Park(slot);
        long before=VersionOf(dir);
        if(before!=0) Bind(slot,Inspect(app,dir,before));
    }
    internal QuotaSnapshot ReadQuota(string app,string logicalHome)
    {
        access.EnterReadLock();
        try
        {
            var slot=book.Read().Find(s=>s.Home==logicalHome);
            if(slot==null || active==null) throw new InvalidOperationException("正在匹配账号");
            bool live=slot.Id==active;
            string dir=live?Home:Park(slot);
            string key=Known(slot);
            if((live && !signedIn) || key==null || VersionOf(dir)==0)
                throw new InvalidOperationException("请在官方窗口登录");
            var result=QuotaReader.Read(app,dir,key);
            if(live && Changed) throw new InvalidOperationException("登录已更新");
            return result;
        }
        catch(IOException e){throw new InvalidOperationException("无法访问登录目录",e);}
        catch(UnauthorizedAccessException e){throw new InvalidOperationException("无法访问登录目录",e);}
        finally {access.ExitReadLock();}
    }
    internal Current Switch(string app,AccountSlot requested,Func<bool> reuse,Action stop,
                            Func<bool> running,Action<string> launch,Func<string> route,
                            Action<Exception> reopen=null)
    {
        access.EnterWriteLock();
        bool canReopen=false;
        try
        {
            var before=Resolve(app);
            var origin=before.Slot;
            var target=book.Read().Find(s=>s.Id==requested.Id && s.Name==requested.Name);
            if(target==null || target.DirectoryPath!=requested.DirectoryPath) throw new InvalidOperationException("账号列表已更新，请重新选择。");
            bool same=target.Id==origin.Id;
            string from=Park(origin),to=Park(target);
            long outgoing=VersionOf(Home),incoming=VersionOf(to);
            if(same && (outgoing!=0 || incoming==0) && reuse()) return before;
            if(!String.Equals(Path.GetPathRoot(Home),Path.GetPathRoot(from),StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("登录目录必须在同一磁盘，未切换。");
            bool exchange=!same || (outgoing==0 && incoming!=0);
            long parked=VersionOf(from);
            if(exchange && incoming!=0) Bind(target,Inspect(app,to,incoming));
            if(!same && outgoing!=0 && parked!=0) Bind(origin,Inspect(app,from,parked));
            var thread=route();
            if(Changed || VersionOf(to)!=incoming || VersionOf(from)!=parked)
                throw new InvalidOperationException("登录状态刚刚变化，请重新选择。");
            // From here a failed close may have already removed the only
            // window. Recovery runs under this lock, never midway through a move.
            canReopen=true;
            stop();
            if(running()) throw new InvalidOperationException("原窗口还在运行，已取消切换。");

            bool left=false,entered=false;
            string prior=null;
            if(Changed || VersionOf(to)!=incoming || VersionOf(from)!=parked)
                throw new InvalidOperationException("退出时登录状态有变化，已保留原登录。");
            canReopen=false;
            try
            {
                if(exchange)
                {
                    if(outgoing!=0)
                    {
                        if(parked!=0)
                        {
                            // An explicit re-login can leave an older session of
                            // the same user parked. Keep it intact, never overwrite.
                            string backup=Path.Combine(from,"prior-"+Guid.NewGuid().ToString("N")+".json");
                            File.Move(Auth(from),backup);
                            prior=backup;
                        }
                        File.Move(Auth(Home),Auth(from));
                        left=true;
                    }
                    if(incoming!=0)
                    {
                        File.Move(Auth(to),Auth(Home));
                        entered=true;
                    }
                }
                long now=VersionOf(Home);
                if(now!=(exchange?incoming:outgoing)) throw new IOException("登录文件已变化。");
                Mark(target,now!=0,now);
                if(running()) throw new InvalidOperationException("桌面应用已重新打开，请核对当前账号。");
                launch(thread);
                return new Current(target,now!=0 && !Changed);
            }
            catch
            {
                // Never unwind underneath a client that has already restarted.
                if(running()){Interlocked.Exchange(ref stamp,-1);throw;}
                // A client or CLI can refresh or replace the login while we
                // wait for a window. Never park that new login under an old name.
                if(VersionOf(Home)!=(entered?incoming:left?0:outgoing) ||
                    (left && VersionOf(from)!=outgoing) || (entered && VersionOf(to)!=0))
                {
                    Interlocked.Exchange(ref stamp,-1);
                    throw new InvalidOperationException("启动期间登录发生变化，已停止自动恢复。请打开 ChatGPT 核对当前账号。");
                }
                if(entered) File.Move(Auth(Home),Auth(to));
                if(left) File.Move(Auth(from),Auth(Home));
                if(prior!=null) File.Move(prior,Auth(from));
                Mark(origin,before.SignedIn,-1);
                canReopen=true;
                throw;
            }
        }
        catch(Exception failure)
        {
            if(canReopen && reopen!=null) reopen(failure);
            throw;
        }
        finally {access.ExitWriteLock();}
    }
}
