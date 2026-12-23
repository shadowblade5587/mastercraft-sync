// Mastercraft Sync - the small window and the tray icon.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

namespace MastercraftSync
{
    public class MainForm : Form
    {
        const float W = 440;
        enum View { Unlinked, Linking, Linked }

        // Everything in the window is drawn; a Hit is one drawn button, link or switch. Name = what it is called for the
        // keyboard and for screen readers (null: a second place for the same thing, mouse only).
        class Hit { public RectangleF R; public string Id, Name; public Action Do; public bool On = true; public bool? Tick; }

        readonly Settings _s;
        bool _allowShow;
        SyncEngine _engine;
        InboxSync _inbox;
        string _update;                        // a newer version on the site (stays until it is installed)
        string _balloonUrl;                    // what a click on the last tray note opens
        NotifyIcon _tray;
        ToolStripMenuItem _miStartup;
        readonly List<Hit> _hits = new List<Hit>();
        readonly List<KeyValuePair<RectangleF, string>> _says = new List<KeyValuePair<RectangleF, string>>(); // the drawn texts, for screen readers
        string _hover, _down, _focus;          // _focus: the button chosen with the keyboard
        float _dpi = 1f, _scale = 1f;          // the size Windows asks for, and the one used: smaller when the window would not fit on the screen
        TextureBrush _grain;
        System.Windows.Forms.Timer _ui;
        string _msg, _msgUrl; Color _msgColor; long _msgAt; int _msgSeen; // the note under the header; _msgUrl: the page it is about
        // linking
        string _req, _secret, _code, _linkUrl; DateTime _linkUntil; Thread _poller; volatile bool _linkStop;
        bool _starting, _toldIdle;
        int _anim;

        public MainForm(bool startHidden)
        {
            _allowShow = !startHidden;
            _s = Settings.Load();
            Text = "Mastercraft Sync";
            FormBorderStyle = FormBorderStyle.None;
            MaximizeBox = false;
            StartPosition = FormStartPosition.Manual;
            BackColor = Theme.Canvas;
            DoubleBuffered = true;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            KeyPreview = true;
            using (var g = CreateGraphics()) _scale = _dpi = g.DpiX / 96f;
            ClientSize = new Size(S(W), S(560));
            _grain = Theme.Grain();
            Icon = AppIcon(32);
            ShowInTaskbar = true;

            // the app (1.3.4: there is no setup screen any more; the installer is a separate file)
            {
                WowFinder.Refresh(_s);
                _engine = new SyncEngine(_s);
                _engine.Changed += delegate { Redraw(); };
                _engine.Failed += delegate (string code, ApiResult r) { BeginInvokeSafe(delegate { OnStop(code, r); }); };
                _inbox = new InboxSync(_s, _engine);
                _inbox.Changed += delegate { Redraw(); };
                _inbox.Failed += delegate (string code, ApiResult r) { BeginInvokeSafe(delegate { OnStop(code, r); }); };
                MakeTray();
                if (_s.ToldVersion != null && Newer(_s.ToldVersion, Api.Version)) _update = _s.ToldVersion; // known since an earlier start
                if (_s.Linked) Bg.Run(delegate { _engine.CheckAll(false); RefreshMe(); });
            }
            // Only while the window is seen: every second when something moves, else now and then (for "Sent 5 min ago").
            _ui = new System.Windows.Forms.Timer { Interval = 1000 };
            _ui.Tick += delegate { _anim++; OldNote(); if (_code != null || _starting || _engine.Working() || _anim % 15 == 0) Invalidate(); };
            // ask the site now and then (every 6 h): name, accounts, newest version. No answer: again after 5 minutes.
            var meTimer = new System.Windows.Forms.Timer { Interval = 60 * 1000 };
            meTimer.Tick += delegate { if (_s.Linked && Clock.Ms >= _nextMe) Bg.Run(RefreshMe); };
            meTimer.Start();
            Place();
        }

        long _nextMe; // (Clock.Ms)

        int S(float v) { return (int)Math.Round(v * _scale); }

        // The shield, drawn at the size that is needed (window and tray). app.ico holds the same drawing for Windows itself.
        static Icon AppIcon(int size) { using (var b = Theme.ShieldBitmap(size)) return Icon.FromHandle(b.GetHicon()); }

        void Place()
        {
            var wa = Screen.PrimaryScreen.WorkingArea;
            Location = new Point(Math.Max(wa.Left, wa.Right - Width - S(16)), Math.Max(wa.Top, wa.Bottom - Height - S(16)));
        }

