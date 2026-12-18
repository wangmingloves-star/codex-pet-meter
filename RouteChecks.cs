using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

internal static class RouteChecks
{
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("winsqlite3.dll", CallingConvention=CallingConvention.Cdecl)]
    static extern int sqlite3_open_v2(byte[] path, out IntPtr db, int flags, IntPtr vfs);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("winsqlite3.dll", CallingConvention=CallingConvention.Cdecl)]
    static extern int sqlite3_exec(IntPtr db, byte[] sql, IntPtr callback, IntPtr arg, IntPtr errmsg);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("winsqlite3.dll", CallingConvention=CallingConvention.Cdecl)]
    static extern int sqlite3_close(IntPtr db);

    static void Fixture(IntPtr db,string sql)
    {
        if(sqlite3_exec(db,Encoding.UTF8.GetBytes(sql+"\0"),IntPtr.Zero,IntPtr.Zero,IntPtr.Zero)!=0)
            throw new Exception("Failed to set up routing test data.");
    }

    internal static void Run(Action<bool,string> verify)
    {
        const string first="01900000-1234-7000-8000-abcdef123456", second="01900000-1234-7000-8000-abcdef789012";
        const string local="/local/"+first;
        verify(ThreadRoute.Parse(local.ToUpperInvariant().Replace("/LOCAL/","/local/"))==first,"normalize local ID");
        verify(ThreadRoute.Parse(local+"?hostId=local")==first,"local host");
        verify(ThreadRoute.Parse(local+"?projectId=proj-1&hostId=local")==first,"local project");
        foreach(string bad in new[]{null,"","/","/c/"+first,"/shared-thread/"+first,
            "/local/task_new","/local/"+Guid.Empty,"/local/"+first+"/extra",local+"\n",
            local+"?hostId=remote",local+"?projectId=x&hostId=remote",local+"?hostId=local&hostId=remote",
            local+"?prompt=oops",local+"#cloud","codex://threads/"+first})
            verify(ThreadRoute.Parse(bad)==null,"exclude hosted, remote and invalid routes");

        string dir=Path.Combine(Path.GetTempPath(),"Meter 路由 "+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        string file=Path.Combine(dir,".codex-global-state.sqlite");
        verify(ThreadRoute.Read(dir)==null && !File.Exists(file),"read never creates a missing database");
        IntPtr db=IntPtr.Zero;
        try
        {
            if(sqlite3_open_v2(Encoding.UTF8.GetBytes(file+"\0"),out db,6,IntPtr.Zero)!=0)
                throw new Exception("Failed to open routing test fixture.");
            Fixture(db,@"CREATE TABLE settings(scope TEXT, key TEXT, value TEXT, PRIMARY KEY(scope,key)) WITHOUT ROWID;
                INSERT INTO settings VALUES ('atom','desktop-last-route-v1','""/local/"+second+@"""');");
            verify(ThreadRoute.Read(dir)==second,"unscoped local desktop route");
            Fixture(db,@"INSERT INTO settings VALUES ('global','electron-renderer-content-owner','""fake-a""');
                INSERT INTO settings VALUES ('electron-owner-atoms:fake-b','desktop-last-route-v1','""/local/"+second+@"""');");
            verify(ThreadRoute.Read(dir)==null,"do not guess from another owner's chat");
            Fixture(db,@"INSERT INTO settings VALUES ('electron-owner-atoms:fake-a','desktop-last-route-v1',
                '{""route"":""/local/"+first+@"?projectId=x"",""row"":{""sidebarArea"":""home""}}');");
            DateTime before=File.GetLastWriteTimeUtc(file);
            verify(ThreadRoute.Read(dir)==first && File.GetLastWriteTimeUtc(file)==before,"read-only owner-specific route");
            Fixture(db,"BEGIN EXCLUSIVE;");
            verify(ThreadRoute.Read(dir)==null,"busy database never picks a different route");
            Fixture(db,@"ROLLBACK; UPDATE settings SET value='""/c/"+first+@"""' WHERE scope='electron-owner-atoms:fake-a';");
            verify(ThreadRoute.Read(dir)==null,"no cloud route handoff");
            Fixture(db,"UPDATE settings SET value='broken' WHERE scope='electron-owner-atoms:fake-a';");
            verify(ThreadRoute.Read(dir)==null,"bad route data");
        }
        finally { if(db!=IntPtr.Zero) sqlite3_close(db); }
    }
}
