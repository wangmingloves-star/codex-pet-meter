using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Web.Script.Serialization;
using Json = System.Collections.Generic.Dictionary<string, object>;

internal sealed class QuotaSnapshot
{
    public int? Five, Week;
    public DateTime? FiveReset, WeekReset;
}

internal static class QuotaReader
{
    private const string PackagePrefix = "OpenAI.Codex_";
    private const string Publisher = "__2p2nqsd0c76g0";
    private const string InvalidReply = "暂时无法解析额度";
    private const string Init = "{\"method\":\"initialize\",\"id\":1,\"params\":{\"clientInfo\":{\"name\":\"pet_quota\",\"title\":\"Pet Quota\",\"version\":\"2.0.0\"},\"capabilities\":{\"experimentalApi\":true}}}";
    private const string Sessions = "{\"method\":\"accountSession/list\",\"id\":4,\"params\":{\"refreshWorkspaceMetadata\":false}}";
    private const string Who = "{\"method\":\"account/read\",\"id\":3,\"params\":{\"refreshToken\":false}}";
    private const string Ready = "{\"method\":\"initialized\",\"params\":{}}";
    private const string Limits = "{\"method\":\"account/rateLimits/read\",\"id\":2}";

    // Keep paths absolute and restricted to the installed app. Do not search the
    // working directory or launch a script found on PATH.
    internal static string Locate(string appExePath)
    {
        string programs = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        string store = Path.Combine(programs, "WindowsApps");
        if (!String.IsNullOrEmpty(appExePath) && Path.IsPathRooted(appExePath))
        {
            string app = Path.GetDirectoryName(Path.GetFullPath(appExePath));
            string package = Path.GetDirectoryName(app);
            if (package != null && String.Equals(Path.GetDirectoryName(package), store, StringComparison.OrdinalIgnoreCase)
                && Path.GetFileName(package).StartsWith(PackagePrefix, StringComparison.OrdinalIgnoreCase)
                && package.EndsWith(Publisher, StringComparison.OrdinalIgnoreCase)
                && String.Equals(Path.GetFileName(app), "app", StringComparison.OrdinalIgnoreCase))
            {
                string direct = Path.Combine(app, "resources", "codex.exe");
                if (File.Exists(direct)) return direct;
            }
        }
        // The package directory changes with Store updates. Enumeration can be
        // restricted on Windows, so also check the running desktop process.
        foreach (string name in new[] { "ChatGPT", "Codex" })
        {
            string found = null;
            foreach (Process proc in Process.GetProcessesByName(name))
            using (proc)
            {
                if (found != null) continue;
                try
                {
                    string exe = proc.MainModule.FileName;
                    string folder = Path.GetDirectoryName(exe);
                    if (folder.StartsWith(store + "\\" + PackagePrefix, StringComparison.OrdinalIgnoreCase)
                        && folder.EndsWith(Publisher + @"\app", StringComparison.OrdinalIgnoreCase))
                    {
                        string path = Path.Combine(folder, "resources", "codex.exe");
                        if (File.Exists(path)) found = path;
                    }
                }
                catch (System.ComponentModel.Win32Exception) { /* Inaccessible or exiting process. */ }
                catch (InvalidOperationException) { /* Exited while enumerating. */ }
            }
            if (found != null) return found;
        }
        if (Directory.Exists(store))
        {
            try
            {
                string newest = null;
                Version best = new Version();
                foreach (string dir in Directory.GetDirectories(store, PackagePrefix + "*" + Publisher))
                {
                    Version version;
                    string path = Path.Combine(dir, "app", "resources", "codex.exe");
                    if (Version.TryParse(Path.GetFileName(dir).Split('_')[1], out version) && version > best && File.Exists(path))
                    {
                        best = version;
                        newest = path;
                    }
                }
                if (newest != null) return newest;
            }
            catch (UnauthorizedAccessException) { /* Store directory not listable. */ }
        }
        string fallback = Path.Combine(programs, "OpenAI", "Codex", "resources", "codex.exe");
        if (File.Exists(fallback)) return fallback;
        throw new ReaderError("未找到 Codex 客户端");
    }

