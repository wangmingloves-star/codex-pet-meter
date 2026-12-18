using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Management;
using System.Runtime.InteropServices;
using System.Text;
using Client=DesktopLifecycle.Client;

// Used only when comparing desktop instances. Unknown descendants, access
// failures and changing identities all defer automatic cleanup.
internal static class DesktopWork
{
    [DllImport("kernel32.dll")] static extern IntPtr OpenProcess(uint rights,bool inherit,uint pid);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr process);
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode)] static extern bool QueryFullProcessImageName(IntPtr process,int flags,StringBuilder path,ref int size);
    [DllImport("kernel32.dll")] static extern bool GetProcessTimes(IntPtr process,out long start,out long end,out long kernel,out long user);
    static bool Same(string a,string b){return String.Equals(a,b,StringComparison.OrdinalIgnoreCase);}

    static bool Helper(string desktop,string parent,string image)
    {
        if(String.IsNullOrEmpty(image)) return false;
        if(Same(image,Path.Combine(Environment.SystemDirectory,"conhost.exe"))) return true;
        if(!Same(parent,desktop)) return false;
        string resources=Path.Combine(Path.GetDirectoryName(desktop),"resources");
        if(Same(image,desktop) || Same(image,Path.Combine(resources,"codex.exe")) ||
            Same(image,Path.Combine(resources,@"cua_node\bin\node.exe")) ||
            Same(image,Path.Combine(resources,@"cua_node\bin\node_modules\@oai\sky\bin\windows\swift\x64\codex-computer-use-swift.exe")))
            return true;
        // Some builds launch the bundled Node service from the runtime MSIX.
        string store=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),"WindowsApps");
        string prefix=Path.Combine(store,"OpenAI.CodexPrimaryRuntime.");
        if(!image.StartsWith(prefix,StringComparison.OrdinalIgnoreCase)) return false;
        int slash=image.IndexOf('\\',prefix.Length);
        return slash>0 && image.Substring(0,slash).EndsWith("__3k8sg7r9htsxt",StringComparison.OrdinalIgnoreCase)
            && Same(image.Substring(slash),@"\dependencies\node\bin\node.exe");
    }

    // WMI creation dates can lose 100-ns digits. Read the native process start
    // time for a strict comparison, and inspect paths only in the candidate tree.
    static bool Read(Client c,long cutoff)
    {
        IntPtr p=OpenProcess(0x1000,false,c.Pid); // PROCESS_QUERY_LIMITED_INFORMATION
        if(p==IntPtr.Zero) return false;
        try
        {
            var name=new StringBuilder(2048);
            int size=name.Capacity;
            long end,kernel,user;
            if(!QueryFullProcessImageName(p,0,name,ref size) ||
               !GetProcessTimes(p,out c.Start,out end,out kernel,out user) || c.Start>cutoff) return false;
            c.Image=name.ToString();
            return true;
        }
        finally {CloseHandle(p);}
    }

    internal static bool Busy(Client root,List<Client> rows,Func<Client,bool> read)
    {
        var current=rows.Find(p=>p.Pid==root.Pid);
        if(!root.Root || current==null || !read(current) || !root.Same(current)) return true;
        var children=rows.ToLookup(p=>p.Parent);
        var seen=new HashSet<uint>{root.Pid};
        var todo=new Queue<Client>();
        todo.Enqueue(current);
        while(todo.Count>0)
        {
            var parent=todo.Dequeue();
            foreach(var child in children[parent.Pid])
            {
                if(!seen.Add(child.Pid) || !read(child) || child.Start<parent.Start ||
                    !Helper(root.Image,parent.Image,child.Image)) return true;
                todo.Enqueue(child);
            }
        }
        return false;
    }

    internal static bool Busy(Client root)
    {
        try
        {
            long cutoff=DateTime.UtcNow.ToFileTimeUtc();
            var rows=new List<Client>();
            using(var self=Process.GetCurrentProcess())
            using(var search=new ManagementObjectSearcher("SELECT ProcessId,ParentProcessId FROM Win32_Process WHERE SessionId="+self.SessionId))
            {
                search.Options.Timeout=TimeSpan.FromSeconds(3);
                using(var result=search.Get())
                    foreach(ManagementObject item in result) using(item)
                        rows.Add(new Client{Pid=(uint)item["ProcessId"],Parent=(uint)item["ParentProcessId"]});
            }
            return Busy(root,rows,c=>Read(c,cutoff));
        }
        catch(ManagementException){return true;}
        catch(COMException){return true;}
        catch(UnauthorizedAccessException){return true;}
        catch(InvalidOperationException){return true;}
        catch(ArgumentException){return true;}
    }
}
