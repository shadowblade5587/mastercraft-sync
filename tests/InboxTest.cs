// Tests for the 1.1.0 inbox (craft requests from the site into the game). Build + run: tests\run-tests.ps1
// Everything happens in a temp folder: a fake _forever_ folder, its own settings folder and a mock site on 127.0.0.1.
// The player's real settings and WoW folder are never touched.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using MastercraftSync;

static class InboxTest
{
    static int _pass, _fail;
    internal static void Ok(bool c, string what) { if (c) _pass++; else { _fail++; Console.WriteLine("  FAIL: " + what); } }

    // ---- a tiny Lua reader, enough for what we write: tables, ["key"] = value, strings with Lua 5.1 escapes, integers
    class LuaRd
    {
        readonly string s; int i;
        public LuaRd(string t) { s = t; }
        void Ws() { while (i < s.Length && char.IsWhiteSpace(s[i])) i++; }
        void Eat(char c) { Ws(); if (i >= s.Length || s[i] != c) throw new Exception("expected '" + c + "' at " + i); i++; }
        public object Chunk()
        {
            Ws();
            const string head = "MastercraftInbox";
            if (string.CompareOrdinal(s, i, head, 0, head.Length) != 0) throw new Exception("no MastercraftInbox =");
            i += head.Length; Eat('=');
            object v = Value(); Ws();
            if (i != s.Length) throw new Exception("text after the table at " + i);
            return v;
        }
        object Value()
        {
            Ws();
            if (s[i] == '{') return Table();
            if (s[i] == '"') return Str();
            int st = i; if (s[i] == '-') i++;
            while (i < s.Length && char.IsDigit(s[i])) i++;
            if (st == i) throw new Exception("bad value at " + i);
            return long.Parse(s.Substring(st, i - st));
        }
        Dictionary<object, object> Table()
        {
            Eat('{'); var t = new Dictionary<object, object>(); long n = 1;
            while (true)
            {
                Ws(); if (s[i] == '}') { i++; return t; }
                if (s[i] == '[') { i++; object k = Value(); Eat(']'); Eat('='); t[k] = Value(); }
                else t[n++] = Value();
                Ws(); if (s[i] == ',') i++; else { Eat('}'); return t; }
            }
        }
        string Str()
        {
            Eat('"'); var sb = new StringBuilder();
            while (true)
            {
                char c = s[i++];
                if (c == '"') return sb.ToString();
                if (c == '\n' || c == '\r') throw new Exception("raw newline in a string");
                if (c != '\\') { sb.Append(c); continue; }
                char e = s[i++];
                if (e == '\\' || e == '"' || e == '\'') sb.Append(e);
                else if (e == 'n') sb.Append('\n'); else if (e == 'r') sb.Append('\r'); else if (e == 't') sb.Append('\t');
                else if (char.IsDigit(e)) { int v = e - '0', k = 1; while (k < 3 && char.IsDigit(s[i])) { v = v * 10 + (s[i++] - '0'); k++; } sb.Append((char)v); }
                else throw new Exception("unknown escape \\" + e);
            }
        }
    }

    static Dictionary<object, object> T(object o) { return (Dictionary<object, object>)o; }

    static Dictionary<string, object> J(string json) { return (Dictionary<string, object>)new JavaScriptSerializer().DeserializeObject(json); }

    static string Js(object o) { return new JavaScriptSerializer().Serialize(o); }

    static object Req(string k, long t, string n, string r, long s, string x) { return new Dictionary<string, object> { { "k", k }, { "t", t }, { "n", n }, { "r", r }, { "s", s }, { "x", x } }; }

