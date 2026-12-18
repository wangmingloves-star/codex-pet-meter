using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;

// A best-effort local deep link. Never infer the focused chat from file times,
// query thread contents, or fall back to an atom owned by a different login.
internal static class ThreadRoute
{
    const string Library = "winsqlite3.dll";
    const int OpenReadOnly = 1, SqliteRow = 100;
    const string RouteSql = @"
        SELECT CASE json_type(value)
                 WHEN 'text' THEN json_extract(value, '$')
                 WHEN 'object' THEN json_extract(value, '$.route')
               END
        FROM settings
        WHERE key = 'desktop-last-route-v1'
          AND scope = COALESCE((
              SELECT 'electron-owner-atoms:' || json_extract(value, '$')
              FROM settings WHERE scope = 'global' AND key = 'electron-renderer-content-owner'
          ), 'atom')
          AND length(value) <= 32768";

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport(Library, CallingConvention=CallingConvention.Cdecl)]
    static extern int sqlite3_open_v2(byte[] path, out IntPtr db, int flags, IntPtr vfs);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport(Library, CallingConvention=CallingConvention.Cdecl)]
    static extern int sqlite3_prepare_v2(IntPtr db, byte[] sql, int length, out IntPtr stmt, IntPtr tail);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport(Library, CallingConvention=CallingConvention.Cdecl)]
    static extern int sqlite3_step(IntPtr stmt);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport(Library, CallingConvention=CallingConvention.Cdecl)]
    static extern IntPtr sqlite3_column_text16(IntPtr stmt, int column);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport(Library, CallingConvention=CallingConvention.Cdecl)]
    static extern int sqlite3_column_bytes16(IntPtr stmt, int column);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport(Library, CallingConvention=CallingConvention.Cdecl)]
    static extern int sqlite3_finalize(IntPtr stmt);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport(Library, CallingConvention=CallingConvention.Cdecl)]
    static extern int sqlite3_close(IntPtr db);

    internal static string Parse(string route)
    {
        if(String.IsNullOrEmpty(route) || route.Length>1024) return null;
        // Desktop also has /c/ hosted chats and /local/ routes on remote hosts.
        // Discard query parameters entirely after checking for a local host.
        Match match=Regex.Match(route,@"\A/local/([0-9A-Fa-f-]{36})(?:\?(?:projectId=[a-zA-Z0-9_.%~-]+(?:&hostId=local)?|hostId=local))?\z");
        Guid id;
        return match.Success && Guid.TryParseExact(match.Groups[1].Value,"D",out id) && id!=Guid.Empty
            ? id.ToString("D") : null;
    }

    internal static string Read(string home)
    {
        if(home==null) home=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),".codex");
        IntPtr db=IntPtr.Zero, stmt=IntPtr.Zero;
        try
        {
            if(!Path.IsPathRooted(home) || !Directory.Exists(home) ||
               (File.GetAttributes(home)&FileAttributes.ReparsePoint)!=0) return null;
            string path=Path.Combine(home,".codex-global-state.sqlite");
            if(!File.Exists(path) || (File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0) return null;
            // This desktop version uses rollback journaling. Avoid WAL databases:
            // even a read-only connection could otherwise create sidecar files.
            using(var file=File.Open(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete))
            {
                file.Position=18;
                if(file.ReadByte()!=1 || file.ReadByte()!=1) return null;
            }
            if(sqlite3_open_v2(Encoding.UTF8.GetBytes(path+"\0"),out db,OpenReadOnly,IntPtr.Zero)!=0 ||
               sqlite3_prepare_v2(db,Encoding.UTF8.GetBytes(RouteSql+"\0"),-1,out stmt,IntPtr.Zero)!=0 ||
               sqlite3_step(stmt)!=SqliteRow) return null;
            IntPtr value=sqlite3_column_text16(stmt,0);
            int bytes=sqlite3_column_bytes16(stmt,0);
            if(value==IntPtr.Zero || bytes<=0 || bytes>2048) return null;
            return Parse(Marshal.PtrToStringUni(value,bytes/2));
        }
        catch(IOException) { return null; }
        catch(UnauthorizedAccessException) { return null; }
        catch(ArgumentException) { return null; }
        catch(DllNotFoundException) { return null; }
        catch(EntryPointNotFoundException) { return null; }
        finally
        {
            if(stmt!=IntPtr.Zero) sqlite3_finalize(stmt);
            if(db!=IntPtr.Zero) sqlite3_close(db);
        }
    }
}
