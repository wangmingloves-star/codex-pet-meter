using System;
using System.Collections.Generic;
using System.IO;
using Client=DesktopLifecycle.Client;

internal static class WorkChecks
{
    static Client Item(uint id,uint parent,string path)
    {
        return new Client{Pid=id,Parent=parent,Image=path,Start=100+id,Root=id==1};
    }
    internal static void Run(Action<bool,string> verify)
    {
        string store=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),"WindowsApps");
        string app=Path.Combine(store,@"OpenAI.Codex_1.0_x64__2p2nqsd0c76g0\app");
        string image=Path.Combine(app,"ChatGPT.exe");
        string node=Path.Combine(store,@"OpenAI.CodexPrimaryRuntime.v26_1.0_x64__3k8sg7r9htsxt\dependencies\node\bin\node.exe");
        var root=Item(1,99,image);
        var rows=new List<Client>{Item(1,99,image),Item(2,1,image),
            Item(3,2,Path.Combine(app,@"resources\codex.exe")),Item(4,1,node),
            Item(5,1,Path.Combine(app,@"resources\cua_node\bin\node_modules\@oai\sky\bin\windows\swift\x64\codex-computer-use-swift.exe")),
            Item(6,4,Path.Combine(Environment.SystemDirectory,"conhost.exe")),Item(7,99,@"C:\Other\pwsh.exe")};
        Func<bool> busy=()=>DesktopWork.Busy(root,rows,c=>true);
        verify(!busy(),"idle desktop helpers and unrelated work are not a running task");
        verify(DesktopWork.Busy(root,rows,c=>c.Pid!=5),"inaccessible process blocks cleanup");
        foreach(string path in new[]{@"C:\Tools\node.exe",@"C:\Tools\conhost.exe",@"C:\Tools\ChatGPT.exe",
            node.Replace("3k8sg7r9htsxt","other"),node.Replace("dependencies","extra\\dependencies"),
            Path.Combine(app,@"resources\codex-code-mode-host.exe"),@"C:\Tools\pwsh.exe"})
        {
            rows.Add(Item(8,1,path));
            verify(busy(),"unrecognized tool or imitation blocks automatic cleanup");
            rows.RemoveAt(rows.Count-1);
        }
        rows.Add(Item(8,3,node));
        verify(busy(),"bundled Node launched under a task is protected");
        rows[7]=Item(8,4,@"C:\Tools\cmd.exe");
        verify(busy(),"check descendants even below a known helper");
        rows.RemoveAt(7);
        rows[2].Start=101;
        verify(busy(),"PID reuse prevents trusting stale parent relationship");
        rows[2].Start=103;
        rows[0].Start++;
        verify(busy(),"changed creation time cannot match protected identity");
        rows.RemoveAt(0);
        verify(busy(),"missing process during comparison");
    }
}