        // The free part of the screen that holds the title. (Not of the screen that holds most of the window: that can change with each
        // change of size, and then the window would go to and fro between two screens for ever.)
        Rectangle Free { get { return Screen.FromPoint(new Point(Left + 100, Top + 20)).WorkingArea; } }

        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.ClassStyle |= 0x20000; // drop shadow
                cp.Style &= ~0x10000;     // WS_MAXIMIZEBOX: a double click on the title must not fill the screen (without a border MaximizeBox does nothing)
                return cp;
            }
        }
        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            try { int pref = 2; DwmSetWindowAttribute(Handle, 33, ref pref, 4); } catch { } // Windows 11 round corners
        }
        protected override void SetVisibleCore(bool value)
        {
            if (!_allowShow) { value = false; if (!IsHandleCreated) CreateHandle(); }
            base.SetVisibleCore(value);
        }
        protected override void OnVisibleChanged(EventArgs e)
        {
            base.OnVisibleChanged(e);
            if (_ui != null) _ui.Enabled = Visible;
            if (_inbox != null) _inbox.Seen = Visible;
        }
        protected override void OnActivated(EventArgs e) { base.OnActivated(e); if (_inbox != null) _inbox.Opened(); }
        public void ShowMe()
        {
            _allowShow = true;
            if (!_engine.FolderThere) Bg.Run(delegate { WowFinder.Refresh(_s); Redraw(); }); // the game was installed or moved, or its drive is back
            _inbox.Opened();
            if (!Visible) { Place(); Show(); }
            if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
            Activate(); BringToFront();
        }
        void HideMe()
        {
            Hide();
            if (_tray == null || (_s.Linked ? _s.ToldTray : _toldIdle)) return;
            if (_s.Linked) { _s.ToldTray = true; _s.Save(); } else _toldIdle = true;
            Tell("Mastercraft Sync is still running", "Its icon is next to the clock (maybe under the ^ arrow). " + (!_s.Linked ? "This PC is not linked, so nothing is sent." : _s.Wow == null ? "It still needs your WoW Forever folder." : "Your data is sent after each log out.") + " To close it fully: right-click the icon, then Quit.", ToolTipIcon.Info, null);
        }
        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (e.CloseReason == CloseReason.UserClosing && !_quitting) { e.Cancel = true; HideMe(); return; }
            base.OnFormClosing(e);
        }
        bool _quitting;
        public void Quit()
        {
            _quitting = true;
            _linkStop = true;
            if (_inbox != null) _inbox.Dispose();
            if (_engine != null) _engine.Dispose();
            if (_tray != null) { _tray.Visible = false; _tray.Dispose(); }
            Application.Exit();
        }
        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Escape) { HideMe(); }
            base.OnKeyDown(e);
        }

        void Redraw() { BeginInvokeSafe(delegate { Invalidate(); }); }
        void BeginInvokeSafe(MethodInvoker m) { try { if (IsHandleCreated && !IsDisposed) BeginInvoke(m); } catch { } }

        /* ---------------- tray ---------------- */
        void MakeTray()
        {
            _tray = new NotifyIcon { Icon = AppIcon(SystemInformation.SmallIconSize.Width), Text = "Mastercraft Sync", Visible = true };
            var m = new ContextMenuStrip { Renderer = new TavernMenu(), ShowImageMargin = false, ShowCheckMargin = true, Font = Theme.Text(14 * _dpi) };
            var open = new ToolStripMenuItem("Open Mastercraft Sync", null, delegate { ShowMe(); }) { Font = Theme.TextBold(14 * _dpi) };
            m.Items.Add(open);
            m.Items.Add(new ToolStripMenuItem("Sync now", null, delegate { ShowMe(); SyncNow(); }));
            m.Items.Add(new ToolStripSeparator());
            _miStartup = new ToolStripMenuItem("Start with Windows", null, delegate { SetStartup(!Autostart.On); });
            m.Items.Add(_miStartup);
            m.Items.Add(new ToolStripMenuItem("What is sent?", null, delegate { ShowMe(); WhatIsSent(); }));
            m.Items.Add(new ToolStripMenuItem("Terms of use", null, delegate { OpenUrl(Api.Site + "/terms/#sync"); }));
            m.Items.Add(new ToolStripSeparator());
            m.Items.Add(new ToolStripMenuItem("Quit", null, delegate { Quit(); }));
            m.Opening += delegate { _miStartup.Checked = Autostart.On; };
            _tray.ContextMenuStrip = m;
            _tray.MouseClick += delegate (object o, MouseEventArgs e) { if (e.Button == MouseButtons.Left) ShowMe(); };
            _tray.MouseMove += delegate { string t = Tip(); if (_tray.Text != t) _tray.Text = t; };
            _tray.BalloonTipClicked += delegate { if (_balloonUrl != null) OpenUrl(_balloonUrl); else ShowMe(); };
            _tray.BalloonTipClosed += delegate { _balloonUrl = null; };
        }

        // A note at the icon. It says itself what a click on it opens (url null: the window): Windows does not tell when a clicked note is gone.
        void Tell(string title, string text, ToolTipIcon icon, string url)
        {
            if (_tray == null) return;
            _balloonUrl = url;
            _tray.ShowBalloonTip(8000, title, text, icon);
        }

        // The text at the icon when the mouse is over it (63 letters at most): what the app is doing.
        string Tip()
        {
            if (!_s.Linked) return "Mastercraft Sync: not linked, nothing is sent";
            if (_s.Wow == null) return "Mastercraft Sync: pick your WoW Forever folder";
            if (!_engine.FolderThere) return "Mastercraft Sync: the WoW folder is not there right now";
            long at = 0;
            foreach (string a in _engine.Shown()) { var st = _engine.State(a); if (st.Msg != null) return "Mastercraft Sync: not sent yet, see its window"; at = Math.Max(at, st.At); }
            return at > 0 ? "Mastercraft Sync: last sent " + Ago(at) : "Mastercraft Sync: nothing sent yet";
        }

        /* ---------------- actions ---------------- */
        void SyncNow()
        {
            if (!_s.Linked) { ShowMe(); return; }
            _msg = null;
            if (_s.Wow == null) { Note(PickFirst, Theme.QYellow); ShowMe(); return; }
            Note("The game saves what is new when you log out or type /reload. It is then sent by itself.", Theme.InkSoft);
            Bg.Run(delegate { _engine.CheckAll(true); _inbox.AfterUploads(); RefreshMe(); });
            Invalidate();
        }

        const string PickFirst = "Pick your WoW Forever folder first.", NoStartup = "Windows did not let the app change your Startup folder. Start with Windows is still ";
        void SetStartup(bool on)
        {
            if (!Autostart.Set(on)) { Note(NoStartup + (on ? "off." : "on."), Theme.QOrange); ShowMe(); }
            else if (_msg != null && _msg.StartsWith(NoStartup, StringComparison.Ordinal)) _msg = null;
            Invalidate();
        }

        void Note(string m, Color c, string url = null) { _msg = m; _msgColor = c; _msgUrl = url; _msgAt = SyncEngine.DateTimeOffsetNow(); _msgSeen = 0; Redraw(); }
        // A good or neutral note goes after half a minute on the screen, a warning as soon as something was sent after it.
        void OldNote()
        {
            if (_msg == null) return;
            bool old = _msg == PickFirst && _s.Wow != null; // found meanwhile
            if (_msgColor != Theme.QYellow && _msgColor != Theme.QOrange) old |= ++_msgSeen > 30;
            else foreach (string a in _engine.Shown()) if (_engine.State(a).At > _msgAt) old = true;
            if (old) { _msg = null; Invalidate(); }
        }

        // The same facts as in README.md and installer\terms.txt: a change there belongs here too.
        void WhatIsSent()
        {
            // 1.3.3 and older made the id from a Windows id; it stays until this PC is linked again (Settings.FreshDevice)
            string id = _s.Linked && _s.DeviceV < 2 ? "an id of this PC (1.3.3 and older made it from a Windows id; unlink this PC and link it again for a random one)" : "a random id of this PC";
            MessageBox.Show(this,
                // (short enough for a full HD screen at 200 %: a message box that is too tall hides its button behind the task bar)
                "Mastercraft Sync sends one file of each WoW account to getmastercraft.com: Mastercraft.lua, the data of the Mastercraft addon. It holds your characters (professions, recipes, gold, bags, bank and mail) and what the addon saw in the game, such as prices, other crafters and Trade chat posts with the names of the players.\n\n" +
                "It goes out when you link this PC, each time the game has saved it (at log out or /reload) and when you press Sync now, never before you link this PC or after you press Unlink this PC. The app reads no other data of the game and no passwords.\n\n" +
                "With the file goes the name of its WoW account folder. Every request holds the version of this app, the word Windows and, once linked, the link key and " + id + ". When you link, the name of this PC goes with that id, so you can tell your PCs apart on the site.\n\n" +
                "Once linked, the app also asks the site for your account name, the newest version of the app and craft requests that other players sent you." +
                (_inbox.GameReads ? " For the small addon Mastercraft_Inbox it writes them into Mastercraft_Inbox.lua next to that file, only while WoW is closed." : "") + "\n\n" +
                "The log: " + Path.Combine(Settings.Dir, "sync.log") + "\n" +
                "The source code: github.com/shadowblade5587/mastercraft-sync",
                "What Mastercraft Sync sends", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }

        // Opens a page of getmastercraft.com in the player's browser. Any other address is ignored (Api.OwnPage).
        static void OpenUrl(string u) { u = Api.OwnPage(u); if (u != null) try { Process.Start(new ProcessStartInfo(u) { UseShellExecute = true }); } catch { } }

        void PickFolder()
        {
            using (var d = new FolderBrowserDialog())
            {
                d.Description = "Pick your World of Warcraft folder (or the _forever_ folder inside it).";
                d.ShowNewFolderButton = false;
                if (_s.Wow != null) d.SelectedPath = _s.Wow;

                if (d.ShowDialog(this) != DialogResult.OK) return;
                string n = WowFinder.Normalize(d.SelectedPath);
                if (n == null) { Note("WoW Forever was not found in that folder. Pick the World of Warcraft folder. Is the game new here? Then log in to it once first.", Theme.QOrange); return; }
                _s.Wow = n; _s.Save();
                Note("Found WoW Forever in " + n, Theme.QGreen);
                if (_s.Linked) { _engine.CheckAll(false); _inbox.AfterUploads(); }
            }
        }

        void RefreshMe()
        {
            _nextMe = Clock.Ms + 5 * 60000;
            ApiResult r = Api.Me(_s);
            if (r.Key == null || r.Key != _s.GetToken()) return; // unlinked meanwhile, or an answer to an older link
            if (r.Ok)
            {
                _nextMe = Clock.Ms + 6 * 3600000;
                _s.Name = InboxLua.Clean(r.Get("name"), 48);
                object o;
                if (r.Json.TryGetValue("accounts", out o) && o is Dictionary<string, object>)
                    foreach (var kv in (Dictionary<string, object>)o)
                    {
                        var d = kv.Value as Dictionary<string, object>;
                        if (d == null) continue;
                        var st = _engine.State(kv.Key);
                        object lab, n;
                        if (d.TryGetValue("label", out lab) && lab != null) st.Label = InboxLua.Clean(lab.ToString(), 48);
                        int chars; if (d.TryGetValue("n", out n) && n != null && int.TryParse(n.ToString(), out chars)) st.Chars = chars;
                    }
                _s.Save();
                string latest = r.Get("latest");
                if (!string.IsNullOrEmpty(latest) && Newer(latest, Api.Version))
                {
                    _update = latest;
                    if (_s.ToldVersion != latest)
                    {
                        _s.ToldVersion = latest; _s.Save();
                        BeginInvokeSafe(delegate { Tell("Mastercraft Sync " + latest + " is out", "Click here to get it from getmastercraft.com.", ToolTipIcon.Info, Api.UpdatePage); });
                    }
                }
                else _update = null;
                Redraw();
                return;
            }
            string code = r.Code;
            if (code == "revoked" || code == "plan_ended" || code == "not_open") BeginInvokeSafe(delegate { OnStop(code, r); });
        }
        static bool Newer(string a, string b)
        {
            try { return new Version(a) > new Version(b); } catch { return false; }
        }

        // The site stopped us: this PC was removed, the plan lapsed, or the app is not open to this player yet.
        void OnStop(string code, ApiResult r)
        {
            if (code == "revoked" && (r.Key == null || r.Key != _s.GetToken())) return; // this PC was unlinked here, or linked again, meanwhile
            Settings.Log("Stopped by the site: " + code);
            if (code == "revoked")
            {
                _s.ForgetToken();
                Note("This PC was unlinked on the site. It sends nothing until you link it again.", Theme.QOrange);
                Tell("Mastercraft Sync", "This PC was unlinked on getmastercraft.com. It sends nothing now. Click here to link it again.", ToolTipIcon.Warning, null);
            }
            // 1.3.0: free for all. An older site that still answers plan_ended / not_open gets a plain note, no plan or
            // payment words, and nothing is marked ended (the next upload simply tries again).
            else Note("The site does not take uploads from this account right now. Your files stay safe on this PC.", Theme.QYellow);
            Invalidate();
        }

        void StartLink()
        {
            if (_starting || _code != null) return; // one page and one seal at a time
            _msg = null; _starting = true; Invalidate();
            Bg.Run(delegate
            {
                ApiResult r = null;
                try { _s.FreshDevice(); r = Api.Start(_s); }
                finally { BeginInvokeSafe(delegate { _starting = false; Started(r ?? new ApiResult()); }); }
            });
        }
        void Started(ApiResult r)
        {
            if (!r.Ok) { Note(r.Msg ?? r.Error ?? (r.Status > 0 ? "The site answered " + r.Status + ". Try again later." : "Something went wrong on this PC. Try again."), Theme.QOrange); return; }
            string page = Api.OwnPage(r.Get("url"));
            if (page == null || string.IsNullOrEmpty(r.Get("code")) || string.IsNullOrEmpty(r.Get("req"))) { Note("The site sent an answer this version does not understand. Try again later.", Theme.QOrange); return; }
            _req = r.Get("req"); _secret = r.Get("secret"); _code = InboxLua.Clean(r.Get("code"), 12); _linkUrl = page;
            _linkUntil = DateTime.UtcNow.AddSeconds(590);
            Settings.Log("Link page opened");
            OpenUrl(_linkUrl);
            _linkStop = false;
            _poller = new Thread(delegate () { Bg.Safe(PollLoop); }) { IsBackground = true };
            _poller.Start();
            Invalidate();
        }
        void CancelLink() { _linkStop = true; _req = null; _code = null; Invalidate(); }

        void PollLoop()
        {
            string req = _req, secret = _secret;
            while (!_linkStop && DateTime.UtcNow < _linkUntil)
            {
                Thread.Sleep(3000);
                if (_linkStop || req != _req) return;
                ApiResult r = Api.Poll(req, secret);
                if (r.Status == 429) Thread.Sleep(12000); // asked too often: slower
                if (r.Error != null) continue;
                string st = r.Get("st");
                if (st == "pending" || (st == null && (r.Status == 429 || r.Status >= 500))) continue; // the site is busy: ask again
                BeginInvokeSafe(delegate
                {
                    if (req != _req) return;
                    Settings.Log("Link answer: " + st + " " + r.Code);
                    _req = null; _code = null;
                    if (st == "approved" && Api.GoodKey(r.Get("token")))
                    {
                        _s.NewLink(r.Get("token")); _s.Name = InboxLua.Clean(r.Get("name"), 48); _s.Save();
                        Note("Linked to " + (string.IsNullOrEmpty(_s.Name) ? "your account" : _s.Name) + (_engine.Shown().Count > 0 ? ". Your data is on its way." : ".") + " Not your account? Press Unlink this PC below.", Theme.QGreen);
                        Bg.Run(delegate { _engine.CheckAll(true); _inbox.AfterUploads(); RefreshMe(); });
                    }
                    else if (st == "approved") Note("The site sent an answer this version does not understand. Try again later.", Theme.QOrange);
                    else if (st == "full") Note(Full, Theme.QOrange, PcsPage);
                    else if (r.Code == "plan_ended" || r.Code == "not_open") Note("The site cannot link this account right now. Try again later.", Theme.QYellow);
                    else if (st == "denied") Note("Not linked: the request was refused on the site.", Theme.QYellow);
                    else Note("The link ran out of time. Press Link this PC again.", Theme.QYellow);
                    Invalidate();
                });
                return;
            }
            BeginInvokeSafe(delegate { if (req == _req) { _req = null; _code = null; if (!_linkStop) Note("The link ran out of time. Press Link this PC again.", Theme.QYellow); Invalidate(); } });
        }

        static readonly string PcsPage = Api.Site + "/ledger/#sync"; // the player's linked PCs, each with its own Remove
        const string Full = "No more PCs can be linked to this account. Remove one of them on the site first, then press Link this PC again.";
        void Unlink()
        {
            if (MessageBox.Show(this, "Unlink this PC from your account? Mastercraft Sync sends nothing until you link it again.", "Mastercraft Sync", MessageBoxButtons.OKCancel, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.OK) return;
            if (_quitting) return; // the app was told to close (an update) while the question was open: Windows then answers it with OK
            // First here, then on the site: from now on nothing is sent, also when the site is slow or the app is closed meanwhile.
            string key = _s.GetToken(), device = _s.Device;
            _s.ForgetToken();
            Api.StopSending();
            Note("This PC is unlinked here and sends nothing any more. Telling the site...", Theme.InkSoft);
            Bg.Run(delegate
            {
                ApiResult r = null;
                try { r = Api.Unlink(device, key, 15000); }
                finally { BeginInvokeSafe(delegate
                {
                    if (_s.Linked || _code != null || _starting) return; // the player links it again already
                    if (r != null && (r.Ok || r.Code == "revoked")) Note("This PC is unlinked. It sends nothing any more.", Theme.InkSoft);
                    else Note("This PC is unlinked here and sends nothing any more. The site could not be told, so this PC may still be in your list there: please remove it there too.", Theme.QYellow, PcsPage);
                }); }
            });
        }

        View Current
        {
            get
            {
                if (_code != null) return View.Linking;
                return _s.Linked ? View.Linked : View.Unlinked;
            }
        }

        /* ---------------- painting ---------------- */
        // An error while drawing goes to the log. Without this WinForms shows a red cross instead of the window until the next start.
        string _paintErr;
        protected override void OnPaint(PaintEventArgs e)
        {
            try { PaintAll(e.Graphics); }
            catch (Exception x) { if (x.Message != _paintErr) { _paintErr = x.Message; Settings.Log("Problem: " + x); } }
        }
        void PaintAll(Graphics g)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.ScaleTransform(_scale, _scale);
            _hits.Clear(); _says.Clear();
            float H = ClientSize.Height / _scale;

            // background: canvas + ember glow at the top + grain
            using (var b = new LinearGradientBrush(new RectangleF(0, 0, W, H), Theme.Hex("#1A110B"), Theme.Canvas, 90f)) g.FillRectangle(b, 0, 0, W, H);
            using (var gp = new GraphicsPath())
            {
                gp.AddEllipse(-W * .2f, -H * .35f, W * 1.4f, H * .6f);
                using (var pg = new PathGradientBrush(gp) { CenterColor = Theme.A(Theme.Ember, .10), SurroundColors = new[] { Color.Transparent } }) g.FillPath(pg, gp);
            }
            g.FillRectangle(_grain, 0, 0, W, H);

            float y = TitleBar(g);
            switch (Current)
            {
                case View.Unlinked: y = PaintUnlinked(g, y); break;
                case View.Linking: y = PaintLinking(g, y); break;
                default: y = PaintLinked(g, y); break;
            }
            Theme.Frame(g, new RectangleF(0, 0, W, H));
            var fh = Find(_focus);
            if (fh != null) using (var p = Theme.Round(RectangleF.Inflate(fh.R, 3, 3), 8)) using (var pen = new Pen(Theme.GoldHi, 1.6f)) g.DrawPath(pen, p);

            // Too tall for this screen (a small laptop at 175 %): everything is drawn a little smaller, so nothing is cut off.
            float fit = Math.Min(_dpi, (Free.Height - 16) / (y + 26));
            if (fit < _scale - .004f || fit > _scale * 1.06f) { _scale = fit; Redraw(); }
            int want = S(y + 26);
            if (Math.Abs(want - ClientSize.Height) > 1 || ClientSize.Width != S(W))
                BeginInvokeSafe(delegate
                {
                    var wa = Free;
                    int bottom = Math.Min(Bottom, wa.Bottom - S(8)); // it grows and shrinks at its top, and never ends behind the taskbar
                    ClientSize = new Size(S(W), want);
                    Top = Math.Max(wa.Top, bottom - Height);
                    Invalidate();
                });
        }

        float TitleBar(Graphics g)
        {
            Theme.Shield(g, new RectangleF(22, 16, 34, 34));
            using (var b = Theme.GoldBrush(new RectangleF(66, 18, 260, 24), 90f)) g.DrawString("MASTERCRAFT", Theme.Display(19), b, 64, 15);
            using (var b = new SolidBrush(Theme.InkDim)) g.DrawString("SYNC  ·  FREE TO USE", Theme.Display(10.5f), b, 66, 38);
            var xr = new RectangleF(W - 52, 14, 34, 34);
            Add(xr, "close", delegate { HideMe(); }, "Close the window, Sync keeps running");
            using (var pen = new Pen(_hover == "close" ? Theme.GoldHi : Theme.InkSoft, 1.8f) { StartCap = LineCap.Round, EndCap = LineCap.Round })
            {
                if (_hover == "close") using (var bb = new SolidBrush(Theme.A(Theme.Gold, .1))) using (var p = Theme.Round(xr, 8)) g.FillPath(bb, p);
                float c = xr.X + 17, d = xr.Y + 17;
                g.DrawLine(pen, c - 6, d - 6, c + 6, d + 6); g.DrawLine(pen, c + 6, d - 6, c - 6, d + 6);
            }
            // gold rule under the title
            using (var b = new LinearGradientBrush(new RectangleF(22, 64, W - 44, 1), Theme.A(Theme.Gold, 0), Theme.A(Theme.Gold, .55), 0f))
            {
                var cb = new ColorBlend { Colors = new[] { Theme.A(Theme.Gold, 0), Theme.A(Theme.Gold, .6), Theme.A(Theme.Gold, 0) }, Positions = new[] { 0f, .5f, 1f } };
                b.InterpolationColors = cb;
                g.FillRectangle(b, 22, 64, W - 44, 1);
            }
            return 78;
        }

        float Para(Graphics g, string t, Font f, Color c, float x, float y, float w)
        {
            var sz = g.MeasureString(t, f, (int)w);
            using (var b = new SolidBrush(c)) g.DrawString(t, f, b, new RectangleF(x, y, w, sz.Height + 2));
            Say(new RectangleF(x, y, w, sz.Height), t);
            return y + sz.Height;
        }
        float Message(Graphics g, float y)
        {
            if (string.IsNullOrEmpty(_msg)) return y;
            float h = g.MeasureString(_msg, Theme.Text(13.5f), (int)(W - 82)).Height + 14;
            if (_msgUrl != null) h += 20;
            var r = new RectangleF(24, y, W - 48, h);
            using (var p = Theme.Round(r, 8))
            {
                using (var b = new SolidBrush(Theme.A(_msgColor, .08))) g.FillPath(b, p);
                using (var pen = new Pen(Theme.A(_msgColor, .45), 1)) g.DrawPath(pen, p);
            }
            Theme.Dot(g, 38, y + 15, _msgColor);
            float ly = Para(g, _msg, Theme.Text(13.5f), Theme.Ink, 50, y + 6, W - 82);
            if (_msgUrl != null) LinkText(g, "See your linked PCs", 47, ly + 1, "msglink", delegate { OpenUrl(_msgUrl); }, Theme.Gold);
            return y + h + 12;
        }
        void Add(RectangleF r, string id, Action a, string name) { _hits.Add(new Hit { R = r, Id = id, Do = a, Name = name }); }
        void Say(RectangleF r, string t) { _says.Add(new KeyValuePair<RectangleF, string>(r, t)); }
        Hit Find(string id) { return id == null ? null : _hits.Find(delegate (Hit h) { return h.Id == id && h.On; }); }
        void Btn(Graphics g, RectangleF r, string id, string text, bool gold, Action a, bool on = true)
        {
            _hits.Add(new Hit { R = r, Id = id, Do = a, On = on, Name = text });
            Theme.Button(g, r, text, gold, _hover == id, on, _down == id);
        }
        void LinkText(Graphics g, string t, float x, float y, string id, Action a, Color c, bool right = false)
        {
            var f = Theme.TextBold(13.5f);
            var sz = g.MeasureString(t, f);
            if (right) x -= sz.Width;
            var r = new RectangleF(x, y, sz.Width, sz.Height);
            Add(r, id, a, id == "folder" ? t + " the WoW Forever folder" : id == "requests" ? "Craft requests: " + t : t);
            using (var b = new SolidBrush(_hover == id ? Theme.GoldHi : c)) g.DrawString(t, f, b, x, y);
            if (_hover == id) using (var pen = new Pen(Theme.GoldHi, 1)) g.DrawLine(pen, x + 3, r.Bottom - 3, r.Right - 3, r.Bottom - 3);
        }
        float ToggleRow(Graphics g, float y, string label, bool on, Action a, string id)
        {
            var r = new RectangleF(24, y, W - 48, 42);
            _hits.Add(new Hit { R = r, Id = id, Do = a, Name = label, Tick = on });
            using (var b = new SolidBrush(Theme.Ink)) g.DrawString(label, Theme.TextBold(15), b, 26, y + 10);
            Theme.Toggle(g, new RectangleF(W - 24 - 46, y + 10, 46, 24), on, _hover == id);
            return y + 46;
        }
        float FolderRow(Graphics g, float y)
        {
            using (var b = new SolidBrush(Theme.InkDim)) g.DrawString("WOW FOREVER FOLDER", Theme.Display(10.5f), b, 26, y);
            string p = _s.Wow ?? "Not found yet";
            Say(new RectangleF(26, y, W - 130, 38), "WoW Forever folder: " + p);
            var f = Theme.Text(13.5f);
            var fmt = new StringFormat { Trimming = StringTrimming.EllipsisPath, FormatFlags = StringFormatFlags.NoWrap };
            using (var b = new SolidBrush(_s.Wow == null ? Theme.QOrange : Theme.Rune)) g.DrawString(p, f, b, new RectangleF(26, y + 17, W - 130, 22), fmt);
            LinkText(g, _s.Wow == null ? "Choose" : "Change", W - 26, y + 15, "folder", PickFolder, Theme.Gold, true);
            return y + 46;
        }
        void Rule(Graphics g, float y) { using (var pen = new Pen(Theme.A(Theme.Edge, .9f), 1)) g.DrawLine(pen, 24, y, W - 24, y); }

        float PaintUnlinked(Graphics g, float y)
        {
            y += 4;
            var r = new RectangleF(24, y, W - 48, 10);
            float inner = y + 18;
            // measure first, then draw the panel behind
            string t = "Your browser opens getmastercraft.com. Sign in there, check that the page shows the same seal as this window, then press Link this PC on the page. No game data is sent before that. The site will show this PC as " + Environment.MachineName + ".";
            float th = g.MeasureString(t, Theme.Text(14.5f), (int)(W - 88)).Height;
            r.Height = 18 + 30 + th + 14 + 46 + 20;
            Theme.Panel(g, r, 12, true);
            using (var b = new SolidBrush(Theme.GoldHi)) g.DrawString("Link this PC", Theme.Display(20), b, 44, inner);
            inner += 34;
            inner = Para(g, t, Theme.Text(14.5f), Theme.InkSoft, 44, inner, W - 88) + 14;
            Btn(g, new RectangleF(44, inner, W - 88, 46), "link", _starting ? "Opening your browser..." : "Link this PC", true, StartLink, !_starting);
            y = r.Bottom + 14;
            y = Message(g, y);
            y = AccountsList(g, y, false);
            y = Footer(g, y, false);
            return y;
        }

        float PaintLinking(Graphics g, float y)
        {
            y += 4;
            string intro = "The page in your browser must show this same seal. If it does, press Link this PC there. If it does not, press Cancel here. Not signed in there? Copy the link into the browser you use for the site.";
            float ih = g.MeasureString(intro, Theme.Text(14f), (int)(W - 88)).Height;
            var r = new RectangleF(24, y, W - 48, 18 + 34 + ih + 12 + 64 + 14 + 42 + 10 + 22 + 14);
            Theme.Panel(g, r, 12, true);
            float iy = y + 18;
            using (var b = new SolidBrush(Theme.GoldHi)) g.DrawString("Approve it on the site", Theme.Display(19), b, 44, iy);
            iy += 34;
            iy = Para(g, intro, Theme.Text(14f), Theme.InkSoft, 44, iy, W - 88) + 12;
            var cr = new RectangleF(70, iy, W - 140, 64);
            using (var p = Theme.Round(cr, 12))
            {
                using (var b = new SolidBrush(Theme.A(Color.Black, .35))) g.FillPath(b, p);
                using (var pen = new Pen(Theme.A(Theme.Rune, .5), 1)) g.DrawPath(pen, p);
            }
            using (var b = new SolidBrush(Theme.Rune))
                g.DrawString(Spaced(_code ?? ""), Theme.Display(30), b, cr, new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center });
            iy += 64 + 14;
            // the link itself: click the box or the button to copy it
            var lr = new RectangleF(44, iy, W - 88 - 104, 42);
            Add(lr, "linkbox", CopyLink, null);
            Say(cr, "The seal: " + _code);
            using (var p = Theme.Round(lr, 8))
            {
                using (var b = new SolidBrush(Theme.A(Color.Black, .4))) g.FillPath(b, p);
                using (var pen = new Pen(_hover == "linkbox" ? Theme.Gold : Theme.Edge, 1)) g.DrawPath(pen, p);
            }
            using (var b = new SolidBrush(Theme.Rune))
                g.DrawString(ShortLink(_linkUrl), Theme.Text(12f), b, new RectangleF(lr.X + 10, lr.Y + 4, lr.Width - 16, lr.Height - 6), new StringFormat { Trimming = StringTrimming.EllipsisCharacter, LineAlignment = StringAlignment.Center });
            bool copied = DateTime.UtcNow < _copiedUntil;
            Btn(g, new RectangleF(W - 44 - 96, iy, 96, 42), "copy", copied ? "Copied" : "Copy link", true, CopyLink);
            iy += 42 + 10;
            string dots = new string('.', 1 + _anim % 3);
            int left = Math.Max(0, (int)(_linkUntil - DateTime.UtcNow).TotalSeconds);
            using (var b = new SolidBrush(Theme.InkDim))
                g.DrawString("Waiting for you" + dots + "   " + (left / 60) + ":" + (left % 60).ToString("00") + " left", Theme.Text(13.5f), b, new RectangleF(24, iy, W - 48, 20), new StringFormat { Alignment = StringAlignment.Center });
            y = r.Bottom + 14;
            Btn(g, new RectangleF(24, y, W - 48 - 130, 44), "again", "Open in browser", false, delegate { OpenUrl(_linkUrl); });
            Btn(g, new RectangleF(W - 24 - 120, y, 120, 44), "cancel", "Cancel", false, CancelLink);
            return y + 50;
        }
