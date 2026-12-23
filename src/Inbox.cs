// Mastercraft Sync - craft requests from the site into the game (1.1.0).
// The site's open requests come down as JSON and are written, as Lua, to
//   WTF\Account\<X>\SavedVariables\Mastercraft_Inbox.lua
// the SavedVariables file of the small Mastercraft_Inbox addon. Rules:
// - Mastercraft.lua is NEVER written: it is only ever read (and sent) by SyncEngine.
// - Nothing is written while WoW Forever runs (WoW rewrites its SavedVariables on logout).
// - Every text from the site goes through a strict check and our own Lua serializer.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace MastercraftSync
{
    // "WoW is running" = a process whose exe lives inside the _forever_ folder (not a guess by the name Wow.exe).
    public static class WowProc
    {
        const uint QueryLimited = 0x1000; // PROCESS_QUERY_LIMITED_INFORMATION: no admin needed, works across 32/64 bit

        [DllImport("kernel32.dll", SetLastError = true)] static extern IntPtr OpenProcess(uint access, bool inherit, int pid);
        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)] static extern bool QueryFullProcessImageName(IntPtr h, int flags, StringBuilder name, ref int size);
        [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);

        public static string ImagePath(int pid)
        {
            IntPtr h = OpenProcess(QueryLimited, false, pid);
            if (h == IntPtr.Zero) return null;
            try
            {
                var sb = new StringBuilder(1024);
                int n = sb.Capacity;
                return QueryFullProcessImageName(h, 0, sb, ref n) ? sb.ToString(0, n) : null;
            }
            finally { CloseHandle(h); }
        }

        public static bool Running(string forever)
        {
            if (string.IsNullOrEmpty(forever)) return false;
            string root;
            try { root = Path.GetFullPath(forever).TrimEnd('\\') + "\\"; } catch { return false; }
            Process[] all;
            try { all = Process.GetProcesses(); } catch { return true; } // cannot tell: be careful, do not write
            bool found = false;
            foreach (var p in all)
            {
                try
                {
                    if (found || p.Id == 0 || p.Id == 4) continue;
                    // 1.3.4: only the game's own process names are looked at more closely; no other program is opened
                    string pn = p.ProcessName;
                    if (!pn.StartsWith("wow", StringComparison.OrdinalIgnoreCase) && !pn.StartsWith("BlizzardError", StringComparison.OrdinalIgnoreCase)) continue;
                    string path = ImagePath(p.Id);
                    if (path != null) { if (path.StartsWith(root, StringComparison.OrdinalIgnoreCase)) found = true; }
                    // the path could not be read (protected process): a WoW-looking name counts as running, to be safe
                    else if (p.ProcessName.StartsWith("wow", StringComparison.OrdinalIgnoreCase)) found = true;
                }
                catch { }
                finally { p.Dispose(); }
            }
            return found;
        }
    }

    // The site's JSON -> checked -> Lua text. Anything that does not pass the checks is dropped, never "fixed up" into code.
    public static class InboxLua
    {
        public const int MaxChars = 50, MaxReqs = 30, MaxName = 48, MaxRecipe = 80, MaxNote = 140, MaxCharName = 25;
        static readonly Regex KeyRx = new Regex(@"^[0-9]{9,11}-[0-9a-f]{8}$", RegexOptions.CultureInvariant);
        static readonly Regex GuidRx = new Regex(@"^Player-[0-9]{1,6}-[0-9A-F]{8}$", RegexOptions.CultureInvariant);
        static readonly Regex SlugRx = new Regex(@"^[a-z0-9-]{3,80}$", RegexOptions.CultureInvariant);

        public class Req { public string K, N, R, X; public long T, S; }
        public class Char { public string Guid, Name, Slug; public List<Req> Reqs = new List<Req>(); }

        // null = the answer is not something we understand: keep the file we have.
        public static List<Char> Read(Dictionary<string, object> json, out long at)
        {
            at = 0;
            if (json == null) return null;
            long v;
            object o;
            if (json.TryGetValue("v", out o) && (!Int(o, out v) || v != 1)) return null; // a newer format: wait for a newer app
            if (json.TryGetValue("at", out o)) Int(o, out at);
            var list = new List<Char>();
            if (!json.TryGetValue("chars", out o) || o == null) return list;
            if (o is IList && ((IList)o).Count == 0) return list; // [] from PHP = empty
            var chars = o as Dictionary<string, object>;
            if (chars == null) return null;
            foreach (var kv in chars)
            {
                if (list.Count >= MaxChars) break;
                if (kv.Key == null || !GuidRx.IsMatch(kv.Key)) continue;
                var cd = kv.Value as Dictionary<string, object>;
                if (cd == null) continue;
                var c = new Char { Guid = kv.Key, Name = Clean(Str(cd, "name"), MaxCharName), Slug = Str(cd, "slug") };
                if (c.Slug == null || !SlugRx.IsMatch(c.Slug)) c.Slug = "";
                object ro;
                var reqs = cd.TryGetValue("reqs", out ro) ? ro as IList : null; // the JSON reader gives object[]
                var seen = new HashSet<string>(StringComparer.Ordinal);
                if (reqs != null)
                    foreach (object x in reqs)
                    {
                        var rd = x as Dictionary<string, object>;
                        if (rd == null) continue;
                        var r = new Req { K = Str(rd, "k"), N = Clean(Str(rd, "n"), MaxName), R = Clean(Str(rd, "r"), MaxRecipe), X = Clean(Str(rd, "x"), MaxNote) };
                        if (r.K == null || !KeyRx.IsMatch(r.K) || !seen.Add(r.K)) continue;
                        object t, s;
                        if (!rd.TryGetValue("t", out t) || !Int(t, out r.T) || r.T <= 0) continue;
                        if (!rd.TryGetValue("s", out s) || !Int(s, out r.S) || r.S < 0 || r.S > int.MaxValue) r.S = 0;
                        if (r.N.Length == 0 || r.R.Length == 0) continue;
                        c.Reqs.Add(r);
                    }
                if (c.Reqs.Count > MaxReqs) c.Reqs.RemoveRange(0, c.Reqs.Count - MaxReqs); // oldest first: keep the newest
                list.Add(c);
            }
            return list;
        }

        public static string Lua(List<Char> chars, long at)
        {
            var sb = new StringBuilder();
            sb.Append("\nMastercraftInbox = {\n");
            sb.Append("\t[\"v\"] = 1,\n");
            sb.Append("\t[\"at\"] = ").Append(at.ToString(CultureInfo.InvariantCulture)).Append(",\n");
            sb.Append("\t[\"chars\"] = {\n");
            foreach (var c in chars)
            {
                sb.Append("\t\t[").Append(Q(c.Guid)).Append("] = {\n");
                sb.Append("\t\t\t[\"name\"] = ").Append(Q(c.Name)).Append(",\n");
                sb.Append("\t\t\t[\"slug\"] = ").Append(Q(c.Slug)).Append(",\n");
                sb.Append("\t\t\t[\"reqs\"] = {\n");
                foreach (var r in c.Reqs)
                {
                    sb.Append("\t\t\t\t{\n");
                    sb.Append("\t\t\t\t\t[\"k\"] = ").Append(Q(r.K)).Append(",\n");
                    sb.Append("\t\t\t\t\t[\"t\"] = ").Append(r.T.ToString(CultureInfo.InvariantCulture)).Append(",\n");
                    sb.Append("\t\t\t\t\t[\"n\"] = ").Append(Q(r.N)).Append(",\n");
                    sb.Append("\t\t\t\t\t[\"r\"] = ").Append(Q(r.R)).Append(",\n");
                    sb.Append("\t\t\t\t\t[\"s\"] = ").Append(r.S.ToString(CultureInfo.InvariantCulture)).Append(",\n");
                    sb.Append("\t\t\t\t\t[\"x\"] = ").Append(Q(r.X)).Append(",\n");
                    sb.Append("\t\t\t\t},\n");
                }
                sb.Append("\t\t\t},\n");
                sb.Append("\t\t},\n");
            }
            sb.Append("\t},\n");
            sb.Append("}\n");
            return sb.ToString();
        }

        public static int Count(List<Char> chars) { int n = 0; foreach (var c in chars) n += c.Reqs.Count; return n; }

        // A Lua string literal: only " and \ are special; every control character becomes \ddd (never a raw newline).
        public static string Q(string s)
        {
            var sb = new StringBuilder(s.Length + 2);
            sb.Append('"');
            foreach (char ch in s)
            {
                if (ch == '\\') sb.Append("\\\\");
                else if (ch == '"') sb.Append("\\\"");
                else if (ch < 0x20 || ch == 0x7f) sb.Append('\\').Append(((int)ch).ToString("000", CultureInfo.InvariantCulture));
                else sb.Append(ch);
            }
            return sb.Append('"').ToString();
        }

        // No control or format characters, no lone surrogates, single spaces, at most max characters (whole letters only).
        public static string Clean(string s, int max)
        {
            if (string.IsNullOrEmpty(s)) return "";
            var sb = new StringBuilder(s.Length);
            bool space = false;
            for (int i = 0; i < s.Length; i++)
            {
                char ch = s[i];
                if (char.IsHighSurrogate(ch))
                {
                    if (i + 1 < s.Length && char.IsLowSurrogate(s[i + 1])) { sb.Append(ch).Append(s[i + 1]); i++; space = false; }
                    continue;
                }
                if (char.IsLowSurrogate(ch)) continue;
                var cat = char.GetUnicodeCategory(ch);
                if (char.IsWhiteSpace(ch) || cat == UnicodeCategory.Control) { if (!space && sb.Length > 0) sb.Append(' '); space = true; continue; }
                if (cat == UnicodeCategory.Format || cat == UnicodeCategory.LineSeparator || cat == UnicodeCategory.ParagraphSeparator || cat == UnicodeCategory.OtherNotAssigned) continue;
                sb.Append(ch); space = false;
            }
            string t = sb.ToString().Trim();
            var si = new StringInfo(t);
            if (si.LengthInTextElements > max) t = si.SubstringByTextElements(0, max).TrimEnd();
            return t;
        }

        static string Str(Dictionary<string, object> d, string k) { object o; return d.TryGetValue(k, out o) ? o as string : null; }

        static bool Int(object o, out long v)
        {
            v = 0;
            if (o is int) { v = (int)o; return true; }
            if (o is long) { v = (long)o; return true; }
            if (o is decimal) { decimal d = (decimal)o; if (d != decimal.Truncate(d) || d > long.MaxValue || d < long.MinValue) return false; v = (long)d; return true; }
            return false;
        }
    }

    // Fetches the inbox (with If-None-Match) and writes it to every account folder, only while WoW is closed.
    public class InboxSync : IDisposable
    {
        public const string FileName = "Mastercraft_Inbox.lua";
        const int EveryMs = 15 * 60 * 1000;
        readonly Settings _s;
        readonly SyncEngine _engine;
        readonly object _gate = new object();
        System.Threading.Timer _watch, _every;
        bool _wasRunning;
        DateTime _after = DateTime.MinValue; // run once the uploads are done (after WoW closed, app start, Sync now)
        volatile bool _stop;
        public volatile bool WowRunning;
        public volatile bool Waiting;        // the site has news, the game is open: written when it closes
        public event Action Changed;
        public event Action<string, ApiResult> Failed;

        public static string CachePath { get { return Path.Combine(Settings.Dir, "inbox.lua"); } }

        public InboxSync(Settings s, SyncEngine engine)
        {
            _s = s; _engine = engine;
            _after = DateTime.UtcNow; // app start: once the first uploads are through
            _watch = new System.Threading.Timer(Watch, null, 3000, 5000);
            _every = new System.Threading.Timer(delegate { Run("every 15 min"); }, null, EveryMs, EveryMs);
        }

        public void AfterUploads() { lock (_gate) _after = DateTime.UtcNow; }

        void Watch(object o)
        {
            if (_stop) return;
            bool run = WowProc.Running(_s.Wow);
            if (run != WowRunning) { WowRunning = run; Raise(); }
            if (_wasRunning && !run) { Settings.Log("WoW closed"); lock (_gate) _after = DateTime.UtcNow; }
            _wasRunning = run;
            DateTime a; lock (_gate) a = _after;
            if (a == DateTime.MinValue || run) return;
            // give the watcher time to see the logout write, then wait until every upload is through
            if ((DateTime.UtcNow - a).TotalMilliseconds < SyncEngine.SettleMs + 3000 || !_engine.Quiet()) return;
            lock (_gate) _after = DateTime.MinValue;
            if (_engine.AnyError()) { Settings.Log("Inbox: an upload did not go through, not fetched now (the site may not know the Done ones yet)"); return; }
            Run("after the uploads");
        }

        public void Run(string why)
        {
            if (_stop || !Monitor.TryEnter(_gate)) return;
            try { RunLocked(why); }
            catch (Exception e) { Settings.Log("Inbox: " + e.Message); }
            finally { Monitor.Exit(_gate); }
        }

        void RunLocked(string why)
        {
            if (!_s.Linked || _s.Wow == null) return;
            if (_s.PlanEnded && _s.InboxCount == 0 && !Waiting) return; // the plan ended and the game already has an empty inbox
            long now = SyncEngine.DateTimeOffsetNow();
            if (_s.InboxBackoff > now) return;
            var accounts = WowFinder.Accounts(_s.Wow);
            if (accounts.Count == 0) return;
            if (WowProc.Running(_s.Wow)) { WowRunning = true; Raise(); return; }
            if (_s.PlanEnded) { EmptyAll(accounts, now); return; }

            string cached = null;
            try { if (File.Exists(CachePath)) cached = File.ReadAllText(CachePath, new UTF8Encoding(false)); } catch { }
            ApiResult r = Api.Inbox(_s, cached != null ? _s.InboxEtag : null);
            string lua;
            if (r.Status == 304 && cached != null) lua = cached;
            else if (r.Ok)
            {
                long at;
                var chars = InboxLua.Read(r.Json, out at);
                if (chars == null) { Settings.Log("Inbox: an answer this version does not understand, kept the old one"); return; }
                lua = InboxLua.Lua(chars, at > 0 ? at : now);
                int n = InboxLua.Count(chars);
                string etag = r.Get("etag") ?? Unquote(r.Header("ETag"));
                _s.InboxEtag = etag != null && Regex.IsMatch(etag, "^[0-9a-f]{8,64}$") ? etag : null;
                _s.InboxCount = n;
                SaveCache(lua);
                Settings.Log("Inbox (" + why + "): " + n + (n == 1 ? " request" : " requests") + " for " + chars.Count + (chars.Count == 1 ? " character" : " characters"));
            }
            else if (r.Code == "plan_ended" || r.Code == "revoked")
            {
                if (r.Code == "plan_ended") EmptyAll(accounts, now);
                var f = Failed; if (f != null) f(r.Code, r);
                return;
            }
            else if (r.Status == 429)
            {
                long wait = 0; long.TryParse(r.Header("Retry-After") ?? "", out wait);
                _s.InboxBackoff = now + Math.Max(15 * 60, Math.Min(wait, 6 * 3600));
                _s.Save();
                Settings.Log("Inbox: the site asked to slow down, next try after " + (_s.InboxBackoff - now) / 60 + " min");
                return;
            }
            else { Settings.Log("Inbox: " + (r.Error ?? (r.Status + " " + r.Code)) + ", kept the old one"); return; }
            _s.InboxBackoff = 0;
            WriteAll(accounts, lua);
        }

        // The site said plan_ended (an older site): the requests leave the game too.
        void EmptyAll(List<string> accounts, long now)
        {
            string lua = InboxLua.Lua(new List<InboxLua.Char>(), now);
            _s.InboxEtag = null; _s.InboxCount = 0;
            SaveCache(lua);
            WriteAll(accounts, lua);
            Settings.Log("Inbox: the site closed the requests, emptied");
        }

        void SaveCache(string lua)
        {
            try
            {
                Directory.CreateDirectory(Settings.Dir);
                string tmp = CachePath + ".tmp";
                File.WriteAllText(tmp, lua, new UTF8Encoding(false));
                if (File.Exists(CachePath)) File.Replace(tmp, CachePath, null); else File.Move(tmp, CachePath);
            }
            catch { }
        }

        // The same inbox in every account folder (the requests belong to the site user, not to one WoW account).
        void WriteAll(List<string> accounts, string lua)
        {
            byte[] data = new UTF8Encoding(false).GetBytes(lua);
            int wrote = 0, same = 0;
            Waiting = false;
            foreach (string acc in accounts)
            {
                string dir = Path.Combine(_s.Wow, @"WTF\Account", acc, "SavedVariables");
                string target = Path.Combine(dir, FileName);
                if (!string.Equals(Path.GetFileName(target), FileName, StringComparison.Ordinal)) continue; // never anything else
                try
                {
                    if (File.Exists(target) && Same(File.ReadAllBytes(target), data)) { same++; continue; }
                    if (WowProc.Running(_s.Wow)) { Waiting = true; Settings.Log("Inbox: WoW started, the rest waits for it to close"); break; }
                    string tmp = Path.Combine(dir, FileName + ".mcsync-tmp");
                    File.WriteAllBytes(tmp, data);
                    if (File.Exists(target)) File.Replace(tmp, target, null); else File.Move(tmp, target);
                    wrote++;
                }
                catch (Exception e)
                {
                    Settings.Log("Inbox: could not write " + acc + ": " + e.Message);
                    try { File.Delete(Path.Combine(dir, FileName + ".mcsync-tmp")); } catch { }
                }
            }
            if (!Waiting) _s.InboxAt = SyncEngine.DateTimeOffsetNow();
            _s.Save();
            if (wrote > 0) Settings.Log("Inbox written to " + wrote + (wrote == 1 ? " account" : " accounts") + (same > 0 ? " (" + same + " already up to date)" : ""));
            Raise();
        }

        static bool Same(byte[] a, byte[] b)
        {
            if (a.Length != b.Length) return false;
            for (int i = 0; i < a.Length; i++) if (a[i] != b[i]) return false;
            return true;
        }
        static string Unquote(string e) { if (e == null) return null; e = e.Trim(); if (e.StartsWith("W/")) e = e.Substring(2); return e.Trim('"'); }
        void Raise() { var c = Changed; if (c != null) try { c(); } catch { } }

        public void Dispose()
        {
            _stop = true;
            if (_watch != null) _watch.Dispose();
            if (_every != null) _every.Dispose();
        }
    }
}