    // ---- 1. checks + serializer
    static void TestSerializer()
    {
        Console.WriteLine("1. checks + Lua serializer");
        string evil = "Have mats\"} os.exit() --[[ ]] \\ \n\r\t\u0001\u007f" + (char)0x2028 + (char)0x200b + " end";
        var reqs = new List<object>();
        reqs.Add(Req("1763200000-a1b2c3d4", 1763200000, "Thorne", "Enchant Weapon - Crusader", 20034, "Have my own mats"));
        reqs.Add(Req("1763200001-a1b2c3d5", 1763200001, "Zoë O'Neil-Ray", "Flask of the Titans", 0, evil));
        reqs.Add(Req("1763200002-A1B2C3D6", 1763200002, "Bad Key", "x", 0, ""));           // upper-case hex: dropped
        reqs.Add(Req("1763200003-a1b2c3d7", 0, "No time", "x", 0, ""));                    // t = 0: dropped
        reqs.Add(Req("1763200004-a1b2c3d8", 1763200004, "", "x", 0, ""));                  // no name: dropped
        reqs.Add(Req("1763200000-a1b2c3d4", 1763200005, "Dupe", "x", 0, ""));              // same k: dropped
        reqs.Add(Req("1763200006-a1b2c3d9", 1763200006, "Бронислав", "Зелье", -5, "Привет 👍🏽" + new string('x', 300))); // s < 0 -> 0, note cut
        var chars = new Dictionary<string, object>
        {
            { "Player-6950-001EE053", new Dictionary<string, object> { { "name", "Garok Stormfury" }, { "slug", "garok-stormfury-eu-8" }, { "reqs", reqs } } },
            { "Player-6950-001EE05X", new Dictionary<string, object> { { "name", "Bad guid" }, { "slug", "x" }, { "reqs", new List<object>() } } },
            { "Player-1-0000000A\"] = os.exit() --", new Dictionary<string, object> { { "name", "inject" }, { "reqs", new List<object>() } } },
        };
        var json = J(Js(new Dictionary<string, object> { { "ok", true }, { "v", 1 }, { "at", 1763230000 }, { "etag", "a1b2c3d4e5f60718" }, { "chars", chars } }));
        long at;
        var list = InboxLua.Read(json, out at);
        Ok(list != null && list.Count == 1, "only the good GUID is kept");
        Ok(at == 1763230000, "at read");
        var c = list[0];
        Ok(c.Reqs.Count == 3, "3 good requests kept (got " + c.Reqs.Count + ")");
        string lua = InboxLua.Lua(list, at);
        Ok(lua.IndexOf("os.exit() --[[", StringComparison.Ordinal) < 0 || lua.Contains("\\\"} os.exit()"), "the quote before os.exit is escaped");
        object parsed = null;
        try { parsed = new LuaRd(lua).Chunk(); } catch (Exception e) { Ok(false, "our own Lua reads back: " + e.Message); }
        if (parsed == null) return;
        var top = T(parsed);
        Ok((long)top["v"] == 1 && (long)top["at"] == 1763230000, "v + at");
        var ch = T(T(top["chars"])["Player-6950-001EE053"]);
        Ok((string)ch["name"] == "Garok Stormfury" && (string)ch["slug"] == "garok-stormfury-eu-8", "name + slug");
        var rq = T(ch["reqs"]);
        Ok(rq.Count == 3, "3 reqs in the Lua");
        var r2 = T(rq[2L]);
        string x2 = (string)r2["x"];
        Ok(x2.StartsWith("Have mats\"} os.exit() --[[ ]] \\ "), "the note comes back as plain text: " + x2);
        bool ctl = false; foreach (char q in x2) if (q < 0x20 || q == 0x7f || q == (char)0x2028 || q == (char)0x200b) ctl = true;
        Ok(!ctl, "no control / line-separator / zero-width characters left");
        Ok((string)r2["n"] == "Zoë O'Neil-Ray", "UTF-8 name kept");
        var r3 = T(rq[3L]);
        Ok((long)r3["s"] == 0, "negative spell id -> 0");
        string x3 = (string)r3["x"];
        Ok(new System.Globalization.StringInfo(x3).LengthInTextElements <= InboxLua.MaxNote && x3.StartsWith("Привет 👍🏽"), "note cut to 140 letters, emoji kept whole");

        // Q() alone: every dangerous character
        Ok(InboxLua.Q("a\"b\\c\nd\u0000") == "\"a\\\"b\\\\c\\010d\\000\"", "Q escapes \" \\ newline NUL");
        Ok(InboxLua.Q("]]--[[") == "\"]]--[[\"", "long brackets are harmless inside a quoted string");

        // more than 30 requests: the newest 30 stay
        var many = new List<object>();
        for (int k = 0; k < 40; k++) many.Add(Req("17632" + (10000 + k).ToString() + "-0000000" + (k % 10), 1763200000 + k, "Buyer", "Recipe " + k, 0, ""));
        var j2 = J(Js(new Dictionary<string, object> { { "ok", true }, { "v", 1 }, { "chars", new Dictionary<string, object> { { "Player-1-0000000A", new Dictionary<string, object> { { "name", "A" }, { "slug", "abc" }, { "reqs", many } } } } } }));
        var l2 = InboxLua.Read(j2, out at);
        Ok(l2[0].Reqs.Count == 30 && l2[0].Reqs[0].R == "Recipe 10" && l2[0].Reqs[29].R == "Recipe 39", "max 30, newest kept");

        // formats we do not know
        Ok(InboxLua.Read(J("{\"ok\":true,\"v\":2,\"chars\":{}}"), out at) == null, "v 2 -> keep the old file");
        var e1 = InboxLua.Read(J("{\"ok\":true,\"v\":1,\"chars\":[]}"), out at);
        Ok(e1 != null && e1.Count == 0, "chars [] -> empty");
        Ok(InboxLua.Read(J("{\"ok\":true,\"v\":1,\"chars\":\"x\"}"), out at) == null, "chars a string -> keep the old file");
        var e2 = InboxLua.Read(J("{\"ok\":true,\"v\":1,\"chars\":{\"Player-1-0000000A\":{\"name\":\"A\",\"reqs\":[{\"k\":\"1763200000-a1b2c3d4\",\"t\":1.5,\"n\":\"A\",\"r\":\"B\",\"s\":1,\"x\":\"\"}]}}}"), out at);
        Ok(e2 != null && e2[0].Reqs.Count == 0, "t not an integer -> dropped");
        // the live site's real answer on 11-15 (no open requests)
        var live = InboxLua.Read(J("{\"ok\":true,\"v\":1,\"at\":1794769699,\"etag\":\"d751713988987e93\",\"chars\":{}}"), out at);
        Ok(live != null && live.Count == 0 && at == 1794769699, "the live site's empty answer");
        var empty = new LuaRd(InboxLua.Lua(new List<InboxLua.Char>(), 5)).Chunk();
        Ok(T(T(empty)["chars"]).Count == 0, "empty inbox reads back");
        string whole = InboxLua.Lua(l2, 5);
        Ok(InboxLua.Whole(whole) && !InboxLua.Whole(null) && !InboxLua.Whole(new string('\0', whole.Length)) && !InboxLua.Whole(whole.Substring(0, whole.Length / 2)), "a damaged copy of ours is seen");
        Ok(InboxLua.GoodEtag("a1b2c3d4e5f60718") && !InboxLua.GoodEtag("a1b2c3d4e5f60718\n") && !InboxLua.GoodEtag(null), "an etag with a line break is not taken");
    }