#if DEVTOOLS
        public void DemoLink() { _code = "XNR-KE3"; _linkUrl = Api.Site + "/?mc_link=4ad6926e4e1cee623bed3feba50b3b7d"; _linkUntil = DateTime.UtcNow.AddMinutes(9); }
        public void DemoUpdate() { if (Settings.DirOverride == null) return; _s.SetToken("shot"); _update = "1.3.6"; } // screenshots only, on the temp copy
        public void DemoLinked() { if (Settings.DirOverride == null) return; _s.SetToken("shot"); _s.Name = "Adventurer"; _update = null; } // screenshots only
        public void DemoOffline() { DemoLinked(); _engine.CheckAll(true); }
        public void DemoFull() { if (Settings.DirOverride != null) Note(Full, Theme.QOrange, PcsPage); }
#endif
        DateTime _copiedUntil;
        void CopyLink()
        {
            if (string.IsNullOrEmpty(_linkUrl)) return;
            try { Clipboard.SetText(_linkUrl); _copiedUntil = DateTime.UtcNow.AddSeconds(2); Settings.Log("Link copied"); } catch { }
            Invalidate();
        }
        // The link works for whoever has it (for 10 minutes): in the window, and so in a screenshot, only its beginning is seen.
        static string ShortLink(string u) { int i = u == null ? -1 : u.IndexOf("mc_link=", StringComparison.Ordinal); return i < 0 || u.Length <= i + 12 ? "" : u.Substring(0, i + 12) + "..."; }
        static string Spaced(string s) { return string.Join(" ", s.ToCharArray()); } // with its dash, like on the site

        float PaintLinked(Graphics g, float y)
        {
            y += 4;
            var r = new RectangleF(24, y, W - 48, 66);
            Theme.Panel(g, r, 12, true);
            // 1.3.0: free for every player - no plan line, no "plan ended / Renew" card
            Theme.Dot(g, 44, y + 22, Theme.QGreen);
            Say(r, "Linked to " + (string.IsNullOrEmpty(_s.Name) ? "your account" : _s.Name) + ". This PC: " + Environment.MachineName);
            using (var b = new SolidBrush(Theme.Ink)) g.DrawString("Linked to " + (string.IsNullOrEmpty(_s.Name) ? "your account" : _s.Name), Theme.TextBold(16), b, new RectangleF(58, y + 11, W - 130, 24), new StringFormat { Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap });
            using (var b = new SolidBrush(Theme.InkSoft)) g.DrawString("This PC: " + Environment.MachineName, Theme.Text(13), b, new RectangleF(58, y + 35, W - 110, 20), new StringFormat { Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap });
            y = r.Bottom + 14;
            y = UpdateRow(g, y);
            y = Message(g, y);
            y = AccountsList(g, y, true);
            y = RequestsRow(g, y);
            // 1.3.1: My Ledger is off the site - Sync now alone, full width
            Btn(g, new RectangleF(24, y + 2, W - 48, 46), "sync", _engine.Busy != null ? "Sending..." : "Sync now", true, SyncNow, _engine.Busy == null);
            y += 62;
            return Footer(g, y, true);
        }

        // A newer version: stays until it is installed, with its own button (the message line can be taken by sync notes).
        float UpdateRow(Graphics g, float y)
        {
            if (_update == null) return y;
            var r = new RectangleF(24, y, W - 48, 52);
            using (var p = Theme.Round(r, 10))
            {
                using (var b = new SolidBrush(Theme.A(Theme.Rune, .08))) g.FillPath(b, p);
                using (var pen = new Pen(Theme.A(Theme.Rune, .45), 1)) g.DrawPath(pen, p);
            }
            Theme.Dot(g, 40, y + 26, Theme.Rune);
            Say(r, "Version " + _update + " is out. You have " + Api.Version + ".");
            using (var b = new SolidBrush(Theme.Ink)) g.DrawString("Version " + _update + " is out", Theme.TextBold(14.5f), b, 52, y + 7);
            using (var b = new SolidBrush(Theme.InkSoft)) g.DrawString("You have " + Api.Version + ". Get it from getmastercraft.com.", Theme.Text(12.5f), b, 52, y + 27);
            Btn(g, new RectangleF(W - 24 - 10 - 104, y + 9, 104, 34), "update", "Download", true, delegate { OpenUrl(Api.UpdatePage); });
            return r.Bottom + 12;
        }

        // Craft requests from the site: how many are open there, or went into the game, or why they wait.
        float RequestsRow(Graphics g, float y)
        {
            // 1.3.0: shown only while there are open requests (the crafter pages are off; no empty "None open" row)
            if (_inbox == null || _s.InboxCount <= 0) return y;
            using (var b = new SolidBrush(Theme.InkDim)) g.DrawString("CRAFT REQUESTS", Theme.Display(11), b, 26, y);
            if (!_inbox.GameReads) // they are on the site only
            {
                LinkText(g, _s.InboxCount + " open on the site", W - 26, y - 2, "requests", delegate { OpenUrl(Api.Site + "/ledger/#requests"); }, Theme.Gold, true);
                return y + 30;
            }
            string t; Color c;
            if (_inbox.Waiting) { t = "WoW is open: they come in after you close it"; c = Theme.QYellow; }
            else if (_inbox.Blocked) { t = "Not in the game: the file could not be written"; c = Theme.QOrange; }
            else if (_s.InboxAt > 0) { t = (_s.InboxCount == 0 ? "None open" : _s.InboxCount + " open") + "  ·  in the game " + Ago(_s.InboxAt); c = _s.InboxCount > 0 ? Theme.QGreen : Theme.InkSoft; }
            else { t = "Not fetched yet"; c = Theme.InkDim; }
            var f = Theme.Text(12.5f);
            var sz = g.MeasureString(t, f);
            using (var b = new SolidBrush(c)) g.DrawString(t, f, b, W - 26 - sz.Width, y - 1);
            Theme.Dot(g, W - 26 - sz.Width - 8, y + 8, c);
            Say(new RectangleF(24, y - 2, W - 48, 22), "Craft requests: " + t + ".");
            return y + 30;
        }

        float AccountsList(Graphics g, float y, bool status)
        {
            var list = _engine.Shown();
            bool there = _s.Wow == null || _engine.FolderThere;
            using (var b = new SolidBrush(Theme.InkDim)) g.DrawString("WOW ACCOUNTS", Theme.Display(11), b, 26, y);
            if (_s.Wow != null && there)
            {
                string w = status ? "Sent after each log out" : "Found " + list.Count;
                var f = Theme.Text(12.5f);
                var sz = g.MeasureString(w, f);
                using (var b = new SolidBrush(status ? Theme.QGreen : Theme.InkDim)) g.DrawString(w, f, b, W - 26 - sz.Width, y - 1);
                if (status) Theme.Dot(g, W - 26 - sz.Width - 8, y + 8, Theme.QGreen);
            }
            y += 24;
            if (list.Count == 0)
            {
                var r = new RectangleF(24, y, W - 48, 58);
                Theme.Panel(g, r, 10, false);
                string t = _s.Wow == null ? "WoW Forever was not found. Pick its folder below."
                    : !there ? "The WoW folder is not there right now. Is its drive connected? If you moved the game, pick the folder again below."
                    : "No Mastercraft.lua yet. Is the Mastercraft addon on? Log in to a character once with it, then log out.";
                Para(g, t, Theme.Text(13.5f), _s.Wow == null || !there ? Theme.QOrange : Theme.InkSoft, 40, y + 11, W - 80);
                y += 70;
            }
            // as many as fit on this screen, 6 at most
            int shown = 0, most = Math.Max(2, Math.Min(6, (int)((Free.Height / _dpi - 500) / 60)));
            if (list.Count > most) // one that has a problem is never among those that are not shown
            {
                var first = list.FindAll(delegate (string a) { return _engine.State(a).Msg != null; });
                first.AddRange(list.FindAll(delegate (string a) { return !first.Contains(a); }));
                list = first;
            }
            foreach (string a in list)
            {
                if (++shown > most) break;
                AccountState st = _engine.State(a);
                string label = string.IsNullOrEmpty(st.Label) ? a : st.Label;
                string sub = (label == a ? "WTF\\Account\\" + a : a) + (st.Chars > 0 ? "  ·  " + st.Chars + (st.Chars == 1 ? " character" : " characters") : "");
                string right, why = null; Color rc;
                if (!status) { right = "Ready"; rc = Theme.InkDim; }
                else if (_engine.Busy != null && string.Equals(_engine.Busy, a, StringComparison.OrdinalIgnoreCase)) { right = "Sending" + new string('.', 1 + _anim % 3); rc = Theme.Rune; }
                else if (_engine.Pending(a)) { right = _engine.Writing(a) ? "Sending soon" : "Up next"; rc = Theme.QYellow; }
                else if (st.Msg != null) { right = "Not sent yet"; rc = Theme.QOrange; int m = _engine.RetryIn(a); why = st.Msg + (m > 0 ? " Next try in " + m + " min." : " Next try after your next log out."); }
                else if (st.At > 0) { right = "Sent " + Ago(st.At); rc = Theme.QGreen; }
                else { right = "Not sent yet"; rc = Theme.InkDim; }
                float more = why == null ? 0 : g.MeasureString(why, Theme.Text(12.5f), (int)(W - 76)).Height + 3; // the reason, in full
                var r = new RectangleF(24, y, W - 48, 54 + more);
                Theme.Panel(g, r, 10, false);
                Say(r, label + ": " + right + ". " + sub);
                var rf = Theme.TextBold(13.5f);
                float rw = g.MeasureString(right, rf).Width;
                var nf = new StringFormat { Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap };
                using (var b = new SolidBrush(Theme.GoldHi)) g.DrawString(label, Theme.TextBold(15.5f), b, new RectangleF(38, y + 8, W - 100 - rw, 22), nf);
                using (var b = new SolidBrush(Theme.InkDim)) g.DrawString(sub, Theme.Text(12.5f), b, new RectangleF(38, y + 29, W - 90, 18), nf);
                if (why != null) Para(g, why, Theme.Text(12.5f), Theme.QOrange, 38, y + 47, W - 76);
                Theme.Dot(g, W - 38 - rw - 4, y + 18, rc);
                using (var b = new SolidBrush(rc)) g.DrawString(right, rf, b, W - 36 - rw, y + 9);
                y += 60 + more;
            }
            if (list.Count > most) y = Para(g, "+ " + (list.Count - most) + " more", Theme.Text(13), Theme.InkDim, 26, y, W - 52) + 4;
            return y + 6;
        }

        float Footer(Graphics g, float y, bool linked)
        {
            bool on = Autostart.On;
            y = ToggleRow(g, y, "Start with Windows", on, delegate { SetStartup(!Autostart.On); }, "startup");
            if (linked && !on) y = Para(g, "Off: your data is sent only while Mastercraft Sync is running.", Theme.Text(12.5f), Theme.InkDim, 26, y - 10, W - 52) + 6;
            Rule(g, y + 2);
            y = FolderRow(g, y + 12);
            Rule(g, y + 2);
            y += 12;
            if (linked) LinkText(g, "Unlink this PC", 22, y, "unlink", Unlink, Theme.InkSoft);
            else LinkText(g, "Open the site", 22, y, "site", delegate { OpenUrl(Api.Site + "/"); }, Theme.InkSoft);
            LinkText(g, "What is sent?", W / 2 - 40, y, "what", WhatIsSent, Theme.InkSoft);
            string v = "v" + Api.Version;
            var sz = g.MeasureString(v, Theme.Text(12.5f));
            using (var b = new SolidBrush(Theme.InkDim)) g.DrawString(v, Theme.Text(12.5f), b, W - 26 - sz.Width, y + 2);
            y += 24;
            Para(g, "Closing this window keeps Mastercraft Sync running.", Theme.Text(12.5f), Theme.InkDim, 23, y + 1, W - 100);
            LinkText(g, "Quit", W - 24, y, "quit", Quit, Theme.InkSoft, true);
            return y + 28;
        }

        static string Ago(long unix)
        {
            long s = SyncEngine.DateTimeOffsetNow() - unix;
            if (s < 60) return "just now";
            if (s < 3600) return (s / 60) + " min ago";
            if (s < 86400) return (s / 3600) + " h ago";
            if (s < 172800) return "yesterday";
            return new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddSeconds(unix).ToLocalTime().ToString("d MMM", System.Globalization.CultureInfo.InvariantCulture);
        }

        /* ---------------- mouse ---------------- */
        Hit At(Point p)
        {
            var q = new PointF(p.X / _scale, p.Y / _scale);
            for (int i = _hits.Count - 1; i >= 0; i--) if (_hits[i].R.Contains(q)) return _hits[i];
            return null;
        }
        protected override void OnMouseMove(MouseEventArgs e)
        {
            var h = At(e.Location);
            string id = h != null && h.On ? h.Id : null;
            Cursor = id != null ? Cursors.Hand : Cursors.Default;
            if (id != _hover) { _hover = id; Invalidate(); }
            base.OnMouseMove(e);
        }
        protected override void OnMouseLeave(EventArgs e) { _hover = null; _down = null; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Left) return;
            var h = At(e.Location);
            _focus = null;
            if (h == null) return;
            _down = h.Id; Invalidate();
        }
        protected override void OnMouseUp(MouseEventArgs e)
        {
            var h = At(e.Location);
            string was = _down; _down = null;
            if (h != null && h.On && h.Id == was && h.Do != null) h.Do();
            Invalidate();
        }

        /* ---------------- keyboard and screen readers ---------------- */
        // Tab / arrows go through the buttons, Enter or Space presses one, Esc closes the window.
        protected override bool ProcessDialogKey(Keys k)
        {
            Keys code = k & Keys.KeyCode;
            if (code == Keys.Tab || code == Keys.Down || code == Keys.Up)
            {
                var ids = new List<string>();
                foreach (var h in _hits) if (h.On && h.Name != null && h.Id != "close") ids.Add(h.Id);
                ids.Add("close");
                bool back = code == Keys.Up || (k & Keys.Shift) != 0;
                int i = ids.IndexOf(_focus);
                _focus = ids[i < 0 ? (back ? ids.Count - 1 : 0) : (i + (back ? ids.Count - 1 : 1)) % ids.Count];
                Invalidate();
                AccessibilityNotifyClients(AccessibleEvents.Focus, Named().FindIndex(delegate (Hit h) { return h.Id == _focus; }));
                return true;
            }
            if (code == Keys.Enter || code == Keys.Space)
            {
                var h = Find(_focus);
                if (h != null) { h.Do(); Invalidate(); }
                return true;
            }
            return base.ProcessDialogKey(k);
        }
        List<Hit> Named() { return _hits.FindAll(delegate (Hit h) { return h.Name != null; }); }

        protected override AccessibleObject CreateAccessibilityInstance() { return new Acc(this); }
        // The window for a screen reader: its children are the drawn buttons and switches, then the drawn texts.
        class Acc : ControlAccessibleObject
        {
            readonly MainForm _f;
            public Acc(MainForm f) : base(f) { _f = f; }
            public override AccessibleRole Role { get { return AccessibleRole.Dialog; } }
            public override int GetChildCount() { return _f.Named().Count + _f._says.Count; }
            public override AccessibleObject GetChild(int i)
            {
                var n = _f.Named();
                if (i >= 0 && i < n.Count) return new AccItem(_f, n[i].Id, 0);
                return i >= 0 && i - n.Count < _f._says.Count ? new AccItem(_f, null, i - n.Count) : null;
            }
            public override AccessibleObject GetFocused() { return _f.Find(_f._focus) != null ? (AccessibleObject)new AccItem(_f, _f._focus, 0) : this; }
            public override AccessibleObject HitTest(int x, int y)
            {
                var h = _f.At(_f.PointToClient(new Point(x, y)));
                return h != null && h.Name != null ? (AccessibleObject)new AccItem(_f, h.Id, 0) : Bounds.Contains(x, y) ? this : null;
            }
        }
        class AccItem : AccessibleObject
        {
            readonly MainForm _f; readonly string _id; readonly int _text; // a button by its id, or a text by its number
            public AccItem(MainForm f, string id, int text) { _f = f; _id = id; _text = text; }
            Hit H { get { return _id == null ? null : _f._hits.Find(delegate (Hit h) { return h.Id == _id; }); } }
            bool Text { get { return _id == null && _text < _f._says.Count; } }
            public override string Name { get { var h = H; return h != null ? h.Name : Text ? _f._says[_text].Value : ""; } set { } }
            public override AccessibleObject Parent { get { return _f.AccessibilityObject; } }
            public override AccessibleRole Role { get { var h = H; return h == null ? AccessibleRole.StaticText : h.Tick != null ? AccessibleRole.CheckButton : AccessibleRole.PushButton; } }
            public override AccessibleStates State
            {
                get
                {
                    var h = H;
                    if (h == null) return Text ? AccessibleStates.ReadOnly : AccessibleStates.Invisible;
                    if (!h.On) return AccessibleStates.Unavailable;
                    return AccessibleStates.Focusable | (h.Tick == true ? AccessibleStates.Checked : 0) | (_f._focus == h.Id ? AccessibleStates.Focused : 0);
                }
            }
            public override Rectangle Bounds
            {
                get
                {
                    var h = H; if (h == null && !Text) return Rectangle.Empty;
                    var r = h != null ? h.R : _f._says[_text].Key;
                    return _f.RectangleToScreen(new Rectangle(_f.S(r.X), _f.S(r.Y), _f.S(r.Width), _f.S(r.Height)));
                }
            }
            public override string DefaultAction { get { var h = H; return h == null ? null : h.Tick != null ? "Switch" : "Press"; } }
            public override void DoDefaultAction() { var h = H; if (h != null && h.On) _f.BeginInvokeSafe(delegate { h.Do(); _f.Invalidate(); }); }
        }

        // The top of the window works like a title bar: it can be dragged. (WM_NCHITTEST: HTCLIENT becomes HTCAPTION.)
        protected override void WndProc(ref Message m)
        {
            base.WndProc(ref m);
            if (m.Msg != 0x84 || (int)m.Result != 1) return;
            long at = m.LParam.ToInt64();
            Point p = PointToClient(new Point((short)(at & 0xFFFF), (short)((at >> 16) & 0xFFFF)));
            if (p.Y / _scale < 64 && At(p) == null) m.Result = (IntPtr)2;
        }

        [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr h, int attr, ref int val, int size);
    }

    // Tray menu in tavern colours.
    class TavernMenu : ToolStripProfessionalRenderer
    {
        public TavernMenu() : base(new Colors()) { RoundedEdges = false; }
        protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
        {
            e.TextColor = e.Item.Selected ? Theme.GoldHi : Theme.Ink;
            base.OnRenderItemText(e);
        }
        protected override void OnRenderItemCheck(ToolStripItemImageRenderEventArgs e)
        {
            var r = e.ImageRectangle;
            using (var pen = new Pen(Theme.QGreen, 2)) e.Graphics.DrawLines(pen, new[] { new Point(r.Left + 3, r.Top + r.Height / 2), new Point(r.Left + r.Width / 2 - 1, r.Bottom - 4), new Point(r.Right - 3, r.Top + 3) });
        }
        class Colors : ProfessionalColorTable
        {
            public override Color ToolStripDropDownBackground { get { return Theme.Surface; } }
            public override Color MenuBorder { get { return Theme.Rim; } }
            public override Color MenuItemBorder { get { return Theme.A(Theme.Gold, .5); } }
            public override Color MenuItemSelected { get { return Theme.Surface2; } }
            public override Color MenuItemSelectedGradientBegin { get { return Theme.Surface2; } }
            public override Color MenuItemSelectedGradientEnd { get { return Theme.Surface2; } }
            public override Color SeparatorDark { get { return Theme.Edge; } }
            public override Color SeparatorLight { get { return Theme.Surface; } }
            public override Color ImageMarginGradientBegin { get { return Theme.Surface; } }
            public override Color ImageMarginGradientMiddle { get { return Theme.Surface; } }
            public override Color ImageMarginGradientEnd { get { return Theme.Surface; } }
            public override Color CheckBackground { get { return Theme.Surface2; } }
            public override Color CheckSelectedBackground { get { return Theme.Surface2; } }
        }
    }
}