    // Keep only a short masked hint in memory, never an address in the index.
    static readonly System.Collections.Concurrent.ConcurrentDictionary<string,string> hints=
        new System.Collections.Concurrent.ConcurrentDictionary<string,string>();
    internal static string Hint(string key)
    {
        string value;
        return key!=null && hints.TryGetValue(key,out value)?value:"";
    }
    static string Mask(string email)
    {
        if(String.IsNullOrEmpty(email)) return "";
        int at=email.IndexOf('@');
        if(at<1 || at>=email.Length-1 || !Char.IsLetterOrDigit(email[0])) return "";
        string tail=at>=5?email.Substring(at-2,2):"";
        string suffix=email.Substring(at+1);
        if(suffix.Length>15) suffix=suffix.Substring(0,12)+"…";
        foreach(char c in tail+suffix)
            if(!Char.IsLetterOrDigit(c) && ".-_…".IndexOf(c)<0) return "";
        return email[0]+"***"+tail+"@"+suffix;
    }
    // A workspace can have many users. Its account ID alone is never a login ID.
    internal static string Fingerprint(Json result)
    {
        Json account=Get(result,"account") as Json;
        if(account==null || !Object.Equals(Get(account,"type"),"chatgpt"))
            throw new ReaderError("请在官方窗口登录 ChatGPT");
        string user=Get(result,"userId") as string;
        string email=Get(account,"email") as string;
        if(String.IsNullOrWhiteSpace(user) && String.IsNullOrWhiteSpace(email))
            throw new ReaderError("登录身份暂不可用");
        string key=!String.IsNullOrWhiteSpace(user)?"user:"+user:"mail:"+email.Trim().ToUpperInvariant();
        string digest;
        using(var sha=SHA256.Create())
            digest=BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes("CodexPetMeter/v1/"+key))).Replace("-","");
        string mask=Mask(email);
        if(mask.Length>0) hints[digest]=mask;
        return digest;
    }

    public static string Identify(string appExePath,string home)
    {
        try {return Request(Locate(appExePath),10000,home,(child,elapsed,timeout)=>Identify(child,elapsed,timeout));}
        catch(ReaderError){throw;}
        catch(Exception){throw new ReaderError("无法核实本机登录");}
    }
    internal static string ActiveFingerprint(Json response)
    {
        var rows=Get(response,"sessions") as object[];
        if(rows==null) return null;
        Json active=null;
        string selected=Get(response,"activeSessionId") as string;
        foreach(object value in rows)
        {
            var row=value as Json;
            if(!Object.Equals(Get(row,"isActive"),true)) continue;
            if(active!=null || (selected!=null && selected!=Get(row,"sessionId") as string))
                throw new ReaderError("登录身份有冲突，请检查官方窗口");
            active=row;
        }
        if(active==null || (Get(active,"userId")==null && Get(active,"email")==null)) return null;
        return Fingerprint(new Json{{"account",new Json{{"type","chatgpt"},{"email",Get(active,"email")}}},
            {"userId",Get(active,"userId")}});
    }
    static string Identify(Process child,Stopwatch elapsed,int timeout)
    {
        // Prefer locally cached metadata. account/read may require a workspace
        // routing lookup even when refreshToken is false.
        child.StandardInput.WriteLine(Sessions);
        Json list=Response(child,4,elapsed,timeout,true);
        string key=list==null?null:ActiveFingerprint(list);
        if(key!=null) return key;
        child.StandardInput.WriteLine(Who);
        return Fingerprint(Response(child,3,elapsed,timeout));
    }
    public static QuotaSnapshot Read(string appExePath, string home, string expected)
    {
        try { return Query(Locate(appExePath), 15000, home,expected); }
        catch (ReaderError) { throw; }
        // Keep native error text, paths and account information out of the UI.
        catch (Exception) { throw new ReaderError("无法连接本机 Codex"); }
    }

    internal static QuotaSnapshot Query(string executable, int timeoutMs, string home=null,string expected=null)
    {
        return Request(executable,timeoutMs,home,delegate(Process child,Stopwatch elapsed,int timeout){
            if(expected!=null && Identify(child,elapsed,timeout)!=expected)
                throw new ReaderError("登录已变化，正在重新核对");
            child.StandardInput.WriteLine(Limits);
            return Snapshot(Response(child,2,elapsed,timeout));
        });
    }
    static T Request<T>(string executable, int timeoutMs, string home,Func<Process,Stopwatch,int,T> run)
    {
        var start = new ProcessStartInfo(executable, "app-server")
        {
            WorkingDirectory = Path.GetDirectoryName(executable),
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardOutput = true,
            RedirectStandardError = true, StandardOutputEncoding = Encoding.UTF8
        };
        start.EnvironmentVariables.Remove("CODEX_HOME");
        start.EnvironmentVariables.Remove("OPENAI_API_KEY");
        start.EnvironmentVariables.Remove("CODEX_API_KEY");
        start.EnvironmentVariables.Remove("CODEX_ACCESS_TOKEN");
        if(home!=null)
        {
            if(!Directory.Exists(home) || (File.GetAttributes(home)&FileAttributes.ReparsePoint)!=0)
                throw new ReaderError("此账号目录不可用");
            start.EnvironmentVariables["CODEX_HOME"]=home;
        }
        using (var child = Process.Start(start))
        {
            var elapsed = Stopwatch.StartNew();
            try
            {
                child.BeginErrorReadLine(); // Drain stderr without saving diagnostics.
                child.StandardInput.WriteLine(Init);
                Response(child, 1, elapsed, timeoutMs);
                child.StandardInput.WriteLine(Ready);
                return run(child,elapsed,timeoutMs);
            }
            finally
            {
                try { child.StandardInput.Close(); }
                finally
                {
                    if (!child.WaitForExit(500))
                    {
                        try { child.Kill(); }
                        catch (InvalidOperationException) { /* Exited concurrently. */ }
                        if (!child.WaitForExit(1000)) throw new ReaderError("额度查询未能正常结束");
                    }
                }
            }
        }
    }

    private static Json Response(Process child, int id, Stopwatch timer, int timeoutMs,bool optional=false)
    {
        while (true)
        {
            int remaining = timeoutMs - (int)timer.ElapsedMilliseconds;
            if (remaining <= 0) throw new ReaderError("额度查询超时");
            var line = child.StandardOutput.ReadLineAsync();
            if (!line.Wait(remaining)) throw new ReaderError("额度查询超时");
            if (line.Result == null) throw new ReaderError("Codex 连接已断开");
            if (String.IsNullOrWhiteSpace(line.Result)) continue;
            Json message = Decode(line.Result);
            if (Object.Equals(Get(message, "id"), id) && !message.ContainsKey("method"))
            {
                if(Get(message,"error")!=null)
                {
                    if(optional) return null;
                    if(id==3) throw new ReaderError("无法确认登录，请检查官方窗口和网络");
                }
                return Result(message);
            }
        }
    }

    private sealed class ReaderError : InvalidOperationException
    {
        public ReaderError(string message) : base(message) { }
    }

    private static Json Decode(string line)
    {
        try
        {
            var value = new JavaScriptSerializer().DeserializeObject(line) as Json;
            if (value != null) return value;
        }
        catch (Exception) { throw new ReaderError(InvalidReply); }
        throw new ReaderError(InvalidReply);
    }

    private static object Get(Json obj, string key)
    {
        object value;
        return obj != null && obj.TryGetValue(key, out value) ? value : null;
    }

    private static Json Result(Json message)
    {
        if (Get(message, "error") != null) throw new ReaderError("额度查询失败，请检查登录和网络");
        Json result = Get(message, "result") as Json;
        if (result == null) throw new ReaderError(InvalidReply);
        return result;
    }

    public static QuotaSnapshot Parse(string json)
    {
        Json message = Decode(json);
        return Snapshot(message.ContainsKey("result") || message.ContainsKey("error") ? Result(message) : message);
    }

    private static QuotaSnapshot Snapshot(Json result)
    {
        Json limits = Get(Get(result, "rateLimitsByLimitId") as Json, "codex") as Json
                      ?? Get(result, "rateLimits") as Json;
        string id = Get(limits, "limitId") as string;
        if (limits == null || (id != null && id != "codex")) throw new ReaderError("未获取到 Codex 额度");
        var snapshot = new QuotaSnapshot();
        foreach (string name in new[] { "primary", "secondary" })
        {
            Json window = Get(limits, name) as Json;
            object used = Get(window, "usedPercent");
            if (!(used is int || used is long || used is decimal || used is double)) continue;
            double percent = Convert.ToDouble(used);
            if (Double.IsNaN(percent) || Double.IsInfinity(percent)) continue;
            int left = (int)Math.Round(Math.Max(0, Math.Min(100, 100 - percent)), MidpointRounding.AwayFromZero);
            object reset = Get(window, "resetsAt");
            DateTime? local = null;
            if (reset is int || reset is long)
            {
                long seconds = Convert.ToInt64(reset);
                if (seconds > 0 && seconds <= 253402300799L)
                    local = DateTimeOffset.FromUnixTimeSeconds(seconds).LocalDateTime;
            }
            object duration = Get(window, "windowDurationMins");
            if (Object.Equals(duration, 300)) { snapshot.Five = left; snapshot.FiveReset = local; }
            if (Object.Equals(duration, 10080)) { snapshot.Week = left; snapshot.WeekReset = local; }
        }
        if (!snapshot.Five.HasValue && !snapshot.Week.HasValue)
            throw new ReaderError("暂无五小时或七天额度");
        return snapshot;
    }
}
