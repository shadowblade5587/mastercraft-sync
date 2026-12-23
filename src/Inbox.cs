// Mastercraft Sync - craft requests: how many are open on the site, and into the game when something there reads them.
// The site's open requests come down as JSON and are written, as Lua, to
//   WTF\Account\<X>\SavedVariables\Mastercraft_Inbox.lua
// the SavedVariables file of the small Mastercraft_Inbox addon. Rules:
// - Without that addon in the AddOns folder nothing is written there, and no running programs are looked at (1.3.5: Mastercraft
//   comes without it since 2.1.0, so for most players nobody would read the file).
// - Mastercraft.lua is NEVER written: it is only ever read (and sent) by SyncEngine.
// - Nothing is written while WoW Forever runs (WoW rewrites its SavedVariables on logout).
// - Every text from the site goes through a strict check and our own Lua serializer.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace MastercraftSync
{
    // "The game is open" = a program is running that has the name of one of the exe files in the _forever_ folder
    // (Wow.exe, BlizzardError.exe). 1.3.5: only names are compared, no other program is opened or looked into. Another
    // WoW version with the same exe name counts too: the file then simply waits until that one is closed as well.
    public static class WowProc
    {
        public static bool Running(string forever)
        {
            if (string.IsNullOrEmpty(forever)) return false;
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            try { foreach (string exe in Directory.GetFiles(forever, "*.exe")) names.Add(Path.GetFileNameWithoutExtension(exe)); }
            catch (DirectoryNotFoundException) { return false; }
            catch { return true; } // cannot tell: be careful, do not write
            if (names.Count == 0) return false;
            Process[] all;
            try { all = Process.GetProcesses(); } catch { return true; }
            bool found = false;
            foreach (var p in all)
            {
                try { if (!found && names.Contains(p.ProcessName)) found = true; } catch { } // it has just ended
                p.Dispose();
            }
            return found;
        }
    }

    // The site's JSON -> checked -> Lua text. Anything that does not pass the checks is dropped, never "fixed up" into code.
    public static class InboxLua
    {
        public const int MaxChars = 50, MaxReqs = 30, MaxName = 48, MaxRecipe = 80, MaxNote = 140, MaxCharName = 25;
        static readonly Regex KeyRx = new Regex(@"^[0-9]{9,11}-[0-9a-f]{8}\z", RegexOptions.CultureInvariant);
        static readonly Regex GuidRx = new Regex(@"^Player-[0-9]{1,6}-[0-9A-F]{8}\z", RegexOptions.CultureInvariant);
        static readonly Regex SlugRx = new Regex(@"^[a-z0-9-]{3,80}\z", RegexOptions.CultureInvariant);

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
            sb.Append(Head);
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
            sb.Append(Tail);
            return sb.ToString();
        }
        const string Head = "\nMastercraftInbox = {\n", Tail = "\t},\n}\n";
        // Is this a whole file of ours? After a power cut it can have the right size and hold only zeros.
        public static bool Whole(string lua) { return lua != null && lua.StartsWith(Head, StringComparison.Ordinal) && lua.EndsWith(Tail, StringComparison.Ordinal); }
        // (\z, not $: that one lets a line break at the end through, and with it no request could be made any more)
        public static bool GoodEtag(string e) { return e != null && Regex.IsMatch(e, @"^[0-9a-f]{8,64}\z"); }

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

    // Fetches the inbox (with If-None-Match). With the small addon in the game it is written to every account folder, only while WoW
    // is closed. 1.3.5: nothing is written for players without requests, and the list of running programs is looked at only right
    // before a write and while a changed list waits for the game to close (before: every 5 seconds, all day).
    public class InboxSync : IDisposable
    {
        public const string FileName = "Mastercraft_Inbox.lua";
        const int EveryMs = 15 * 60 * 1000;
        readonly Settings _s;
        readonly SyncEngine _engine;
        readonly object _gate = new object();
        System.Threading.Timer _watch, _every;
        const string Every = "every 15 min";
        long _after;                         // (Clock.Ms, 0 = no) fetch once the uploads are done: app start, a save of the game, Sync now
        long _got;                           // (Clock.Ms) the last good answer
        int _looks, _inWatch, _refused;
        volatile bool _stop;
        public volatile bool Waiting;        // the site has news, the game is open: written when it closes
        public bool Blocked { get { return _refused > 0; } } // Windows or another program refused the last write into the game's folder
        public volatile bool GameReads;      // the small addon Mastercraft_Inbox is in the game's AddOns folder (as last seen: the window asks at every repaint)
        public volatile bool Seen;           // the window is open: the number in it is kept up to date
        bool Reads() { return GameReads = _s.Wow != null && Directory.Exists(Path.Combine(_s.Wow, @"Interface\AddOns\Mastercraft_Inbox")); }
        public event Action Changed;
        public event Action<string, ApiResult> Failed;

        public static string CachePath { get { return Path.Combine(Settings.Dir, "inbox.lua"); } }

        public InboxSync(Settings s, SyncEngine engine)
        {
            _s = s; _engine = engine;
            Reads();
            _engine.Idle += AfterUploads;
            AfterUploads(); // app start: once the first uploads are through
            _watch = new System.Threading.Timer(delegate { Bg.Safe(Watch); }, null, 3000, 5000);
            _every = new System.Threading.Timer(delegate { if (Reads() || Seen) Run(Every); }, null, EveryMs, EveryMs); // for the game, and while the window is open
        }

        public void AfterUploads() { Interlocked.Exchange(ref _after, Clock.Ms); }
        // The window was opened, or the player is back at it (maybe from the site, where a request was just answered): an answer older
        // than a minute is asked for again.
        public void Opened() { long got = Interlocked.Read(ref _got); if (Interlocked.Read(ref _after) == 0 && (got == 0 || Clock.Ms - got > 60000)) AfterUploads(); }

        void Watch()
        {
            if (Interlocked.Exchange(ref _inWatch, 1) != 0) return; // the last round is still busy
            try { Look(); } finally { _inWatch = 0; }
        }
        void Look()
        {
            if (_stop || !_s.Linked || _s.Wow == null) return;
            long a = Interlocked.Read(ref _after);
            if (a == 0)
            {
                // Is the game closed now? Every 5 seconds around one of its saves (it may be closing), else every 30 seconds.
                if (!Waiting || (!_engine.Working() && ++_looks % 6 != 0) || (Reads() && WowProc.Running(_s.Wow))) return;
                if (GameReads) Settings.Log("WoW closed");
                Waiting = false; Raise(); AfterUploads();
                return;
            }
            // Give the engine time to see the save of the log out, then wait until every upload is through: the site has to know which
            // requests are done. For what waits for another try a minute at most: one file that the site refuses must not keep all
            // requests out of the game.
            long age = Clock.Ms - a;
            if (age < SyncEngine.SettleMs + 3000 || _engine.Working() || (age < 60000 && !_engine.Quiet())) return;
            Interlocked.Exchange(ref _after, 0);
            if (!Run("after the uploads")) Interlocked.CompareExchange(ref _after, a, 0); // one from before the last save is still on its way: once more after it
        }

        // false: another fetch is on its way
        public bool Run(string why)
        {
            if (_stop) return true;
            if (!Monitor.TryEnter(_gate)) return false;
            try { RunLocked(why); }
            catch (Exception e) { Settings.Log("Inbox: " + e.Message); }
            finally { Monitor.Exit(_gate); }
            return true;
        }

        void RunLocked(string why)
        {
            if (!_s.Linked || _s.Wow == null) return;
            long now = SyncEngine.DateTimeOffsetNow();
            if (_s.InboxBackoff > now && _s.InboxBackoff - now <= 6 * 3600) return; // further away than we ever wait: the date of the PC was wrong then
            var accounts = WowFinder.Accounts(_s.Wow);
            if (accounts.Count == 0) return;
            string cached = null;
            try { if (File.Exists(CachePath)) cached = File.ReadAllText(CachePath, new UTF8Encoding(false)); } catch { }
            if (!InboxLua.Whole(cached)) cached = null; // none, or damaged: all of it is asked for again
            ApiResult r = Api.Inbox(_s, cached != null ? _s.InboxEtag : null);
            if (r.Key == null || r.Key != _s.GetToken()) return; // unlinked meanwhile, or an answer to an older link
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
                bool kept = SaveCache(lua); // the etag stands for the copy we keep: no copy, no etag
                _s.InboxEtag = kept && InboxLua.GoodEtag(etag) ? etag : null;
                _s.InboxCount = n;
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
            Interlocked.Exchange(ref _got, Clock.Ms);
            _s.InboxBackoff = 0;
            // The folder refused the file twice in a row: not every 15 minutes again, only after a save, Sync now or a start.
            if (_refused >= 2 && why == Every) { _s.Save(); Raise(); return; }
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

        static bool SaveCache(string lua)
        {
            try
            {
                Directory.CreateDirectory(Settings.Dir);
                string tmp = CachePath + ".tmp";
                File.WriteAllText(tmp, lua, new UTF8Encoding(false));
                if (File.Exists(CachePath)) File.Replace(tmp, CachePath, null); else File.Move(tmp, CachePath);
                return true;
            }
            catch (Exception e) { Settings.Log("Inbox: could not keep a copy: " + e.Message); return false; }
        }

        // The same inbox in every account folder (the requests belong to the site user, not to one WoW account).
        void WriteAll(List<string> accounts, string lua)
        {
            if (!Reads()) { _refused = 0; Waiting = false; _s.InboxAt = 0; _s.Save(); Raise(); return; } // nobody there would read it
            byte[] data = new UTF8Encoding(false).GetBytes(lua);
            int wrote = 0, same = 0, refused = 0;
            bool any = HasRequests(lua), open = false;
            foreach (string acc in accounts)
            {
                string dir = Path.Combine(_s.Wow, @"WTF\Account", acc, "SavedVariables");
                string target = Path.Combine(dir, FileName);
                if (!string.Equals(Path.GetFileName(target), FileName, StringComparison.Ordinal)) continue; // never anything else
                try
                {
                    // the same already, or no requests and none in the game either: no file is made for nothing
                    if (File.Exists(target) ? Same(File.ReadAllBytes(target), data) || (!any && !HasRequests(File.ReadAllText(target, Encoding.UTF8))) : !any) { same++; continue; }
                    if (WowProc.Running(_s.Wow)) { open = true; if (!Waiting) Settings.Log("Inbox: WoW is open, written when it closes"); break; }
                    string tmp = Path.Combine(dir, FileName + ".mcsync-tmp");
                    File.WriteAllBytes(tmp, data);
                    if (File.Exists(target)) File.Replace(tmp, target, null); else File.Move(tmp, target);
                    wrote++;
                }
                catch (Exception e)
                {
                    refused++;
                    Settings.Log("Inbox: could not write " + acc + ": " + e.Message);
                    try { File.Delete(Path.Combine(dir, FileName + ".mcsync-tmp")); } catch { }
                }
            }
            Waiting = open;
            if (refused > 0) _refused++; else if (!open) { _refused = 0; _s.InboxAt = SyncEngine.DateTimeOffsetNow(); }
            _s.Save();
            if (wrote > 0) Settings.Log("Inbox written to " + wrote + (wrote == 1 ? " account" : " accounts") + (same > 0 ? " (" + same + " already up to date)" : ""));
            Raise();
        }

        static bool HasRequests(string lua) { return lua.IndexOf("[\"k\"] = ", StringComparison.Ordinal) >= 0; } // written the same way by us and by the game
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
