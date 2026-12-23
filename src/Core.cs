// Mastercraft Sync - settings, site API, WoW folder finder, uploader.
// C# 5 / .NET Framework 4.x (built into Windows 10 and 11), so the app is one small exe with nothing to install.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;
using Microsoft.Win32;

namespace MastercraftSync
{
    // Milliseconds that only ever go up, for waiting times. The time of day can be wrong and is set right while the app runs.
    public static class Clock
    {
        public static long Ms { get { return (long)(Stopwatch.GetTimestamp() * 1000.0 / Stopwatch.Frequency); } }
    }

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
        public int DeviceV { get; set; }       // 2: made at random; 0: maybe by 1.3.3 or older, from a Windows id
        public string Token { get; set; }      // device token, DPAPI-protected (base64)
        public string Name { get; set; }       // the account's display name on the site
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
        static string BackupPath { get { return Path.Combine(Dir, "settings.backup.json"); } } // the file before the last save

        public static Settings Load()
        {
            bool there = File.Exists(FilePath);
            // 1.3.5: a file that is damaged (a power cut) or cannot be read is not taken for "never linked": the copy from
            // before the last save is used, and an unreadable file is never overwritten with empty settings.
            Settings s = ReadFrom(FilePath) ?? ReadFrom(BackupPath);
            if (s == null) s = new Settings { _keepOld = there };
            if (s.Accounts == null) s.Accounts = new Dictionary<string, AccountState>(StringComparer.OrdinalIgnoreCase);
            else s.Accounts = new Dictionary<string, AccountState>(s.Accounts, StringComparer.OrdinalIgnoreCase);
            if (string.IsNullOrEmpty(s.Device) || s.Device.Length < 32)
            {
                s.FreshDevice();
                s.Save();
            }
            return s;
        }

        // null = no such file, or nothing usable in it
        static Settings ReadFrom(string path)
        {
            for (int i = 0; i < 10; i++)
            {
                try
                {
                    if (!File.Exists(path)) return null;
                    return new JavaScriptSerializer().Deserialize<Settings>(File.ReadAllText(path, Encoding.UTF8));
                }
                catch (IOException) { Thread.Sleep(200); }                   // another program (a backup, a virus scan) has it open: a moment later
                catch (UnauthorizedAccessException) { Thread.Sleep(200); }
                catch { return null; }                                       // not JSON
            }
            return null;
        }

        // A random id for this install, saved in the settings; no hardware or Windows id is read. 1.3.3 and older made theirs
        // from a Windows id: such a PC gets a random one when it is linked again (its link key belongs to the old id).
        public void FreshDevice()
        {
            if (DeviceV >= 2 && !string.IsNullOrEmpty(Device) && Device.Length >= 32) return;
            byte[] h = new byte[16];
            using (var r = RandomNumberGenerator.Create()) r.GetBytes(h);
            Device = Hex(h); DeviceV = 2;
        }

        // What we know about one account (made when it is new). The window, the uploads and the timers all ask here.
        public AccountState State(string acc)
        {
            AccountState st;
            lock (Accounts)
            {
                if (!Accounts.TryGetValue(acc, out st)) { st = new AccountState(); Accounts[acc] = st; }
            }
            return st;
        }

        readonly object _lock = new object();
        bool _keepOld; // the settings file exists but could not be read: it stays as it is until this PC is linked again
        public void Save()
        {
            lock (_lock)
            {
                if (_keepOld && string.IsNullOrEmpty(Token)) return;
                for (int i = 0; ; i++)
                {
                    try
                    {
                        Directory.CreateDirectory(Dir);
                        string json;
                        lock (Accounts) json = new JavaScriptSerializer().Serialize(this);
                        string tmp = FilePath + ".tmp";
                        byte[] data = new UTF8Encoding(false).GetBytes(json);
                        using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
                        {
                            fs.Write(data, 0, data.Length);
                            fs.Flush(true); // really on the disk before it takes the place of the old file
                        }
                        if (File.Exists(FilePath)) File.Replace(tmp, FilePath, BackupPath); else File.Move(tmp, FilePath);
                        _keepOld = false; // the file is ours again: from now on everything is saved, above all an unlink
                        return;
                    }
                    catch (Exception e)
                    {
                        if (i >= 4) { Log("Settings not saved: " + e.Message); return; }
                        Thread.Sleep(100);
                    }
                }
            }
        }