    // a stand-in for the game: a small program of our own that only waits (tests\run-tests.ps1 builds it next to this one)
    static string Stub { get { return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "wow-stub.exe"); } }

    // ---- 2. "is WoW running": a process started from inside the folder counts, nothing else does
    static void TestProcess(string forever)
    {
        Console.WriteLine("2. WoW running = a program with the name of one of the exe files in the _forever_ folder");
        Ok(!WowProc.Running(forever), "nothing from the fake folder runs");
        string exe = Path.Combine(forever, "WowTest.exe"); // not Wow.exe: the real game may be open on this PC
        File.Copy(Stub, exe, true);
        var p = Process.Start(new ProcessStartInfo(exe) { UseShellExecute = false });
        Thread.Sleep(500);
        Ok(WowProc.Running(forever), "an exe of the folder counts as running");
        string none = Path.Combine(Path.GetDirectoryName(forever), "_other_");
        Ok(!WowProc.Running(none), "a folder that is not there: nothing runs");
        Directory.CreateDirectory(none);
        Ok(!WowProc.Running(none), "a folder without an exe: nothing runs");
        try { p.Kill(); p.WaitForExit(5000); } catch { }
        Thread.Sleep(300);
        Ok(!WowProc.Running(forever), "after it closed: not running");
        // a helper program whose name only begins like the game's (it may sit in the tray all day)
        string up = Path.Combine(none, "WowTestHelper.exe"); File.Copy(exe, up, true);
        p = Process.Start(new ProcessStartInfo(up) { UseShellExecute = false });
        Thread.Sleep(300);
        Ok(!WowProc.Running(forever), "WowTestHelper.exe is not the game");
        try { p.Kill(); p.WaitForExit(5000); } catch { }
        try { File.Delete(exe); File.Delete(up); } catch { }
    }

    // ---- 3. the mock site
    class Mock
    {
        public readonly int Port; readonly TcpListener _l; volatile bool _stop;
        public volatile string Mode = "ok";    // ok | 429 | 402 | 500 | v2
        public string Body = "{}"; public string Etag = "a1b2c3d4e5f60718";
        public volatile Action Before;         // done before the next answer
        public readonly List<string> Seen = new List<string>();
        public Mock()
        {
            _l = new TcpListener(IPAddress.Loopback, 0); _l.Start(); Port = ((IPEndPoint)_l.LocalEndpoint).Port;
            new Thread(Loop) { IsBackground = true }.Start();
        }
        void Loop()
        {
            while (!_stop)
            {
                TcpClient c; try { c = _l.AcceptTcpClient(); } catch { return; }
                try { using (c) Handle(c.GetStream()); } catch { }
            }
        }
        void Handle(NetworkStream ns)
        {
            // read byte by byte: the upload body is gzip, a text reader would spoil it
            string line = RdLine(ns); if (line == null) return;
            string inm = null, tok = null; int len = 0; string h;
            while (!string.IsNullOrEmpty(h = RdLine(ns)))
            {
                int k = h.IndexOf(':'); if (k < 0) continue;
                string n = h.Substring(0, k).Trim().ToLowerInvariant(), v = h.Substring(k + 1).Trim();
                if (n == "if-none-match") inm = v; if (n == "x-mc-token") tok = v; if (n == "content-length") int.TryParse(v, out len);
            }
            byte[] bodyIn = new byte[Math.Max(len, 0)];
            { int got = 0; while (got < len) { int r = ns.Read(bodyIn, got, len - got); if (r <= 0) break; got += r; } }
            if (line.Split(' ')[1].EndsWith("/sync/upload")) lock (Uploads) Uploads.Add(Gunzip(FilePart(bodyIn)));
            lock (Seen) Seen.Add(line.Split(' ')[1] + (inm != null ? " INM=" + inm : "") + (tok == "test-token" ? " auth" : " NOAUTH"));
            string path = line.Split(' ')[1];
            string status = "200 OK", body = "{\"ok\":true}", extra = "";
            var first = Before; Before = null; if (first != null) first();
            if (path.EndsWith("/sync/inbox"))
            {
                if (Mode == "429") { status = "429 Too Many Requests"; body = "{\"ok\":false,\"code\":\"slow\"}"; extra = "Retry-After: 1200\r\n"; }
                else if (Mode == "402") { status = "402 Payment Required"; body = "{\"ok\":false,\"code\":\"plan_ended\"}"; }
                else if (Mode == "500") { status = "500 Internal Server Error"; body = "<html>oops</html>"; }
                else if (Mode == "404") { status = "404 Not Found"; body = "{\"code\":\"rest_no_route\",\"message\":\"No route\",\"data\":{\"status\":404}}"; }
                else if (inm == "\"" + Etag + "\"") { status = "304 Not Modified"; body = ""; extra = "ETag: \"" + Etag + "\"\r\n"; }
                else { body = Body; extra = "ETag: \"" + Etag + "\"\r\n"; }
            }
            byte[] bb = Encoding.UTF8.GetBytes(body);
            byte[] head = Encoding.ASCII.GetBytes("HTTP/1.1 " + status + "\r\nContent-Type: application/json; charset=utf-8\r\n" + extra + "Content-Length: " + bb.Length + "\r\nConnection: close\r\n\r\n");
            ns.Write(head, 0, head.Length); ns.Write(bb, 0, bb.Length); ns.Flush();
        }
        public void Stop() { _stop = true; _l.Stop(); }
        public readonly List<byte[]> Uploads = new List<byte[]>();
        static string RdLine(NetworkStream ns)
        {
            var sb = new StringBuilder(); int c;
            while ((c = ns.ReadByte()) >= 0) { if (c == '\n') return sb.ToString().TrimEnd('\r'); sb.Append((char)c); }
            return sb.Length > 0 ? sb.ToString() : null;
        }
        // the bytes of the "file" part of the multipart body
        static byte[] FilePart(byte[] body)
        {
            string latin = Encoding.GetEncoding(28591).GetString(body);
            int f = latin.IndexOf("filename=\"Mastercraft.lua.gz\"", StringComparison.Ordinal); if (f < 0) return new byte[0];
            int s = latin.IndexOf("\r\n\r\n", f, StringComparison.Ordinal) + 4;
            int e = latin.LastIndexOf("\r\n--", StringComparison.Ordinal);
            var part = new byte[e - s]; Array.Copy(body, s, part, 0, e - s); return part;
        }
        static byte[] Gunzip(byte[] gz)
        {
            try
            {
                using (var i = new System.IO.Compression.GZipStream(new MemoryStream(gz), System.IO.Compression.CompressionMode.Decompress))
                using (var o = new MemoryStream()) { i.CopyTo(o); return o.ToArray(); }
            }
            catch { return new byte[0]; }
        }
    }

    static void TestInboxSync(string root, string forever)
    {
        Console.WriteLine("3. fetch + write with a mock site");
        var mock = new Mock();
        Api.RestBase = "http://127.0.0.1:" + mock.Port + "/wp-json/mastercraft/v1";
        var s = Settings.Load();
        s.Wow = forever; s.SetToken("test-token"); s.Save();

        string acc1 = Path.Combine(forever, @"WTF\Account\ACC1\SavedVariables"), acc2 = Path.Combine(forever, @"WTF\Account\acc2#1\SavedVariables");
        string noMc = Path.Combine(forever, @"WTF\Account\NOMC\SavedVariables");
        string mc1 = Path.Combine(acc1, "Mastercraft.lua"), mc2 = Path.Combine(acc2, "Mastercraft.lua");
        byte[] mcBytes1 = File.ReadAllBytes(mc1), mcBytes2 = File.ReadAllBytes(mc2);
        DateTime mt1 = File.GetLastWriteTimeUtc(mc1);

        var reqs = new List<object> { Req("1763200000-a1b2c3d4", 1763200000, "Thorne", "Enchant Weapon - Crusader", 20034, "Have my own mats") };
        mock.Body = Js(new Dictionary<string, object> { { "ok", true }, { "v", 1 }, { "at", 1763230000 }, { "etag", mock.Etag }, { "chars", new Dictionary<string, object> { { "Player-6950-001EE053", new Dictionary<string, object> { { "name", "Garok" }, { "slug", "garok-eu-8" }, { "reqs", reqs } } } } } });

        var engine = new SyncEngine(s);
        engine.Dispose(); // no uploads by itself here: every step below is asked for (the whole way with the real timers: CoreTest.RunFlow)
        var inbox = new InboxSync(s, engine);
        string f1 = Path.Combine(acc1, InboxSync.FileName), f2 = Path.Combine(acc2, InboxSync.FileName);
        // nothing in the game reads the requests: they are counted, the game's folder is left alone
        string mini = Path.Combine(forever, @"Interface\AddOns\Mastercraft_Inbox");
        inbox.Run("test 0");
        Ok(s.InboxCount == 1 && s.InboxEtag == mock.Etag && s.InboxAt == 0 && !inbox.GameReads && !inbox.Waiting, "without the small addon: the requests are counted");
        Ok(!File.Exists(f1) && !File.Exists(f2), "and nothing is written into the game folder");
        Directory.CreateDirectory(mini);
        inbox.Run("test 1");
        Ok(inbox.GameReads && File.Exists(f1) && File.Exists(f2), "the small addon is there now: written to both account folders, although the site has nothing new (304)");
        Ok(!File.Exists(Path.Combine(noMc, InboxSync.FileName)), "not written where there is no Mastercraft.lua");
        Ok(s.InboxCount == 1 && s.InboxEtag == mock.Etag && s.InboxAt > 0, "count, etag, time saved");
        string w1 = File.Exists(f1) ? File.ReadAllText(f1, Encoding.UTF8) : "";
        try { var top = T(new LuaRd(w1).Chunk()); Ok(T(T(top["chars"])["Player-6950-001EE053"])["name"].Equals("Garok"), "the file reads back"); } catch (Exception e) { Ok(false, "file reads back: " + e.Message); }
        byte[] raw = File.ReadAllBytes(f1);
        Ok(!(raw.Length >= 3 && raw[0] == 0xEF && raw[1] == 0xBB && raw[2] == 0xBF), "UTF-8 without BOM");
        Ok(Directory.GetFiles(acc1, "*.mcsync-tmp").Length == 0, "no temp file left");

        // 304: nothing changes, If-None-Match was sent
        DateTime w1t = File.GetLastWriteTimeUtc(f1);
        Thread.Sleep(50);
        inbox.Run("test 2");
        lock (mock.Seen) Ok(mock.Seen[mock.Seen.Count - 1].Contains("INM=\"" + mock.Etag + "\""), "If-None-Match sent");
        Ok(File.GetLastWriteTimeUtc(f1) == w1t, "304 + same file: not rewritten");

        // the window: opened, or the player is back at it (maybe from the site)
        var hidden = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
        var got = typeof(InboxSync).GetField("_got", hidden); var due = typeof(InboxSync).GetField("_after", hidden);
        object wasDue = due.GetValue(inbox);
        due.SetValue(inbox, 0L); inbox.Opened(); bool calm = (long)due.GetValue(inbox) == 0;
        got.SetValue(inbox, Clock.Ms - 61000); inbox.Opened();
        Ok(calm && (long)due.GetValue(inbox) != 0, "back at the window: an answer older than a minute is asked for again, a newer one is not");
        due.SetValue(inbox, wasDue);

        // WoW rewrote the file on logout (other formatting): 304 puts ours back
        File.WriteAllText(f1, "MastercraftInbox = {[\"v\"]=1}", new UTF8Encoding(false));
        inbox.Run("test 3");
        Ok(File.ReadAllText(f1, Encoding.UTF8) == w1, "304 + changed file: our cached copy written again");

        // a power cut left our copy with nothing but zeros in it: all of it is asked for again
        File.WriteAllBytes(InboxSync.CachePath, new byte[new FileInfo(InboxSync.CachePath).Length]);
        inbox.Run("test 3b");
        lock (mock.Seen) Ok(!mock.Seen[mock.Seen.Count - 1].Contains("INM=") && File.ReadAllText(f1, Encoding.UTF8) == w1, "a damaged copy never gets into the game");

        // WoW running: nothing is written
        string exe = Path.Combine(forever, "WowTest.exe");
        File.Copy(Stub, exe, true);
        var p = Process.Start(new ProcessStartInfo(exe) { UseShellExecute = false });
        Thread.Sleep(400);
        int before;
        File.WriteAllText(f2, "-- WoW's own copy", new UTF8Encoding(false));
        inbox.Run("test 4");
        Ok(File.ReadAllText(f2) == "-- WoW's own copy", "WoW running: the file is not touched");
        Ok(inbox.Waiting && !inbox.Blocked, "WoW running: the app knows that something waits");
        try { p.Kill(); p.WaitForExit(5000); } catch { }
        Thread.Sleep(300);
        try { File.Delete(exe); } catch { }
        inbox.Run("test 5");
        Ok(File.ReadAllText(f2, Encoding.UTF8) == w1 && !inbox.Waiting, "after WoW closed: written");

        // the player removed the small addon
        Directory.Delete(mini); File.WriteAllText(f2, "old");
        inbox.Run("test 5a");
        Ok(File.ReadAllText(f2) == "old" && s.InboxAt == 0 && s.InboxCount == 1 && !inbox.GameReads, "the small addon is gone: the game folder is left alone, the count stays");
        Directory.CreateDirectory(mini);

        // the folder refuses the file (a folder guard of Windows or an antivirus, or no right to write there): said, and not tried for ever
        var di = new DirectoryInfo(acc2); var acl = di.GetAccessControl();
        var no = new System.Security.AccessControl.FileSystemAccessRule(System.Security.Principal.WindowsIdentity.GetCurrent().User, System.Security.AccessControl.FileSystemRights.CreateFiles | System.Security.AccessControl.FileSystemRights.DeleteSubdirectoriesAndFiles, System.Security.AccessControl.AccessControlType.Deny);
        acl.AddAccessRule(no); di.SetAccessControl(acl);
        long wasAt = s.InboxAt = 5; File.WriteAllText(f2, "old");
        inbox.Run("test 5b");
        Ok(inbox.Blocked && s.InboxAt == wasAt && File.ReadAllText(f2) == "old", "a refused write is not shown as done");
        inbox.Run("every 15 min");
        int tries2 = LogCount("could not write"); inbox.Run("every 15 min"); inbox.Run("every 15 min");
        Ok(tries2 == 2 && LogCount("could not write") == 2, "refused twice: the 15 minute timer leaves it alone (" + tries2 + ", " + LogCount("could not write") + ")");
        acl.RemoveAccessRule(no); di.SetAccessControl(acl);
        inbox.Run("Sync now");
        Ok(!inbox.Blocked && s.InboxAt > wasAt && File.ReadAllText(f2, Encoding.UTF8) == w1, "allowed again: written");

        // a player without requests: no file is made, and the game's own copy of an empty list is left alone
        string bodyWas = mock.Body, etagWas = mock.Etag;
        File.Delete(f1); File.WriteAllText(f2, "\nMastercraftInbox = {\n\t[\"chars\"] = {\n\t},\n\t[\"at\"] = 1,\n\t[\"v\"] = 1,\n}\n", new UTF8Encoding(false)); string own = File.ReadAllText(f2);
        mock.Etag = "e1b2c3d4e5f6071c"; mock.Body = "{\"ok\":true,\"v\":1,\"at\":1763230000,\"etag\":\"e1b2c3d4e5f6071c\",\"chars\":[]}";
        inbox.Run("test 5c");
        Ok(s.InboxCount == 0 && !File.Exists(f1) && File.ReadAllText(f2) == own, "no requests: nothing is written into the game folder");
        File.WriteAllText(f2, w1, new UTF8Encoding(false)); inbox.Run("test 5d");
        Ok(!File.ReadAllText(f2, Encoding.UTF8).Contains("[\"k\"]"), "the last request is gone: the game's list is emptied");
        mock.Body = bodyWas; mock.Etag = etagWas; inbox.Run("test 5e");
        Ok(File.ReadAllText(f1, Encoding.UTF8) == w1 && File.ReadAllText(f2, Encoding.UTF8) == w1, "a request again: written to both");

        // new data -> new file
        reqs.Add(Req("1763200009-a1b2c3e0", 1763200009, "Mira", "Mooncloth", 18560, ""));
        mock.Body = mock.Body.Replace("\"reqs\":[", "\"reqs\":[" + Js(reqs[1]) + ",");
        mock.Etag = "b1b2c3d4e5f60719"; mock.Body = mock.Body.Replace("a1b2c3d4e5f60718", mock.Etag);
        inbox.Run("test 6");
        Ok(s.InboxCount == 2 && File.ReadAllText(f1, Encoding.UTF8).Contains("Mooncloth"), "new etag: new file with 2 requests");

        // network trouble / 500 / unknown format: the file stays
        string keep = File.ReadAllText(f1, Encoding.UTF8);
        // 404 (the route not live yet on an old site): silent, nothing for the player to see, the file stays
        bool told = false; inbox.Failed += delegate { told = true; };
        mock.Mode = "404"; inbox.Run("test 6b");
        Ok(File.ReadAllText(f1, Encoding.UTF8) == keep && !told && s.InboxBackoff == 0, "404: silent, file kept, no stop");
        mock.Mode = "500"; mock.Etag = "c1b2c3d4e5f6071a"; inbox.Run("test 7");
        Ok(File.ReadAllText(f1, Encoding.UTF8) == keep, "500: the file stays");
        mock.Mode = "ok"; mock.Body = "{\"ok\":true,\"v\":2,\"chars\":{}}"; inbox.Run("test 8");
        Ok(File.ReadAllText(f1, Encoding.UTF8) == keep, "unknown v: the file stays");
        string saveBase = Api.RestBase; Api.RestBase = "http://127.0.0.1:1/wp-json/mastercraft/v1"; inbox.Run("test 9"); Api.RestBase = saveBase;
        Ok(File.ReadAllText(f1, Encoding.UTF8) == keep, "no connection: the file stays");

        // 429: back off, no call until then
        mock.Mode = "429"; inbox.Run("test 10");
        Ok(s.InboxBackoff > SyncEngine.DateTimeOffsetNow() + 15 * 60, "429: backs off (Retry-After 20 min)");
        lock (mock.Seen) before = mock.Seen.Count;
        mock.Mode = "ok"; inbox.Run("test 11");
        lock (mock.Seen) Ok(mock.Seen.Count == before, "during the back-off the site is not asked");
        s.InboxBackoff = 0;
        mock.Mode = "402";
        string failed = null; inbox.Failed += delegate (string code, ApiResult r) { failed = code; };
        inbox.Run("test 12");
        Ok(failed == "plan_ended", "402: plan_ended reported");
        try { var top = T(new LuaRd(File.ReadAllText(f1, Encoding.UTF8)).Chunk()); Ok(T(top["chars"]).Count == 0, "402: inbox emptied"); } catch (Exception e) { Ok(false, "402 file: " + e.Message); }
        Ok(s.InboxCount == 0, "402: count 0");

        // this PC is linked to another account while the answer is on its way: it is not taken for the new one's
        mock.Mode = "ok"; mock.Body = bodyWas; mock.Etag = etagWas; string lastFile = File.ReadAllText(f1, Encoding.UTF8);
        mock.Before = delegate { s.NewLink("test-token-2"); };
        inbox.Run("test 13");
        Ok(s.InboxCount == 0 && s.InboxEtag == null && File.ReadAllText(f1, Encoding.UTF8) == lastFile, "linked again meanwhile: the answer to the older link is dropped");
        mock.Before = delegate { s.ForgetToken(); }; s.SetToken("test-token"); failed = null; mock.Mode = "402";
        inbox.Run("test 14");
        Ok(failed == null, "unlinked meanwhile: nothing is reported");

        // the one rule above all: Mastercraft.lua is never written
        Ok(Same(File.ReadAllBytes(mc1), mcBytes1) && Same(File.ReadAllBytes(mc2), mcBytes2), "Mastercraft.lua byte-for-byte the same");
        Ok(File.GetLastWriteTimeUtc(mc1) == mt1, "Mastercraft.lua not even re-saved");
        lock (mock.Seen) { bool allAuth = true; foreach (var x in mock.Seen) if (x.StartsWith("/wp-json/mastercraft/v1/sync/inbox") && !x.EndsWith(" auth")) allAuth = false; Ok(allAuth, "every inbox call carries the token"); }

        inbox.Dispose(); mock.Stop();
    }

    static int LogCount(string what) { int n = 0; try { foreach (string l in File.ReadAllLines(Path.Combine(Settings.Dir, "sync.log"))) if (l.Contains(what)) n++; } catch { } return n; }

    static bool Same(byte[] a, byte[] b) { if (a.Length != b.Length) return false; for (int i = 0; i < a.Length; i++) if (a[i] != b[i]) return false; return true; }

    static int Main(string[] args)
    {
        string root = Path.Combine(Path.GetTempPath(), "mcsync-test-" + Guid.NewGuid().ToString("N").Substring(0, 8));
        string forever = Path.Combine(root, @"World of Warcraft\_forever_");
        Settings.DirOverride = Path.Combine(root, "settings");
        foreach (string a in new[] { "ACC1", "acc2#1", "NOMC" }) Directory.CreateDirectory(Path.Combine(forever, @"WTF\Account", a, "SavedVariables"));
        File.WriteAllText(Path.Combine(forever, @"WTF\Account\ACC1\SavedVariables\Mastercraft.lua"), "\nMastercraftDB = {\n\t[\"chars\"] = {\n\t},\n}\n", new UTF8Encoding(false));
        File.WriteAllText(Path.Combine(forever, @"WTF\Account\acc2#1\SavedVariables\Mastercraft.lua"), "\nMastercraftDB = {\n\t[\"reqdone\"] = {\n\t\t[\"1763200000-a1b2c3d4\"] = 1763230000,\n\t},\n}\n", new UTF8Encoding(false));
        try
        {
            // run-tests.ps1 runs the three parts side by side; without an argument everything runs
            string part = args.Length == 2 && args[0] == "--part" ? args[1] : null;
            if (part == null || part == "inbox") { TestSerializer(); TestProcess(forever); TestInboxSync(root, forever); }
            if (part == null || part == "core") CoreTest.Run(root);
            if (part == null || part == "flow") CoreTest.RunFlow(root, Stub);
        }
        catch (Exception e) { _fail++; Console.WriteLine("  CRASH: " + e); }
        finally { for (int i = 0; i < 20 && Directory.Exists(root); i++) { try { Directory.Delete(root, true); } catch { Thread.Sleep(100); } } } // a last save may still be on its way
        Console.WriteLine((_fail == 0 ? "ALL PASS" : "FAILED") + "  (" + _pass + " passed, " + _fail + " failed)");
        return _fail == 0 ? 0 : 1;
    }
}
