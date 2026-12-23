// Tests for the settings, the site connection and the upload engine (1.3.5). Called by InboxTest.Main, same rules:
// a temp folder, a mock site on 127.0.0.1, never the player's real settings or WoW folder.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using MastercraftSync;

static class CoreTest
{
    static void Ok(bool c, string what) { InboxTest.Ok(c, what); }

    // A site that answers whatever the test says: path in, the whole HTTP answer out.
    class Site
    {
        public readonly int Port; readonly TcpListener _l;
        public volatile Func<string, string> Answer;
        public readonly List<string> Seen = new List<string>();
        public readonly List<string> Got = new List<string>(); // every upload the way the site gets it: account | the unpacked file
        public Site(Func<string, string> answer)
        {
            Answer = answer;
            _l = new TcpListener(IPAddress.Loopback, 0); _l.Start(); Port = ((IPEndPoint)_l.LocalEndpoint).Port;
            new Thread(Loop) { IsBackground = true }.Start();
        }
        void Loop()
        {
            while (true)
            {
                TcpClient c; try { c = _l.AcceptTcpClient(); } catch { return; }
                try { using (c) Handle(c.GetStream()); } catch { }
            }
        }
        void Handle(NetworkStream ns)
        {
            var sb = new StringBuilder(); int b;
            while ((b = ns.ReadByte()) >= 0) { sb.Append((char)b); if (sb.Length > 3 && sb[sb.Length - 1] == '\n' && sb[sb.Length - 3] == '\n') break; }
            string head = sb.ToString(); int len = 0;
            foreach (string h in head.Split('\n')) if (h.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase)) int.TryParse(h.Substring(15).Trim(), out len);
            var body = new byte[len]; for (int got = 0; got < len;) { int r = ns.Read(body, got, len - got); if (r <= 0) break; got += r; }
            lock (Seen) { if (head.Split(' ')[1].EndsWith("/sync/upload")) Got.Add(Upload(body)); Seen.Add(head); }
            byte[] o = Encoding.UTF8.GetBytes(Answer(head.Split(' ')[1]));
            ns.Write(o, 0, o.Length); ns.Flush();
        }
        static readonly Encoding Latin = Encoding.GetEncoding(28591); // one letter per byte
        static string Upload(byte[] body)
        {
            try
            {
                string t = Latin.GetString(body), end = "\r\n" + t.Substring(0, t.IndexOf("\r\n", StringComparison.Ordinal)), gz = Part(t, "name=\"file\"; filename=\"Mastercraft.lua.gz\"", end);
                using (var i = new GZipStream(new MemoryStream(Latin.GetBytes(gz)), CompressionMode.Decompress))
                using (var o = new StreamReader(i, Encoding.UTF8)) return Encoding.UTF8.GetString(Latin.GetBytes(Part(t, "name=\"account\"", end))) + "|" + o.ReadToEnd();
            }
            catch (Exception e) { return "not readable: " + e.Message; }
        }
        static string Part(string t, string head, string end) { int i = t.IndexOf("\r\n\r\n", t.IndexOf(head, StringComparison.Ordinal), StringComparison.Ordinal) + 4; return t.Substring(i, t.IndexOf(end, i, StringComparison.Ordinal) - i); }
        public int Last(string path) { lock (Seen) return Seen.FindLastIndex(delegate (string s) { return s.Contains(path); }); }
        public int Count(string path) { int n = 0; lock (Seen) foreach (string s in Seen) if (s.Contains(path)) n++; return n; }
        public string Base { get { return "http://127.0.0.1:" + Port + "/wp-json/mastercraft/v1"; } }
        public void Stop() { _l.Stop(); }
    }
    static string Http(string status, string body, string extra = "") { return "HTTP/1.1 " + status + "\r\nContent-Type: application/json\r\n" + extra + "Content-Length: " + Encoding.UTF8.GetByteCount(body) + "\r\nConnection: close\r\n\r\n" + body; }
    static bool Wait(int ms, Func<bool> done) { for (int i = 0; i < ms / 20 && !done(); i++) Thread.Sleep(20); return done(); }

    public static void Run(string root)
    {
        string dir = Settings.DirOverride, rest = Api.RestBase;
        try
        {
            TestSettings(Path.Combine(root, "settings-a"));
            TestApi(Path.Combine(root, "settings-b"));
            TestEngine(root, Path.Combine(root, "settings-c"));
        }
        finally { Settings.DirOverride = dir; Api.RestBase = rest; }
    }

    // The whole way, with the real timers: the game saves, the file goes to the site, the craft requests come back, and they are
    // written into the game's folder only after the game has closed.
    public static void RunFlow(string root, string stub)
    {
        Console.WriteLine("7. the whole way: save, send, fetch the requests, write them once the game is closed");
        string wow = Path.Combine(root, @"flow\_forever_"), sv = Path.Combine(wow, @"WTF\Account\ACC1\SavedVariables");
        string lua = Path.Combine(sv, "Mastercraft.lua"), box = Path.Combine(sv, InboxSync.FileName), exe = Path.Combine(wow, "WowFlow.exe");
        Directory.CreateDirectory(sv); File.WriteAllText(lua, "MastercraftDB = { 1 }\n"); File.Copy(stub, exe);
        Directory.CreateDirectory(Path.Combine(wow, @"Interface\AddOns\Mastercraft_Inbox")); // the small addon that reads the requests
        // an old account whose file the site cannot read: it must not keep the requests out of the game
        string sv2 = Path.Combine(wow, @"WTF\Account\OLD\SavedVariables"); Directory.CreateDirectory(sv2); File.WriteAllText(Path.Combine(sv2, "Mastercraft.lua"), "broken\n");
        Site site = null;
        site = new Site(delegate (string path)
        {
            if (path.EndsWith("/sync/upload") && site.Got[site.Got.Count - 1].StartsWith("OLD|")) return Http("422 Unprocessable Entity", "{\"ok\":false,\"code\":\"import\",\"msg\":\"Not readable.\"}");
            return Http("200 OK", path.EndsWith("/sync/upload") ? "{\"ok\":true,\"chars\":1}"
                : "{\"ok\":true,\"v\":1,\"at\":1763230000,\"etag\":\"a1b2c3d4e5f60718\",\"chars\":{\"Player-6950-001EE053\":{\"name\":\"Garok\",\"slug\":\"garok-eu-8\",\"reqs\":[{\"k\":\"1763200000-a1b2c3d4\",\"t\":1763200000,\"n\":\"Thorne\",\"r\":\"Mooncloth\",\"s\":18560,\"x\":\"\"}]}}}");
        });
        string rest = Api.RestBase, dir = Settings.DirOverride;
        Settings.DirOverride = Path.Combine(root, "settings-flow"); Api.RestBase = site.Base;
        var s = Settings.Load(); s.SetToken("secret-key"); s.Wow = wow; s.Save();
        var game = Process.Start(new ProcessStartInfo(exe) { UseShellExecute = false });
        try
        {
            using (var en = new SyncEngine(s))
            using (var inbox = new InboxSync(s, en))
            {
                Ok(Wait(12000, delegate { return site.Count("/sync/upload") == 2; }) && site.Count("/sync/inbox") == 0, "the files are sent first");
                Ok(Wait(20000, delegate { return inbox.Waiting; }) && site.Count("/sync/inbox") == 1, "then the requests are fetched, although the site refused one of the files");
                Thread.Sleep(300);
                Ok(!File.Exists(box) && !game.HasExited, "the game is open: nothing is written into its folder");
                File.WriteAllText(lua, "MastercraftDB = { 2 }\n"); Thread.Sleep(300); game.Kill(); game.WaitForExit(5000); // log out, and the game closes
                Ok(Wait(35000, delegate { return File.Exists(box); }), "the player logs out and closes the game: now they are written");
                Ok(File.Exists(box) && File.ReadAllText(box).Contains("Mooncloth") && !inbox.Waiting && !inbox.Blocked, "the request is in the file");
                Ok(site.Count("/sync/upload") == 3 && site.Last("/sync/inbox") > site.Last("/sync/upload"), "asked for again after the last save was sent (" + site.Count("/sync/upload") + " uploads, " + site.Count("/sync/inbox") + " times asked)");
                Ok(File.ReadAllText(lua) == "MastercraftDB = { 2 }\n", "the game's own file is as the game wrote it");
            }
        }
        finally { try { if (!game.HasExited) game.Kill(); game.WaitForExit(3000); } catch { } Settings.DirOverride = dir; Api.RestBase = rest; site.Stop(); }
    }

    static void TestSettings(string dir)
    {
        Console.WriteLine("4. settings: never lost, the link key never readable");
        Settings.DirOverride = dir;
        string file = Path.Combine(dir, "settings.json"), backup = Path.Combine(dir, "settings.backup.json");
        var s = Settings.Load();
        string id = s.Device;
        Ok(id != null && id.Length == 32 && File.Exists(file), "first start: a random id, saved");
        Ok(!s.Linked, "first start: not linked");
        s.SetToken("secret-key-1"); s.Wow = @"X:\WoW\_forever_"; s.Save();
        Ok(s.Linked && s.GetToken() == "secret-key-1", "linked");
        Ok(!File.ReadAllText(file).Contains("secret-key-1"), "the key is sealed in the file");
        Ok(File.Exists(backup), "the settings before the last save are kept");
        s.State("ACC1"); s.Save();

        var t = Settings.Load();
        Ok(t.Device == id && t.GetToken() == "secret-key-1" && t.Wow == s.Wow, "read back");

        // a power cut can leave a file full of zeros
        File.WriteAllBytes(file, new byte[500]);
        t = Settings.Load();
        Ok(t.Device == id && t.GetToken() == "secret-key-1", "damaged file: the copy from before is used, still linked");
        t.Save();
        Ok(Settings.Load().Device == id, "and saved again");

        // another program has the file open for a moment (backup, virus scan)
        var hold = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.None);
        new Thread(delegate () { Thread.Sleep(500); hold.Dispose(); }) { IsBackground = true }.Start();
        t = Settings.Load();
        Ok(t.Device == id && t.Linked, "file in use at the start: waits for it");

        // both unreadable: nothing is written over them until the PC is linked again
        File.WriteAllText(file, "not json"); File.WriteAllText(backup, "not json either");
        t = Settings.Load();
        Ok(!t.Linked && t.Device != id, "both damaged: starts empty");
        t.Save();
        Ok(File.ReadAllText(file) == "not json", "the unreadable file is not overwritten with empty settings");
        t.SetToken("secret-key-2"); t.Save();
        Ok(Settings.Load().GetToken() == "secret-key-2", "linked again: saved");
        t.ForgetToken(); Ok(!Settings.Load().Linked, "and unlinked again: saved too");
        t.SetToken("secret-key-2"); t.Save();

        // the drive of the game is missing for a while
        string away = null; for (char d = 'Z'; d > 'C' && away == null; d--) if (!Directory.Exists(d + @":\")) away = d + @":\World of Warcraft\_forever_";
        s = Settings.Load(); s.Wow = away; s.Save();
        string real = Path.Combine(dir, @"moved\World of Warcraft\_forever_"); Directory.CreateDirectory(Path.Combine(real, @"WTF\Account"));
        WowFinder.Refresh(s, delegate { return real; });
        Ok(s.Wow == away && Settings.Load().Wow == away, "the game's drive is missing: the chosen folder stays, no other copy of the game is taken");
        s.Wow = Path.Combine(dir, @"gone\_forever_");
        WowFinder.Refresh(s, delegate { return null; });
        Ok(s.Wow != null, "the folder is gone and the game is nowhere: still not forgotten");
        WowFinder.Refresh(s, delegate { return real; });
        Ok(s.Wow == real && Settings.Load().Wow == real, "the game was moved: the new folder is taken and saved");
        WowFinder.Refresh(s, delegate { return @"R:\other\_forever_"; });
        Ok(s.Wow == real, "a folder that is there is never replaced");
        Directory.Delete(Path.Combine(real, "WTF"), true); File.WriteAllText(Path.Combine(real, "Wow.exe"), "x");
        WowFinder.Refresh(s, delegate { return @"R:\other\_forever_"; });
        Ok(s.Wow == real, "only the WTF folder is gone: the game is still there, the folder stays");
        Directory.CreateDirectory(Path.Combine(real, @"WTF\Account"));
        // other games of the family next to it, and a WTF folder from long ago
        string game = Path.GetDirectoryName(real);
        foreach (string o in new[] { @"_retail_\WTF\Account", @"_classic_era_\WTF\Account", @"WTF\Account" }) Directory.CreateDirectory(Path.Combine(game, o));
        foreach (string pick in new[] { "", "_forever_", @"_forever_\WTF\Account", "_retail_", @"_classic_era_\WTF" })
            Ok(WowFinder.Normalize(Path.Combine(game, pick)) == real, "picked " + (pick == "" ? "the game folder" : pick) + ": WoW Forever is found");
        string lone = Path.Combine(dir, @"lone\_retail_"); Directory.CreateDirectory(Path.Combine(lone, @"WTF\Account"));
        Ok(WowFinder.Normalize(lone) == null, "another game of the family is not taken for WoW Forever");
        string cur = Environment.CurrentDirectory; Environment.CurrentDirectory = Path.GetDirectoryName(real);
        string whole = Path.GetPathRoot(real);
        Ok(Directory.Exists(whole + "_forever_") || WowFinder.Normalize(whole) == null, "a whole drive was picked: looked at from its top, not from the current folder");
        Environment.CurrentDirectory = cur;

        // the id of the PC: 1.3.3 and older made it from a Windows id, such a PC gets a random one when it is linked again
        id = s.Device; s.FreshDevice();
        Ok(s.Device == id && s.DeviceV == 2, "a random id stays the same");
        s.Device = "0123456789abcdef0123456789abcdef"; s.DeviceV = 0; s.Save(); s = Settings.Load();
        Ok(s.Device == "0123456789abcdef0123456789abcdef", "an old id stays while the PC is linked (its key belongs to it)");
        s.FreshDevice();
        Ok(s.Device != "0123456789abcdef0123456789abcdef" && s.Device.Length == 32 && s.DeviceV == 2, "and is replaced at the next link");

        // unlinked: no copy of the key stays behind, sealed or not
        string sealedKey = s.Token; s.ForgetToken();
        bool left = false; foreach (string f in Directory.GetFiles(dir)) if (File.ReadAllText(f).Contains(sealedKey)) left = true;
        Ok(!s.Linked && !left, "unlinked: the sealed key is in no file any more");
        // the same when the settings cannot be written (a folder in the way stands for a full disk)
        s.SetToken("secret-key-2"); s.Save();
        Directory.CreateDirectory(file + ".tmp"); s.ForgetToken(); Directory.Delete(file + ".tmp");
        Ok(!Settings.Load().Linked, "unlinked while the settings cannot be written: not linked at the next start either");
        // linked to another account: nothing of the old one counts any more
        s = Settings.Load(); s.State("ACC1").Mtime = 5; s.State("ACC1").Label = "Main account of somebody"; s.InboxCount = 3; s.InboxEtag = "a1b2c3d4";
        s.NewLink("secret-key-2"); s.Save();
        Ok(s.GetToken() == "secret-key-2" && s.Accounts.Count == 0 && s.InboxCount == 0 && s.InboxEtag == null, "a new link starts fresh");

        // many threads at once, like the window, the uploads and the timers
        s = Settings.Load(); int bad = 0; bool stop = false;
        var ths = new List<Thread>();
        for (int k = 0; k < 4; k++) { int n = k; var th = new Thread(delegate () { int i = 0; while (!stop) { s.State("ACC" + n + "-" + (i++ % 200)).Msg = "x" + i; if (i % 50 == 0) s.Save(); } }); th.Start(); ths.Add(th); }
        for (int i = 0; i < 15; i++) { Thread.Sleep(50); if (Settings.Load().GetToken() != "secret-key-2") bad++; }
        stop = true; foreach (var th in ths) th.Join();
        Ok(bad == 0, "saved from several threads at once: always readable (" + bad + " bad)");
        string log = Path.Combine(dir, "sync.log");
        Ok(!File.Exists(log) || !File.ReadAllText(log).Contains("secret-key"), "the key is not in the log");
        int lines = File.Exists(log) ? File.ReadAllLines(log).Length : 0;
        Settings.Log("The site said: x\r\n2026-01-01 00:00:00  Something that never happened" + new string('!', 3000000));
        string[] now = File.ReadAllLines(log);
        Ok(now.Length == lines + 1 && now[lines].Length < 5000, "a text of the site is one line in the log, and not endless");
    }

    static void TestApi(string dir)
    {
        Console.WriteLine("5. the site: own pages only, the key goes nowhere else, odd answers do no harm");
        Settings.DirOverride = dir;
        Ok(Api.OwnPage("https://getmastercraft.com/?mc_link=abc") == "https://getmastercraft.com/?mc_link=abc", "a page of the site opens");
        foreach (string bad in new[] { null, "", "calc.exe", @"C:\Windows\System32\calc.exe", "file:///C:/Windows/System32/calc.exe", @"\\server\share\x.exe", "http://getmastercraft.com/", "https://getmastercraft.com.example.org/",
            "https://example.org/?getmastercraft.com", "https://getmastercraft.com@example.org/", "https://user:pw@getmastercraft.com/", "https://getmastercraft.com:8443/", "javascript:alert(1)", "ms-settings:about", "steam://run/1" })
            Ok(Api.OwnPage(bad) == null, "never opened: " + (bad ?? "null"));

        var s = Settings.Load(); s.SetToken("secret-key");
        var other = new Site(delegate { return Http("200 OK", "{\"ok\":true}"); });
        var site = new Site(delegate { return Http("302 Found", "", "Location: http://127.0.0.1:" + other.Port + "/elsewhere\r\n"); });
        Api.RestBase = site.Base;
        var r = Api.Me(s);
        Thread.Sleep(100);
        Ok(!r.Ok && other.Seen.Count == 0, "a redirect is not followed, the key stays with the site");
        Ok(site.Seen.Count == 1 && site.Seen[0].Contains("X-MC-Token: secret-key"), "the site itself got it");

        string key = s.GetToken(); s.ForgetToken();
        site.Answer = delegate { return Http("200 OK", "{\"ok\":true}"); };
        Ok(Api.Unlink(s.Device, key, 5000).Ok && site.Seen[site.Seen.Count - 1].Contains("X-MC-Token: secret-key") && !s.Linked, "unlinked here first, then the site is told with the old key");
        s.SetToken("secret-key");
        Ok(Api.GoodKey("tok_Ab9-._~+/=") && !Api.GoodKey(null) && !Api.GoodKey("") && !Api.GoodKey("a b") && !Api.GoodKey("abcd\n") && !Api.GoodKey("κλειδί"), "a key that cannot go into a request is not taken");

        // unlinked while a file is on its way
        bool hold = true; ApiResult up = null; var clock = Stopwatch.StartNew();
        site.Answer = delegate { while (hold && clock.ElapsedMilliseconds < 8000) Thread.Sleep(20); return Http("200 OK", "{\"ok\":true}"); };
        var sender = new Thread(delegate () { up = Api.Upload(s, "ACC", new byte[1000]); }); sender.Start();
        Wait(3000, delegate { return site.Count("/sync/upload") == 1; }); Api.StopSending(); sender.Join(3000);
        Ok(up != null && !up.Ok && clock.ElapsedMilliseconds < 6000, "unlinked while a file is on its way: it is broken off");
        hold = false;

        site.Answer = delegate { return Http("200 OK", "{\"ok\":true,\"x\":\"" + new string('a', 9 * 1024 * 1024) + "\"}"); };
        r = Api.Me(s);
        Ok(!r.Ok && r.Error != null, "an answer over 8 MB is refused");
        site.Answer = delegate { return "HTTP/1.1 500 Internal Server Error\r\nContent-Length: 5000\r\nConnection: close\r\n\r\n{\"ok\":fal"; };
        try { r = Api.Me(s); Ok(!r.Ok && r.Error != null, "an answer that breaks off is an error, not a crash"); } catch (Exception e) { Ok(false, "an answer that breaks off: " + e.GetType().Name); }
        site.Answer = delegate { return Http("200 OK", "<html>Welcome to the hotel Wi-Fi</html>"); };
        r = Api.Me(s); Ok(!r.Ok && r.Error != null, "a page instead of data is an error");
        site.Answer = delegate { return Http("409 Conflict", "{\"ok\":false,\"code\":\"x\",\"msg\":\"Line one\\r\\nline two" + new string('!', 900) + "\"}"); };
        r = Api.Me(s); Ok(r.Msg != null && r.Msg.Length <= 300 && r.Msg.IndexOf('\n') < 0, "a text of the site is cleaned and cut before it is shown");
        Api.RestBase = "http://127.0.0.1:1/x"; r = Api.Me(s);
        Ok(r.Error == "No connection to getmastercraft.com.", "no connection: said plainly");
        site.Stop(); other.Stop();
    }

    static void TestEngine(string root, string dir)
    {
        Console.WriteLine("6. uploads: tries again later and later, never hammers the site");
        Settings.DirOverride = dir;
        var mins = new List<double>(); for (int n = 0; n < 7; n++) mins.Add(SyncEngine.RetryMinutes(n, 0));
        Ok(string.Join(",", mins) == "2,5,15,30,60,60,60", "2, 5, 15, 30, then every 60 minutes (" + string.Join(",", mins) + ")");
        Ok(SyncEngine.RetryMinutes(0, 1200) == 20 && SyncEngine.RetryMinutes(4, 60) == 60 && SyncEngine.RetryMinutes(0, 9999999) == 360, "the site can ask for more, at most 6 hours");

        string sv = Path.Combine(root, @"game\_forever_\WTF\Account\ACC9\SavedVariables"), lua = Path.Combine(sv, "Mastercraft.lua");
        Directory.CreateDirectory(sv); File.WriteAllText(lua, "MastercraftDB = { 1 }\n");
        // a character's own file next to it: must never be looked at
        string ch = Path.Combine(root, @"game\_forever_\WTF\Account\ACC9\Server\Hero\SavedVariables"); Directory.CreateDirectory(ch); File.WriteAllText(Path.Combine(ch, "Mastercraft.lua"), "PRIVATE\n");
        var site = new Site(delegate { return Http("503 Service Unavailable", "{\"ok\":false,\"code\":\"busy\",\"msg\":\"Back soon.\"}", "Retry-After: 600\r\n"); });
        Api.RestBase = site.Base;
        var s = Settings.Load(); s.SetToken("secret-key"); s.Wow = Path.Combine(root, @"game\_forever_"); s.Save();
        using (var en = new SyncEngine(s))
        {
            int idle = 0; en.Idle += delegate { idle++; };
            Ok(Wait(12000, delegate { return s.State("ACC9").Msg != null; }), "503: noted");
            int inMin = en.RetryIn("ACC9");
            Ok(site.Count("/sync/upload") == 1 && inMin >= 10 && inMin <= 12, "503 + Retry-After 600: next try in 10 to 12 minutes (" + inMin + ")");
            Ok(site.Got[0] == "ACC9|MastercraftDB = { 1 }\n", "the site gets the account and its file as the game wrote it (" + site.Got[0] + ")");
            Settings s2 = null; Ok(Wait(3000, delegate { s2 = Settings.Load(); return s2.State("ACC9").Msg == "Back soon."; }), "the reason is in the settings file");
            s2.State("ACC9").Mtime = File.GetLastWriteTimeUtc(lua).Ticks;
            using (var again = new SyncEngine(s2)) Ok(Wait(3500, delegate { return again.Pending("ACC9"); }), "and tried again at the next start");
            Ok(!en.Pending("ACC9") && !en.Quiet(), "waiting for the next try is not 'waiting for the game'");
            en.CheckAll(false); Thread.Sleep(3000);
            Ok(site.Count("/sync/upload") == 1 && en.RetryIn("ACC9") >= 10, "looking at the files does not send it again meanwhile");
            Ok(idle == 0 && !en.Working(), "a failed upload is not taken for a finished one");
            en.CheckAll(true);
            Ok(Wait(4000, delegate { return site.Count("/sync/upload") == 2; }), "Sync now does not wait");
            Ok(Wait(2000, delegate { return en.RetryIn("ACC9") > 0; }), "and is planned again after it failed");
            site.Answer = delegate { return Http("200 OK", "{\"ok\":true,\"chars\":3}"); };
            File.WriteAllText(lua, "MastercraftDB = { 2 }\n"); // the game writes a new file
            Ok(Wait(4000, delegate { return en.Pending("ACC9"); }) && en.RetryIn("ACC9") == 0, "a new save of the game: waits only until it is written");
            Ok(Wait(9000, delegate { return s.State("ACC9").At > 0; }) && s.State("ACC9").Msg == null && s.State("ACC9").Chars == 3, "then sent");
            Ok(Wait(2000, delegate { return en.Quiet(); }) && en.RetryIn("ACC9") == 0, "nothing left to do");
            Ok(Wait(1000, delegate { return idle == 1; }), "and it says so once: the craft requests are fetched then");
            int before = site.Count("/sync/upload"); en.CheckAll(false); Thread.Sleep(200);
            Ok(site.Count("/sync/upload") == before && !en.Pending("ACC9"), "an unchanged file is not sent again");

            // the player renames the WTF folder while Sync runs, the game makes a new one
            string wtf = Path.Combine(s.Wow, "WTF"); bool moved = true;
            try { Directory.Move(wtf, wtf + ".old"); } catch (Exception e) { moved = false; Console.WriteLine("  " + e.Message); }
            Ok(moved && Wait(3000, delegate { return en.Shown().Count == 0; }) && en.Quiet(), "the WTF folder can be renamed while Sync runs");
            Directory.CreateDirectory(sv); File.WriteAllText(lua, "MastercraftDB = { 3 }\n");
            Ok(Wait(12000, delegate { return site.Count("/sync/upload") == before + 1; }), "and the file in the new one is sent");
            // the site can never read this file: said once, not sent again and again
            site.Answer = delegate { return Http("422 Unprocessable Entity", "{\"ok\":false,\"code\":\"import\",\"msg\":\"Not readable.\"}"); };
            en.CheckAll(true);
            Ok(Wait(4000, delegate { return s.State("ACC9").Msg == "Not readable."; }) && en.RetryIn("ACC9") == 0 && !en.Pending("ACC9"), "a file the site cannot read: no more tries until the next save");
            // the site takes nothing from this account: said in its row, and not tried again for an hour
            string stopped = null; en.Failed += delegate (string code, ApiResult x) { stopped = code; };
            site.Answer = delegate { return Http("403 Forbidden", "{\"ok\":false,\"code\":\"not_open\",\"msg\":\"x\"}"); };
            en.CheckAll(true);
            Ok(Wait(4000, delegate { return stopped == "not_open"; }) && en.RetryIn("ACC9") >= 60 && s.State("ACC9").Msg == "The site does not take uploads from this account right now.", "uploads not taken: the reason, and the next try in an hour");
            // no connection at all: every 2 minutes, however often it failed before
            Api.RestBase = "http://127.0.0.1:1/x";
            bool two = true; for (int i = 0; i < 3; i++) { en.CheckAll(true); two &= Wait(6000, delegate { return en.RetryIn("ACC9") > 0; }) && en.RetryIn("ACC9") <= 3; }
            Ok(two && s.State("ACC9").Msg == "No connection to getmastercraft.com.", "no connection: again in 2 minutes each time");

            // the player unlinks while the file is still being read (another program has it open): it is not sent any more
            Api.RestBase = site.Base; site.Answer = delegate { return Http("401 Unauthorized", "{\"ok\":false,\"code\":\"revoked\"}"); };
            Ok(Wait(3000, delegate { return !en.Working(); }), "nothing on its way"); stopped = null; before = site.Count("/sync/upload");
            using (new FileStream(lua, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                en.CheckAll(true); Ok(Wait(3000, delegate { return en.Busy == "ACC9"; }), "a file that is in use: it waits"); Thread.Sleep(200);
                s.ForgetToken(); Api.StopSending();
            }
            Ok(Wait(6000, delegate { return en.Busy == null; }) && site.Count("/sync/upload") == before && stopped == null, "unlinked meanwhile: the file is not sent any more");
        }
        bool only = site.Got.Count > 0; lock (site.Seen) foreach (string g in site.Got) if (!g.StartsWith("ACC9|MastercraftDB = {") || g.Contains("PRIVATE")) only = false;
        Ok(only, "nothing of a character's own files");
        site.Stop();
    }
}
