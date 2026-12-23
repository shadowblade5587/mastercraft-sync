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
    static void Ok(bool c, string what) { if (c) _pass++; else { _fail++; Console.WriteLine("  FAIL: " + what); } }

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
    }

    // ---- 2. "is WoW running": a process started from inside the folder counts, nothing else does
    static void TestProcess(string forever)
    {
        Console.WriteLine("2. WoW running = the game's exe (Wow*.exe) inside the _forever_ folder");
        Ok(!WowProc.Running(forever), "nothing from the fake folder runs");
        string exe = Path.Combine(forever, "Wow.exe");
        File.Copy(Path.Combine(Environment.SystemDirectory, "PING.EXE"), exe, true);
        var p = Process.Start(new ProcessStartInfo(exe, "-n 30 127.0.0.1") { CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true });
        Thread.Sleep(500);
        Ok(WowProc.Running(forever), "Wow.exe from inside the folder counts as running");
        Ok(!WowProc.Running(Path.Combine(Path.GetDirectoryName(forever), "_other_")), "another folder does not");
        try { p.Kill(); p.WaitForExit(5000); } catch { }
        Thread.Sleep(300);
        Ok(!WowProc.Running(forever), "after it closed: not running");
        try { File.Delete(exe); } catch { }
    }

    // ---- 3. the mock site
    class Mock
    {
        public readonly int Port; readonly TcpListener _l; volatile bool _stop;
        public volatile string Mode = "ok";    // ok | 429 | 402 | 500 | v2
        public string Body = "{}"; public string Etag = "a1b2c3d4e5f60718";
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
        var inbox = new InboxSync(s, engine);
        inbox.Run("test 1");
        string f1 = Path.Combine(acc1, InboxSync.FileName), f2 = Path.Combine(acc2, InboxSync.FileName);
        Ok(File.Exists(f1) && File.Exists(f2), "written to both account folders");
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

        // WoW rewrote the file on logout (other formatting): 304 puts ours back
        File.WriteAllText(f1, "MastercraftInbox = {[\"v\"]=1}", new UTF8Encoding(false));
        inbox.Run("test 3");
        Ok(File.ReadAllText(f1, Encoding.UTF8) == w1, "304 + changed file: our cached copy written again");

        // WoW running: nothing is written
        string exe = Path.Combine(forever, "Wow.exe");
        File.Copy(Path.Combine(Environment.SystemDirectory, "PING.EXE"), exe, true);
        var p = Process.Start(new ProcessStartInfo(exe, "-n 30 127.0.0.1") { CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true });
        Thread.Sleep(400);
        int before; lock (mock.Seen) before = mock.Seen.Count;
        File.WriteAllText(f2, "-- WoW's own copy", new UTF8Encoding(false));
        inbox.Run("test 4");
        Ok(File.ReadAllText(f2) == "-- WoW's own copy", "WoW running: the file is not touched");
        lock (mock.Seen) Ok(mock.Seen.Count == before, "WoW running: the site is not even asked");
        try { p.Kill(); p.WaitForExit(5000); } catch { }
        Thread.Sleep(300);
        try { File.Delete(exe); } catch { }
        inbox.Run("test 5");
        Ok(File.ReadAllText(f2, Encoding.UTF8) == w1, "after WoW closed: written");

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
        // the app's own 5 s timer may be running the same job right now (it saw "WoW closed" above); then this call is
        // skipped on purpose (one run at a time), so the test tries again shortly
        for (int tries = 0; tries < 40 && failed == null; tries++) { inbox.Run("test 12"); if (failed == null) Thread.Sleep(250); }
        Ok(failed == "plan_ended", "402: plan_ended reported");
        try { var top = T(new LuaRd(File.ReadAllText(f1, Encoding.UTF8)).Chunk()); Ok(T(top["chars"]).Count == 0, "402: inbox emptied"); } catch (Exception e) { Ok(false, "402 file: " + e.Message); }
        Ok(s.InboxCount == 0, "402: count 0");

        // the one rule above all: Mastercraft.lua is never written
        Ok(Same(File.ReadAllBytes(mc1), mcBytes1) && Same(File.ReadAllBytes(mc2), mcBytes2), "Mastercraft.lua byte-for-byte the same");
        Ok(File.GetLastWriteTimeUtc(mc1) == mt1, "Mastercraft.lua not even re-saved");
        lock (mock.Seen) { bool allAuth = true; foreach (var x in mock.Seen) if (x.StartsWith("/wp-json/mastercraft/v1/sync/inbox") && !x.EndsWith(" auth")) allAuth = false; Ok(allAuth, "every inbox call carries the token"); }

        inbox.Dispose(); engine.Dispose(); mock.Stop();
    }

    static bool Same(byte[] a, byte[] b) { if (a.Length != b.Length) return false; for (int i = 0; i < a.Length; i++) if (a[i] != b[i]) return false; return true; }

    static int Main(string[] args)
    {
        if (args.Length == 2 && args[0] == "--wow") { Console.WriteLine("WoW running in " + args[1] + ": " + WowProc.Running(args[1])); return 0; }
        string root = Path.Combine(Path.GetTempPath(), "mcsync-test-" + Guid.NewGuid().ToString("N").Substring(0, 8));
        string forever = Path.Combine(root, @"World of Warcraft\_forever_");
        Settings.DirOverride = Path.Combine(root, "settings");
        foreach (string a in new[] { "ACC1", "acc2#1", "NOMC" }) Directory.CreateDirectory(Path.Combine(forever, @"WTF\Account", a, "SavedVariables"));
        File.WriteAllText(Path.Combine(forever, @"WTF\Account\ACC1\SavedVariables\Mastercraft.lua"), "\nMastercraftDB = {\n\t[\"chars\"] = {\n\t},\n}\n", new UTF8Encoding(false));
        File.WriteAllText(Path.Combine(forever, @"WTF\Account\acc2#1\SavedVariables\Mastercraft.lua"), "\nMastercraftDB = {\n\t[\"reqdone\"] = {\n\t\t[\"1763200000-a1b2c3d4\"] = 1763230000,\n\t},\n}\n", new UTF8Encoding(false));
        try
        {
            TestSerializer();

            TestProcess(forever);
            TestInboxSync(root, forever);
        }
        catch (Exception e) { _fail++; Console.WriteLine("  CRASH: " + e); }
        finally { try { Directory.Delete(root, true); } catch { } }
        Console.WriteLine((_fail == 0 ? "ALL PASS" : "FAILED") + "  (" + _pass + " passed, " + _fail + " failed)");
        return _fail == 0 ? 0 : 1;
    }
}
