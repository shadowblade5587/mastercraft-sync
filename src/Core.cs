// Mastercraft Sync - settings, site API, WoW folder finder, file watcher + uploader.
// C# 5 / .NET Framework 4.x (built into Windows 10 and 11), so the app is one small exe with nothing to install.
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using Microsoft.Win32;

namespace MastercraftSync
{
    public class AccountState
    {
        public string Hash { get; set; }      // SHA-1 of the last file the site took
        public long Mtime { get; set; }       // its LastWriteTime (UTC ticks)
        public long At { get; set; }          // unix time of the last good upload
        public string Msg { get; set; }       // last error, or null
        public string Label { get; set; }     // the name the player gave it on the site
        public int Chars { get; set; }
    }

    public class Settings
    {
        public string Wow { get; set; }        // the _forever_ folder
        public string Device { get; set; }     // random id of this PC (hex)
        public string Token { get; set; }      // device token, DPAPI-protected (base64)
        public string Name { get; set; }       // the account's display name on the site
        public string Plan { get; set; }
        public bool PlanEnded { get; set; }
        public bool ToldTray { get; set; }
        public string ToldVersion { get; set; } // the newer version we already told about in the tray
        public string InboxEtag { get; set; }   // site requests: last etag, when, how many, slow-down until (unix)
        public long InboxAt { get; set; }
        public int InboxCount { get; set; }
        public long InboxBackoff { get; set; }
        public Dictionary<string, AccountState> Accounts { get; set; }

        public Settings() { Accounts = new Dictionary<string, AccountState>(StringComparer.OrdinalIgnoreCase); }