        // Unlinked: the sealed key goes from the disk, the copy from before the last save too. If the settings cannot be written (a
        // full disk) the file goes as a whole: else this PC would be linked again at the next start.
        public void ForgetToken()
        {
            SetToken(null); Save();
            foreach (string f in new[] { BackupPath, FilePath + ".tmp" }) try { File.Delete(f); } catch { }
            try { if (File.ReadAllText(FilePath).IndexOf("\"Token\":\"", StringComparison.Ordinal) >= 0) File.Delete(FilePath); } catch { }
        }
        // Linked: what the site got over an older link says nothing about the account this PC is linked to now.
        public void NewLink(string key)
        {
            lock (Accounts) Accounts.Clear();
            InboxEtag = null; InboxCount = 0; InboxAt = InboxBackoff = 0;
            SetToken(key);
        }

        // The token is sealed to this Windows user on this PC (DPAPI): a copied settings file is useless elsewhere.
        // It is unsealed once per start and kept in memory (1.3.5: Windows was asked again for every repaint before).
        string _plain; long _askAgain;
        readonly object _tokenLock = new object();
        public string GetToken()
        {
            lock (_tokenLock)
            {
                if (_plain != null || string.IsNullOrEmpty(Token) || Clock.Ms < _askAgain) return _plain;
                try { _plain = Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(Token), Entropy, DataProtectionScope.CurrentUser)); }
                catch { _askAgain = Clock.Ms + 20000; } // it may work a little later (the PC has just started)
                return _plain;
            }
        }
        public void SetToken(string t)
        {
            lock (_tokenLock)
            {
                _askAgain = 0;
                if (string.IsNullOrEmpty(t)) { Token = null; _plain = null; return; }
                Token = Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(t), Entropy, DataProtectionScope.CurrentUser));
                _plain = t;
            }
        }
        [ScriptIgnore]
        public bool Linked { get { return GetToken() != null; } }
        static readonly byte[] Entropy = Encoding.UTF8.GetBytes("Mastercraft Sync device token");

        // A short log for support (never the token): %APPDATA%\Mastercraft Sync\sync.log. One entry is one line and not endless:
        // a text of the site can never look like a line of the app.
        static readonly object _logLock = new object();
        public static void Log(string m)
        {
            lock (_logLock)
            {
                try
                {
                    m = InboxLua.Clean(m != null && m.Length > 4000 ? m.Substring(0, 4000) + "..." : m, 5000);
                    Directory.CreateDirectory(Dir);
                    string p = Path.Combine(Dir, "sync.log");
                    if (File.Exists(p) && new FileInfo(p).Length > 256 * 1024)
                    {
                        string old = Path.Combine(Dir, "sync.old.log"); // one older part is kept, so the log never grows past 512 KB
                        File.Delete(old); File.Move(p, old);
                    }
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
        public bool Offline;   // no connection could be made: nothing was sent
        public string Key;     // the link key this request was sent with
        public WebHeaderCollection Headers;
        public string Header(string k) { return Headers == null ? null : Headers[k]; }
        public string Get(string k) { object o; return Json != null && Json.TryGetValue(k, out o) && o != null ? Convert.ToString(o, System.Globalization.CultureInfo.InvariantCulture) : null; }
        public bool Ok { get { return Status == 200 && Get("ok") == "True"; } }
        public string Code { get { return Get("code"); } }
        public string Msg { get { string m = Get("msg"); return string.IsNullOrEmpty(m) ? null : InboxLua.Clean(m, 300); } } // a text of the site, for the player
    }

    public static class Api
    {
        public const string Site = "https://getmastercraft.com";
        public static string Version = "1.3.5";
        public static string RestBase = Site + "/wp-json/mastercraft/v1"; // tests point it at a local mock
        public const string UpdatePage = "https://getmastercraft.com/sync/"; // 1.3.1: where a newer version is downloaded (the site gives this page; never /ledger/)
        static string Rest(string p) { return RestBase + p; }
        const int MaxAnswer = 8 * 1024 * 1024;
        // 1.3.5: the TLS version is not set here any more. Windows picks the best one it has (the TargetFramework attribute
        // in Program.cs turns that on); naming TLS 1.3 by hand made the app fail on PCs with a .NET Framework before 4.8.

        // A page of our own site, as a clean address, or null. Nothing else is ever opened in the browser, whatever an answer says.
        public static string OwnPage(string url)
        {
            Uri u, site = new Uri(Site);
            if (string.IsNullOrEmpty(url) || !Uri.TryCreate(url, UriKind.Absolute, out u)) return null;
            return u.Scheme == site.Scheme && string.Equals(u.Host, site.Host, StringComparison.OrdinalIgnoreCase) && u.Port == site.Port && u.UserInfo.Length == 0 ? u.AbsoluteUri : null;
        }

        // The link key is one plain word: it goes into a header of every request.
        public static bool GoodKey(string k) { return k != null && Regex.IsMatch(k, @"^[\x21-\x7e]{1,4096}\z"); }

        static HttpWebRequest Make(string method, string url, Settings s) { return Make(method, url, s == null ? null : s.Device, s == null ? null : s.GetToken()); }
        static HttpWebRequest Make(string method, string url, string device, string key)
        {
            var r = (HttpWebRequest)WebRequest.Create(url);
            r.Method = method;
            r.UserAgent = "MastercraftSync/" + Version + " (Windows)";
            r.Timeout = 60000;
            r.ReadWriteTimeout = 120000;
            r.AllowAutoRedirect = false; // the link key goes to this address only, never on to another one
            r.Headers["X-MC-App"] = Version;
            if (device != null) r.Headers["X-MC-Device"] = device;
            if (key != null) { r.Headers["Authorization"] = "Bearer " + key; r.Headers["X-MC-Token"] = key; }
            return r;
        }

        static ApiResult Send(HttpWebRequest r, byte[] body, string type)
        {
            var res = new ApiResult { Key = r.Headers["X-MC-Token"] };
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
                if (resp != null) { try { using (resp) Read(resp, res); } catch (Exception x) { res.Error = x.Message; } }
                else
                {
                    res.Offline = e.Status == WebExceptionStatus.NameResolutionFailure || e.Status == WebExceptionStatus.ProxyNameResolutionFailure || e.Status == WebExceptionStatus.ConnectFailure;
                    res.Error = e.Status == WebExceptionStatus.TrustFailure || e.Status == WebExceptionStatus.SecureChannelFailure ? "No secure connection to getmastercraft.com. Is the date of this PC right?"
                        : e.Status == WebExceptionStatus.Timeout ? "getmastercraft.com did not answer in time." : "No connection to getmastercraft.com.";
                    Settings.Log("Network: " + e.Status + ", " + (e.InnerException ?? e).Message + " (" + r.RequestUri.AbsolutePath + ")"); // the real reason, for support
                }
            }
            catch (Exception e) { res.Error = e.Message; }
            return res;
        }

        static void Read(HttpWebResponse resp, ApiResult res)
        {
            res.Status = (int)resp.StatusCode;
            res.Headers = resp.Headers;
            if (res.Status == 304) return; // not modified: no body
            using (var st = resp.GetResponseStream())
            using (var ms = new MemoryStream())
            {
                var buf = new byte[16 * 1024]; int n;
                while (ms.Length <= MaxAnswer && (n = st.Read(buf, 0, buf.Length)) > 0) ms.Write(buf, 0, n); // the answers are small: a huge one is not read to the end
                if (ms.Length <= MaxAnswer)
                    try { res.Json = new JavaScriptSerializer { MaxJsonLength = MaxAnswer }.DeserializeObject(Encoding.UTF8.GetString(ms.ToArray()).TrimStart('\uFEFF')) as Dictionary<string, object>; } catch { }
            }
            if (res.Json == null && res.Error == null) res.Error = (res.Status >= 500 ? "The site has a problem right now (" : "The site sent an answer this version does not understand (") + res.Status + ").";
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
            var r = Make("POST", Rest("/sync/start"), null);
            r.Timeout = 20000; // the player waits for it
            return Send(r, Form(f), "application/x-www-form-urlencoded");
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
        // A short wait: the player, or the uninstaller, waits for it, also when the PC is offline. (With the id and the key themselves:
        // the app has forgotten the key by then.)
        public static ApiResult Unlink(string device, string key, int timeoutMs)
        {
            var r = Make("POST", Rest("/sync/unlink"), device, key);
            r.Timeout = timeoutMs; r.ReadWriteTimeout = timeoutMs;
            return Send(r, new byte[0], "application/x-www-form-urlencoded");
        }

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
            var r = Make("POST", Rest("/sync/upload"), s);
            r.Timeout = 180000 + gz.Length / 8; // for sending and answer together: 3 minutes, and the time a big file needs on a slow line (8 KB a second)
            _sending = r;
            // (looked at only now: who unlinks while the file is still being read and packed sends nothing any more)
            try { return s.Linked && s.GetToken() == r.Headers["X-MC-Token"] ? Send(r, ms.ToArray(), "multipart/form-data; boundary=" + b) : new ApiResult(); } finally { _sending = null; }
        }
        // Unlinked (the key is forgotten first) while a file is on its way: it is broken off.
        static volatile HttpWebRequest _sending;
        public static void StopSending() { var r = _sending; if (r != null) r.Abort(); }
    }

    public static class WowFinder
    {
        // Looks for the game when the saved folder is not there. While its drive is missing (an external disk, a slow start of
        // the PC), or only its WTF folder (the player cleaned it, the game makes a new one), the player's folder stays: else an
        // old copy of the game elsewhere would be taken instead.
        public static void Refresh(Settings s, Func<string> find = null)
        {
            string n = Normalize(s.Wow);
            if (n == null)
            {
                try { if (s.Wow != null && (!Directory.Exists(Path.GetPathRoot(s.Wow)) || (!OtherGame(s.Wow) && Directory.Exists(s.Wow) && Directory.GetFiles(s.Wow, "*.exe").Length > 0))) return; } catch { }
                n = (find ?? Find)();
            }
            if (n != null && n != s.Wow) { s.Wow = n; s.Save(); }
        }

        // _retail_, _classic_...: another game of the same family
        static bool OtherGame(string p)
        {
            string n = Path.GetFileName(p);
            return n.StartsWith("_", StringComparison.Ordinal) && n.EndsWith("_", StringComparison.Ordinal) && !n.StartsWith("_forever", StringComparison.OrdinalIgnoreCase);
        }

        // Turn whatever folder the player picked into the _forever_ folder (the one holding WTF\Account).
        public static string Normalize(string p)
        {
            if (string.IsNullOrEmpty(p)) return null;
            try
            {
                p = p.TrimEnd('\\', '/');
                if (p.EndsWith(":", StringComparison.Ordinal)) p += "\\"; // a whole drive: "D:" alone means its current folder
                for (int i = 0; i < 4 && !string.IsNullOrEmpty(p); i++)
                {
                    if (HasAccounts(Path.Combine(p, "_forever_"))) return Path.Combine(p, "_forever_");
                    if (!OtherGame(p) && HasAccounts(p)) return p;
                    p = Path.GetDirectoryName(p);
                }
            }
            catch { }
            return null;
        }

        static bool HasAccounts(string p) { return Directory.Exists(Path.Combine(p, @"WTF\Account")); }

        public static string Find()
        {
            var tries = new List<string>();
            foreach (string k in new[] { @"SOFTWARE\WOW6432Node\Blizzard Entertainment\World of Warcraft", @"SOFTWARE\Blizzard Entertainment\World of Warcraft" })
            {
                string v = Reg(k, "InstallPath");
                if (v != null) { tries.Add(Path.Combine(v, "_forever_")); try { tries.Add(Path.Combine(Path.GetDirectoryName(v.TrimEnd('\\')), "_forever_")); } catch { } }
            }
            foreach (var d in DriveInfo.GetDrives())
            {
                try { if (d.DriveType != DriveType.Fixed || !d.IsReady) continue; } catch { continue; }
                string r = d.RootDirectory.FullName;
                foreach (string sub in new[] { "World of Warcraft", @"Games\World of Warcraft", @"Program Files (x86)\World of Warcraft", @"Program Files\World of Warcraft", @"Blizzard\World of Warcraft", @"Battle.net\World of Warcraft", @"Games\Blizzard\World of Warcraft" })
                    tries.Add(Path.Combine(r, sub, "_forever_"));
            }
            // these places and no other: from a missing _forever_ an old WTF folder next to it would be found
            foreach (string t in tries) try { if (HasAccounts(t)) return t; } catch { }
            return null;
        }

        static string Reg(string key, string name)
        {
            try
            {
                using (var k = Registry.LocalMachine.OpenSubKey(key))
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
        // must never leave the PC. This is the only place that lists files of the addon, and FileOf the only one that names one.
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

    // Work on a background thread. A problem there goes to the log; it must never end the whole app.
    public static class Bg
    {
        public static void Run(Action a) { ThreadPool.QueueUserWorkItem(delegate { Safe(a); }); }
        public static void Safe(Action a) { try { a(); } catch (Exception e) { Settings.Log("Problem: " + e); } }
    }

    // Looks at the time of every Mastercraft.lua every few seconds, waits until the game has left the file alone, then sends it
    // (one at a time). 1.3.5: like the script for Linux. The file watcher of Windows used before kept the WTF folder open: a player
    // could not rename or move it while Sync ran, and it went silent when that folder was deleted.
    public class SyncEngine : IDisposable
    {
        public const int LookMs = 2500, SettleMs = 5000;
        static readonly int[] RetryMin = { 2, 5, 15, 30, 60 }; // minutes between tries while the site has a problem
        readonly Settings _s;
        readonly Dictionary<string, long> _seen = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);          // the time of the file that _due or _retry stands for
        readonly Dictionary<string, long> _due = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);           // (Clock.Ms) the game wrote the file: sent once it is quiet
        readonly Dictionary<string, long> _retry = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);         // (Clock.Ms) the last try failed: next try at
        readonly Dictionary<string, int> _fails = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        readonly HashSet<string> _force = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        readonly Queue<string> _queue = new Queue<string>();
        readonly object _lock = new object();
        readonly AutoResetEvent _wake = new AutoResetEvent(false);
        readonly Random _rnd = new Random();
        readonly Thread _thread;
        System.Threading.Timer _tick;
        volatile bool _stop;
        public volatile string Busy;               // account being sent now
        public event Action Changed;               // something to redraw (raised on a worker thread)
        public event Action Idle;                  // the site took something and nothing more is to be sent right now
        public event Action<string, ApiResult> Failed;   // an answer that stops syncing (revoked, plan ended...)

        public SyncEngine(Settings s)
        {
            _s = s;
            foreach (var st in new List<AccountState>(s.Accounts.Values)) if (st.Msg != null) st.Mtime = 0; // what did not go through before is tried again at the start
            _thread = new Thread(Work) { IsBackground = true, Name = "upload" };
            _thread.Start();
            _tick = new System.Threading.Timer(delegate { Bg.Safe(Tick); }, null, 1000, LookMs);
        }

        public List<string> List() { return WowFinder.Accounts(_s.Wow); }
        // The same for the window, which asks at every repaint: the disk is looked at every 2 seconds at most.
        List<string> _shown; string _shownFor; long _shownAt; bool _there;
        public List<string> Shown()
        {
            if (_shown == null || _shownFor != _s.Wow || Clock.Ms - _shownAt >= 2000)
            {
                _shownFor = _s.Wow; _shown = List(); _shownAt = Clock.Ms;
                _there = _shown.Count > 0 || Directory.Exists(_s.Wow);
            }
            return _shown;
        }
        public bool FolderThere { get { Shown(); return _there; } } // false: its drive is not connected right now, or the game is gone

        // The time of the last write, 0 = no such file right now
        long TimeOf(string acc) { try { var f = new FileInfo(WowFinder.FileOf(_s.Wow, acc)); return f.Exists ? f.LastWriteTimeUtc.Ticks : 0; } catch { return 0; } }

        int _inTick;
        void Tick()
        {
            if (_stop || Interlocked.Exchange(ref _inTick, 1) != 0) return; // a slow disk: never two at a time
            try
            {
                Look();
                var go = new List<string>();
                lock (_lock)
                    foreach (var list in new[] { _due, _retry })
                        foreach (var kv in list)
                            if (kv.Value <= Clock.Ms) go.Add(kv.Key);
                foreach (string a in go) Enqueue(a, false);
            }
            finally { Interlocked.Exchange(ref _inTick, 0); }
        }

        // Every file that is not the one the site has: due once the game has left it alone for 5 seconds. One whose last try failed
        // waits for its next try, unless the game has written it again.
        string _had;
        void Look()
        {
            var list = List();
            string have = string.Join("|", list.ToArray());
            if (have != _had) { _had = have; Raise(); } // a new account, or the folder is back: the window shows it
            if (!_s.Linked) return;
            foreach (string a in list)
            {
                long mt = TimeOf(a), seen;
                if (mt == 0 || State(a).Mtime == mt) continue;
                lock (_lock)
                {
                    if (_queue.Contains(a) || Busy == a) continue;
                    if (_seen.TryGetValue(a, out seen) && seen == mt && (_due.ContainsKey(a) || _retry.ContainsKey(a))) continue;
                    _seen[a] = mt;
                    _due[a] = Clock.Ms + SettleMs;
                    _retry.Remove(a); _fails.Remove(a);
                }
                Raise();
            }
        }

        public bool Pending(string acc) { lock (_lock) return _due.ContainsKey(acc) || _queue.Contains(acc); }
        public bool Writing(string acc) { lock (_lock) return _due.ContainsKey(acc); } // the game wrote the file a moment ago
        // The last try failed: minutes until the next one (at least 1), or 0
        public int RetryIn(string acc) { lock (_lock) { long t; return _retry.TryGetValue(acc, out t) ? Math.Max(1, (int)Math.Ceiling((t - Clock.Ms) / 60000.0)) : 0; } }
        // The game wrote a file a moment ago, or something is being sent.
        public bool Working() { lock (_lock) return _due.Count > 0 || _queue.Count > 0 || Busy != null; }
        // Nothing of that, nothing waits for another try, and there is no write that Look has not seen yet.
        public bool Quiet()
        {
            lock (_lock) if (Working() || _retry.Count > 0) return false;
            foreach (string a in List()) if (State(a).Mtime != TimeOf(a)) return false;
            return true;
        }

        // Every account whose file is not the one the site has, or (force) all of them and at once.
        public void CheckAll(bool force)
        {
            if (!force) { Look(); return; }
            if (_s.Linked) foreach (string a in List()) Enqueue(a, true);
        }

        public void Enqueue(string acc, bool force)
        {
            lock (_lock)
            {
                _due.Remove(acc); _retry.Remove(acc);
                if (force) { _force.Add(acc); _fails.Remove(acc); }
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
                bool did = false, took = false;
                while (!_stop)
                {
                    string acc; bool force;
                    lock (_lock)
                    {
                        if (_queue.Count == 0) break;
                        acc = _queue.Dequeue();
                        force = _force.Remove(acc);
                        if (!_s.Linked) continue;
                        Busy = acc; // inside the lock: there is no moment that looks as if nothing were left to do
                    }
                    did = true; Raise();
                    try { if (Send(acc, force)) took = true; } catch (Exception e) { Settings.Log("Problem: " + e); RetryLater(acc, TimeOf(acc), 0, false); Note(acc, "Something went wrong on this PC, it is in the log."); }
                    Busy = null; Raise();
                }
                var i = Idle; if (took && i != null && !_stop) i();
                if (did) GC.Collect(); // the app does nothing for hours now: the memory that a big file needed goes back to Windows
            }
        }

        // true: the site took the file
        bool Send(string acc, bool force)
        {
            string path = WowFinder.FileOf(_s.Wow, acc), refused = null;
            byte[] raw = null;
            long mt = 0;
            for (int i = 0; i < 8 && raw == null && !_stop; i++)
            {
                if (i > 0) Thread.Sleep(1500);
                try
                {
                    mt = TimeOf(acc); // before reading: a write in between is then seen as a newer file
                    using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                    {
                        var b = new byte[fs.Length];
                        int n = 0, k;
                        while (n < b.Length && (k = fs.Read(b, n, b.Length - n)) > 0) n += k;
                        if (n == b.Length && TimeOf(acc) == mt) raw = b; // else the game wrote it meanwhile: read it again
                    }
                }
                catch (FileNotFoundException) { return false; }
                catch (DirectoryNotFoundException) { return false; }
                catch (IOException) { }
                catch (UnauthorizedAccessException e) { refused = e.Message; }
            }
            if (_stop) return false;
            if (raw == null)
            {
                if (refused != null) Settings.Log(acc + ": " + refused);
                RetryLater(acc, mt, 0, refused == null);
                Note(acc, refused != null ? "Windows did not let the app read Mastercraft.lua." : "Mastercraft.lua is in use right now.");
                return false;
            }
            string hash;
            using (var sha = SHA1.Create()) hash = Settings.Hex(sha.ComputeHash(raw));
            AccountState st = State(acc);
            if (!force && st.Hash == hash && st.Msg == null) { Settings.Log(acc + ": unchanged, not sent"); st.Mtime = mt; _s.Save(); return false; }

            byte[] gz;
            using (var ms = new MemoryStream())
            {
                using (var z = new GZipStream(ms, CompressionMode.Compress, true)) z.Write(raw, 0, raw.Length);
                gz = ms.ToArray();
            }
            Settings.Log("Sending " + acc + " (" + raw.Length + " bytes, " + gz.Length + " gzipped)" + (force ? " [Sync now]" : ""));
            ApiResult r = Api.Upload(_s, acc, gz);
            if (r.Key == null || r.Key != _s.GetToken()) { Settings.Log(acc + ": this PC was unlinked meanwhile"); return false; } // what came of it does not matter any more
            Settings.Log(acc + ": " + (r.Ok ? "OK, " + r.Get("chars") + " characters" + (r.Get("reqdone") != null ? ", requests done " + r.Get("reqdone") + ", declined " + (r.Get("reqno") ?? "0") : "") :(r.Error ?? (r.Status + " " + r.Code + " " + r.Get("msg")))));
            if (r.Ok)
            {
                lock (_lock) { _retry.Remove(acc); _fails.Remove(acc); }
                st.Hash = hash; st.Mtime = mt; st.Msg = null;
                st.At = DateTimeOffsetNow();
                int c; if (int.TryParse(r.Get("chars"), out c)) st.Chars = c;
                _s.Save();
                return true;
            }
            string code = r.Code;
            // This very file will never be taken (not readable, too big): the next one that the game writes is tried.
            if (code == "import" || code == "bad" || r.Status == 413) { st.Hash = hash; st.Mtime = mt; }
            else if (code != "revoked")
            {
                int wait; if (!int.TryParse(r.Header("Retry-After") ?? "", out wait)) wait = r.Status == 429 ? 3600 : 0; // 429: too many uploads in the last hour
                if (code == "plan_ended" || code == "not_open") wait = Math.Max(wait, 3600);
                RetryLater(acc, mt, wait, r.Offline);
            }
            if (code == "plan_ended" || code == "not_open") Note(acc, "The site does not take uploads from this account right now.");
            if (code == "revoked" || code == "plan_ended" || code == "not_open") { _s.Save(); if (Failed != null) Failed(code, r); return false; }
            Note(acc, r.Status == 413 ? "The file is too big for the site." : r.Error ?? r.Msg ?? ("The site answered " + r.Status + "."));
            return false;
        }

        // Without a connection (nothing was sent) and for a file in use: again after 2 minutes. When the site has a problem: after 2, 5,
        // 15, 30, then every 60 minutes, or later when it asks for more. Up to a fifth longer, so that not all PCs come back in the
        // same second. A new save of the game and "Sync now" do not wait.
        void RetryLater(string acc, long mt, int askedSec, bool steady)
        {
            lock (_lock)
            {
                int n; _fails.TryGetValue(acc, out n);
                if (!steady) _fails[acc] = n + 1;
                _seen[acc] = mt;
                _retry[acc] = Clock.Ms + (long)((steady ? RetryMin[0] : RetryMinutes(n, askedSec)) * 60000 * (1 + _rnd.NextDouble() * .2));
            }
        }
        public static double RetryMinutes(int failsBefore, int askedSec) { return Math.Max(RetryMin[Math.Min(failsBefore, RetryMin.Length - 1)], Math.Min(askedSec, 6 * 3600) / 60.0); }

        public AccountState State(string acc) { return _s.State(acc); }
        void Note(string acc, string msg) { State(acc).Msg = msg; _s.Save(); Raise(); }
        void Raise() { var c = Changed; if (c != null) try { c(); } catch { } }
        public static long DateTimeOffsetNow() { return (long)(DateTime.UtcNow - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalSeconds; }

        public void Dispose()
        {
            _stop = true; _wake.Set();
            if (_tick != null) _tick.Dispose();
        }
    }
}