        public static string DirOverride; // tests only: never the player's real settings
        public static string Dir { get { return DirOverride ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Mastercraft Sync"); } }
        static string FilePath { get { return Path.Combine(Dir, "settings.json"); } }

        public static Settings Load()
        {
            Settings s = null;
            try
            {
                if (File.Exists(FilePath))
                    s = new JavaScriptSerializer().Deserialize<Settings>(File.ReadAllText(FilePath, Encoding.UTF8));
            }
            catch { }
            if (s == null) s = new Settings();
            if (s.Accounts == null) s.Accounts = new Dictionary<string, AccountState>(StringComparer.OrdinalIgnoreCase);
            else s.Accounts = new Dictionary<string, AccountState>(s.Accounts, StringComparer.OrdinalIgnoreCase);
            if (string.IsNullOrEmpty(s.Device) || s.Device.Length < 32)
            {
                s.Device = StableDevice();
                s.Save();
            }
            return s;
        }

        // The same id for this Windows user on this PC, even after a reinstall, so the site sees the same PC, not a new one.
        static string StableDevice()
        {
            string guid = null;
            try
            {
                using (var b = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64))
                using (var k = b.OpenSubKey(@"SOFTWARE\Microsoft\Cryptography"))
                    guid = k == null ? null : k.GetValue("MachineGuid") as string;
            }
            catch { }
            byte[] h;
            if (string.IsNullOrEmpty(guid))
            {
                h = new byte[16];
                using (var r = RandomNumberGenerator.Create()) r.GetBytes(h);
                return Hex(h);
            }
            using (var sha = SHA256.Create()) h = sha.ComputeHash(Encoding.UTF8.GetBytes("Mastercraft Sync device|" + guid + "|" + Environment.UserName));
            return Hex(h).Substring(0, 32);
        }

        readonly object _lock = new object();
        public void Save()
        {
            lock (_lock)
            {
                try
                {
                    Directory.CreateDirectory(Dir);
                    string tmp = FilePath + ".tmp";
                    File.WriteAllText(tmp, new JavaScriptSerializer().Serialize(this), Encoding.UTF8);
                    if (File.Exists(FilePath)) File.Replace(tmp, FilePath, null); else File.Move(tmp, FilePath);
                }
                catch { }
            }
        }

        // The token is sealed to this Windows user on this PC (DPAPI): a copied settings file is useless elsewhere.
        public string GetToken()
        {
            if (string.IsNullOrEmpty(Token)) return null;
            try { return Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(Token), Entropy, DataProtectionScope.CurrentUser)); }
            catch { return null; }
        }
        public void SetToken(string t)
        {
            Token = string.IsNullOrEmpty(t) ? null : Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(t), Entropy, DataProtectionScope.CurrentUser));
        }
        public bool Linked { get { return GetToken() != null; } }
        static readonly byte[] Entropy = Encoding.UTF8.GetBytes("Mastercraft Sync device token");

        // A short log for support (never the token): %APPDATA%\Mastercraft Sync\sync.log
        static readonly object _logLock = new object();
        public static void Log(string m)
        {
            lock (_logLock)
            {
                try
                {
                    Directory.CreateDirectory(Dir);
                    string p = Path.Combine(Dir, "sync.log");
                    if (File.Exists(p) && new FileInfo(p).Length > 256 * 1024) File.Delete(p);
                    File.AppendAllText(p, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "  " + m + Environment.NewLine, Encoding.UTF8);
                }
                catch { }
            }
        }

        public static string Hex(byte[] b)
        {
            var sb = new StringBuilder(b.Length * 2);
            foreach (byte x in b) sb.Append(x.ToString("x2"));
            return sb.ToString();
        }
    }

    public class ApiResult
    {
        public int Status;
        public Dictionary<string, object> Json;
        public string Error;   // network trouble
        public WebHeaderCollection Headers;
        public string Header(string k) { return Headers == null ? null : Headers[k]; }
        public string Get(string k) { object o; return Json != null && Json.TryGetValue(k, out o) && o != null ? Convert.ToString(o, System.Globalization.CultureInfo.InvariantCulture) : null; }
        public bool Ok { get { return Status == 200 && Get("ok") == "True"; } }
        public string Code { get { return Get("code"); } }
    }

    public static class Api
    {
        public const string Site = "https://getmastercraft.com";
        public static string Version = "1.3.3";
        public static string RestBase = Site + "/wp-json/mastercraft/v1"; // tests point it at a local mock
        public const string UpdatePage = "https://getmastercraft.com/sync/"; // 1.3.1: where a newer version is downloaded (the site gives this page; never /ledger/)
        static string Rest(string p) { return RestBase + p; }

        static Api()
        {
            ServicePointManager.SecurityProtocol = (SecurityProtocolType)3072 | (SecurityProtocolType)12288; // TLS 1.2 + 1.3
        }

        static HttpWebRequest Make(string method, string url, Settings s)
        {
            var r = (HttpWebRequest)WebRequest.Create(url);
            r.Method = method;
            r.UserAgent = "MastercraftSync/" + Version + " (Windows)";
            r.Timeout = 60000;
            r.ReadWriteTimeout = 120000;
            r.Headers["X-MC-App"] = Version;
            if (s != null)
            {
                r.Headers["X-MC-Device"] = s.Device;
                string t = s.GetToken();
                if (t != null) { r.Headers["Authorization"] = "Bearer " + t; r.Headers["X-MC-Token"] = t; }
            }
            return r;
        }

        static ApiResult Send(HttpWebRequest r, byte[] body, string type)
        {
            var res = new ApiResult();
            try
            {
                if (body != null)
                {
                    r.ContentType = type;
                    r.ContentLength = body.Length;
                    using (var st = r.GetRequestStream()) st.Write(body, 0, body.Length);
                }
                using (var resp = (HttpWebResponse)r.GetResponse()) Read(resp, res);
            }
            catch (WebException e)
            {
                var resp = e.Response as HttpWebResponse;
                if (resp != null) using (resp) Read(resp, res);
                else res.Error = "No connection to getmastercraft.com.";
            }
            catch (Exception e) { res.Error = e.Message; }
            return res;
        }

        static void Read(HttpWebResponse resp, ApiResult res)
        {
            res.Status = (int)resp.StatusCode;
            res.Headers = resp.Headers;
            if (res.Status == 304) return; // not modified: no body
            using (var rd = new StreamReader(resp.GetResponseStream(), Encoding.UTF8))
            {
                string txt = rd.ReadToEnd();
                if (txt.Length <= 8 * 1024 * 1024)
                    try { res.Json = new JavaScriptSerializer { MaxJsonLength = 8 * 1024 * 1024 }.DeserializeObject(txt) as Dictionary<string, object>; } catch { }
            }
            if (res.Json == null && res.Error == null) res.Error = "The site answered " + res.Status + ".";
        }

        static byte[] Form(Dictionary<string, string> f)
        {
            var sb = new StringBuilder();
            foreach (var kv in f) { if (sb.Length > 0) sb.Append('&'); sb.Append(Uri.EscapeDataString(kv.Key)).Append('=').Append(Uri.EscapeDataString(kv.Value ?? "")); }
            return Encoding.UTF8.GetBytes(sb.ToString());
        }

        public static ApiResult Start(Settings s)
        {
            var f = new Dictionary<string, string>();
            f["device"] = s.Device;
            f["name"] = Environment.MachineName;
            return Send(Make("POST", Rest("/sync/start"), null), Form(f), "application/x-www-form-urlencoded");
        }
        public static ApiResult Poll(string req, string secret)
        {
            var f = new Dictionary<string, string>();
            f["req"] = req; f["secret"] = secret;
            return Send(Make("POST", Rest("/sync/poll"), null), Form(f), "application/x-www-form-urlencoded");
        }
        public static ApiResult Me(Settings s) { return Send(Make("GET", Rest("/sync/me"), s), null, null); }
        public static ApiResult Inbox(Settings s, string etag)
        {
            var r = Make("GET", Rest("/sync/inbox"), s);
            if (!string.IsNullOrEmpty(etag)) r.Headers["If-None-Match"] = "\"" + etag + "\"";
            return Send(r, null, null);
        }
        public static ApiResult Unlink(Settings s) { return Send(Make("POST", Rest("/sync/unlink"), s), new byte[0], "application/x-www-form-urlencoded"); }

        public static ApiResult Upload(Settings s, string account, byte[] gz)
        {
            string b = "----MastercraftSync" + Guid.NewGuid().ToString("N");
            var ms = new MemoryStream();
            Action<string> w = delegate (string t) { byte[] x = Encoding.UTF8.GetBytes(t); ms.Write(x, 0, x.Length); };
            w("--" + b + "\r\nContent-Disposition: form-data; name=\"account\"\r\n\r\n" + account + "\r\n");
            w("--" + b + "\r\nContent-Disposition: form-data; name=\"gz\"\r\n\r\n1\r\n");
            w("--" + b + "\r\nContent-Disposition: form-data; name=\"file\"; filename=\"Mastercraft.lua.gz\"\r\nContent-Type: application/gzip\r\n\r\n");
            ms.Write(gz, 0, gz.Length);
            w("\r\n--" + b + "--\r\n");
            return Send(Make("POST", Rest("/sync/upload"), s), ms.ToArray(), "multipart/form-data; boundary=" + b);
        }
    }

    public static class WowFinder
    {
        public const string DefaultPath = @"D:\World of Warcraft\_forever_";

        // Turn whatever folder the player picked into the _forever_ folder (the one holding WTF\Account).
        public static string Normalize(string p)
        {
            if (string.IsNullOrEmpty(p)) return null;
            try
            {
                p = p.TrimEnd('\\', '/');
                for (int i = 0; i < 4 && !string.IsNullOrEmpty(p); i++)
                {
                    if (Directory.Exists(Path.Combine(p, @"WTF\Account"))) return p;
                    if (Directory.Exists(Path.Combine(p, @"_forever_\WTF\Account"))) return Path.Combine(p, "_forever_");
                    p = Path.GetDirectoryName(p);
                }
            }
            catch { }
            return null;
        }

        public static string Find()
        {
            var tries = new List<string>();
            tries.Add(DefaultPath);
            foreach (string k in new[] { @"SOFTWARE\WOW6432Node\Blizzard Entertainment\World of Warcraft", @"SOFTWARE\Blizzard Entertainment\World of Warcraft" })
            {
                string v = Reg(RegistryHive.LocalMachine, k, "InstallPath");
                if (v != null) { tries.Add(Path.Combine(v, "_forever_")); try { tries.Add(Path.Combine(Path.GetDirectoryName(v.TrimEnd('\\')), "_forever_")); } catch { } }
            }
            foreach (RegistryView view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
            {
                string v = Reg(RegistryHive.LocalMachine, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\World of Warcraft", "InstallLocation", view);
                if (v != null) tries.Add(Path.Combine(v, "_forever_"));
            }
            foreach (var d in DriveInfo.GetDrives())
            {
                try { if (d.DriveType != DriveType.Fixed || !d.IsReady) continue; } catch { continue; }
                string r = d.RootDirectory.FullName;
                foreach (string sub in new[] { "World of Warcraft", @"Games\World of Warcraft", @"Program Files (x86)\World of Warcraft", @"Program Files\World of Warcraft", @"Blizzard\World of Warcraft", @"Battle.net\World of Warcraft", @"Games\Blizzard\World of Warcraft" })
                    tries.Add(Path.Combine(r, sub, "_forever_"));
            }
            foreach (string t in tries) { string n = Normalize(t); if (n != null) return n; }
            return null;
        }

        static string Reg(RegistryHive hive, string key, string name, RegistryView view = RegistryView.Default)
        {
            try
            {
                using (var b = RegistryKey.OpenBaseKey(hive, view))
                using (var k = b.OpenSubKey(key))
                {
                    var v = k == null ? null : k.GetValue(name) as string;
                    return string.IsNullOrEmpty(v) ? null : v;
                }
            }
            catch { return null; }
        }

        // Every WTF\Account\<NAME> that has SavedVariables\Mastercraft.lua.
        // PRIVACY RULE: only the ACCOUNT-level file is ever read or sent. Never scan or upload the per-character
        // files (WTF\Account\<acc>\<server>\<char>\SavedVariables\*): the addon keeps local-only data there that
        // must never leave the PC. The watcher below enforces this too (exactly 3 path parts).
        public static List<string> Accounts(string forever)
        {
            var list = new List<string>();
            if (forever == null) return list;
            try
            {
                foreach (string d in Directory.GetDirectories(Path.Combine(forever, @"WTF\Account")))
                    if (File.Exists(Path.Combine(d, @"SavedVariables\Mastercraft.lua"))) list.Add(Path.GetFileName(d));
            }
            catch { }
            list.Sort(StringComparer.OrdinalIgnoreCase);
            return list;
        }
        public static string FileOf(string forever, string acc) { return Path.Combine(forever, @"WTF\Account", acc, @"SavedVariables\Mastercraft.lua"); }
    }

    // Watches every Mastercraft.lua, waits a few seconds after the game writes it, then sends it (one at a time).
    public class SyncEngine : IDisposable
    {
        public const int SettleMs = 5000;
        readonly Settings _s;
        FileSystemWatcher _w;
        readonly Dictionary<string, DateTime> _due = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
        readonly HashSet<string> _force = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        readonly Queue<string> _queue = new Queue<string>();
        readonly object _lock = new object();
        readonly AutoResetEvent _wake = new AutoResetEvent(false);
        readonly Thread _thread;
        System.Threading.Timer _tick;
        volatile bool _stop;
        public volatile string Busy;               // account being sent now
        public event Action Changed;               // something to redraw (raised on a worker thread)
        public event Action<string, ApiResult> Failed;   // an answer that stops syncing (revoked, plan ended...)

        public SyncEngine(Settings s)
        {
            _s = s;
            _thread = new Thread(Work) { IsBackground = true, Name = "upload" };
            _thread.Start();
            _tick = new System.Threading.Timer(Tick, null, 1000, 1000);
        }

        public List<string> List() { return WowFinder.Accounts(_s.Wow); }

        public void Watch()
        {
            if (_w != null) { _w.EnableRaisingEvents = false; _w.Dispose(); _w = null; }
            if (_s.Wow == null) return;
            string dir = Path.Combine(_s.Wow, @"WTF\Account");
            if (!Directory.Exists(dir)) return;
            _w = new FileSystemWatcher(dir, "Mastercraft.lua");
            _w.IncludeSubdirectories = true;
            _w.NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.CreationTime;
            _w.InternalBufferSize = 32768;
            FileSystemEventHandler h = delegate (object o, FileSystemEventArgs e) { Seen(e.FullPath); };
            _w.Changed += h; _w.Created += h;
            _w.Renamed += delegate (object o, RenamedEventArgs e) { Seen(e.FullPath); };
            _w.Error += delegate { Watch(); };
            _w.EnableRaisingEvents = true;
        }

        void Seen(string full)
        {
            try
            {
                if (!string.Equals(Path.GetFileName(full), "Mastercraft.lua", StringComparison.OrdinalIgnoreCase)) return;
                string rel = full.Substring(Path.Combine(_s.Wow, @"WTF\Account").Length).TrimStart('\\');
                string acc = rel.Split('\\')[0];
                if (!rel.EndsWith(@"SavedVariables\Mastercraft.lua", StringComparison.OrdinalIgnoreCase) || rel.Split('\\').Length != 3) return;
                lock (_lock) _due[acc] = DateTime.UtcNow.AddMilliseconds(SettleMs);
                Raise();
            }
            catch { }
        }

        int _sweep;
        void Tick(object o)
        {
            if (_stop) return;
            var go = new List<string>();
            lock (_lock)
            {
                foreach (var kv in new List<KeyValuePair<string, DateTime>>(_due))
                    if (kv.Value <= DateTime.UtcNow) { go.Add(kv.Key); _due.Remove(kv.Key); }
            }
            foreach (string a in go) Enqueue(a, false);
            // Safety net every 2 minutes: a watcher can miss a write (sleep, network drive...).
            if (++_sweep >= 120) { _sweep = 0; CheckAll(false); }
        }

        public bool Pending(string acc) { lock (_lock) return _due.ContainsKey(acc) || _queue.Contains(acc); }
        // Nothing waiting, nothing being sent.
        public bool Quiet() { lock (_lock) return _due.Count == 0 && _queue.Count == 0 && Busy == null; }
        // An account whose last try did not reach the site.
        public bool AnyError() { foreach (string a in List()) if (State(a).Msg != null) return true; return false; }

        // Queue every account whose file changed since the last upload (or all, with force).
        public void CheckAll(bool force)
        {
            if (!_s.Linked || _s.Wow == null) return;
            foreach (string a in List())
            {
                AccountState st;
                _s.Accounts.TryGetValue(a, out st);
                long mt = 0;
                try { mt = File.GetLastWriteTimeUtc(WowFinder.FileOf(_s.Wow, a)).Ticks; } catch { }
                if (force || st == null || st.Mtime != mt) Enqueue(a, force);
            }
        }

        public void Enqueue(string acc, bool force)
        {
            lock (_lock)
            {
                if (force) _force.Add(acc);
                if (!_queue.Contains(acc)) _queue.Enqueue(acc);
            }
            _wake.Set();
            Raise();
        }

        void Work()
        {
            while (!_stop)
            {
                _wake.WaitOne(5000);
                while (!_stop)
                {
                    string acc; bool force;
                    lock (_lock)
                    {
                        if (_queue.Count == 0) break;
                        acc = _queue.Dequeue();
                        force = _force.Remove(acc);
                    }
                    if (!_s.Linked) continue;
                    Busy = acc; Raise();
                    try { Send(acc, force); } catch (Exception e) { Note(acc, e.Message); }
                    Busy = null; Raise();
                }
            }
        }

        void Send(string acc, bool force)
        {
            string path = WowFinder.FileOf(_s.Wow, acc);
            byte[] raw = null;
            for (int i = 0; i < 8 && raw == null; i++)
            {
                try
                {
                    using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                    {
                        raw = new byte[fs.Length];
                        int n = 0;
                        while (n < raw.Length) { int k = fs.Read(raw, n, raw.Length - n); if (k <= 0) break; n += k; }
                    }
                }
                catch (FileNotFoundException) { return; }
                catch (DirectoryNotFoundException) { return; }
                catch (IOException) { Thread.Sleep(1500); }
            }
            if (raw == null) { Note(acc, "The game is still writing the file. Trying again soon."); Enqueue(acc, force); return; }
            long mt = File.GetLastWriteTimeUtc(path).Ticks;
            string hash;
            using (var sha = SHA1.Create()) hash = Settings.Hex(sha.ComputeHash(raw));
            AccountState st = State(acc);
            if (!force && st.Hash == hash && st.Msg == null) { Settings.Log(acc + ": unchanged, not sent"); st.Mtime = mt; _s.Save(); return; }

            byte[] gz;
            using (var ms = new MemoryStream())
            {
                using (var z = new GZipStream(ms, CompressionMode.Compress, true)) z.Write(raw, 0, raw.Length);
                gz = ms.ToArray();
            }
            Settings.Log("Sending " + acc + " (" + raw.Length + " bytes, " + gz.Length + " gzipped)" + (force ? " [Sync now]" : ""));
            ApiResult r = Api.Upload(_s, acc, gz);
            Settings.Log(acc + ": " + (r.Ok ? "OK, " + r.Get("chars") + " characters" + (r.Get("reqdone") != null ? ", requests done " + r.Get("reqdone") + ", declined " + (r.Get("reqno") ?? "0") : "") :(r.Error ?? (r.Status + " " + r.Code + " " + r.Get("msg")))));
            if (r.Ok)
            {
                st.Hash = hash; st.Mtime = mt; st.Msg = null;
                st.At = DateTimeOffsetNow();
                int c; if (int.TryParse(r.Get("chars"), out c)) st.Chars = c;
                if (_s.PlanEnded) _s.PlanEnded = false;
                _s.Save();
                return;
            }
            if (r.Error != null) { Note(acc, r.Error); RetryLater(acc); return; }
            string code = r.Code;
            if (code == "revoked" || code == "plan_ended" || code == "not_open")
            {
                if (Failed != null) Failed(code, r);
                return;
            }
            if (code == "import") { st.Hash = hash; st.Mtime = mt; } // same file would fail again: wait for the next save
            else RetryLater(acc);
            Note(acc, r.Get("msg") ?? ("The site answered " + r.Status + "."));
        }

        void RetryLater(string acc) { lock (_lock) _due[acc] = DateTime.UtcNow.AddMinutes(2); }

        public AccountState State(string acc)
        {
            AccountState st;
            lock (_s.Accounts)
            {
                if (!_s.Accounts.TryGetValue(acc, out st)) { st = new AccountState(); _s.Accounts[acc] = st; }
            }
            return st;
        }
        void Note(string acc, string msg) { State(acc).Msg = msg; _s.Save(); Raise(); }
        void Raise() { var c = Changed; if (c != null) try { c(); } catch { } }
        public static long DateTimeOffsetNow() { return (long)(DateTime.UtcNow - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalSeconds; }

        public void Dispose()
        {
            _stop = true; _wake.Set();
            if (_tick != null) _tick.Dispose();
            if (_w != null) _w.Dispose();
        }
    }
}
