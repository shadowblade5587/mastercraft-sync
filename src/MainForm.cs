// Mastercraft Sync - the small window and the tray icon.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

namespace MastercraftSync
{
    public class MainForm : Form
    {
        const float W = 440;
        enum View { Setup, Unlinked, Linking, Linked }

        class Hit { public RectangleF R; public string Id; public Action Do; public bool On = true; public bool Hand = true; }

        readonly Settings _s;
        readonly bool _setup;
        bool _allowShow;
        SyncEngine _engine;
        InboxSync _inbox;
        string _update;                        // a newer version on the site (stays until it is installed)
        string _balloonUrl;                    // what a click on the last tray note opens
        NotifyIcon _tray;
        ToolStripMenuItem _miStartup;
        readonly List<Hit> _hits = new List<Hit>();
        string _hover, _down;
        float _scale = 1f;
        TextureBrush _grain;
        System.Windows.Forms.Timer _ui;
        string _msg; Color _msgColor;          // one line under the header (errors, notes)
        bool _setupStartup = Installer.Startup; // 1.3.2: opt-in (off for a new install, kept on an update)
        // linking
        string _req, _secret, _code, _linkUrl; DateTime _linkUntil; Thread _poller; volatile bool _linkStop;
        int _anim;
        public string AutoAction;

        public MainForm(bool setup, bool startHidden)
        {
            _setup = setup;
            _allowShow = !startHidden;
            _s = Settings.Load();
            Text = "Mastercraft Sync";
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            BackColor = Theme.Canvas;
            DoubleBuffered = true;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            KeyPreview = true;
            using (var g = CreateGraphics()) _scale = g.DpiX / 96f;
            ClientSize = new Size(S(W), S(560));
            _grain = Theme.Grain();
            Icon = AppIcon(32);
            ShowInTaskbar = true;

            if (!_setup)
            {
                if (_s.Wow == null || WowFinder.Normalize(_s.Wow) == null) { _s.Wow = WowFinder.Find(); _s.Save(); }
                _engine = new SyncEngine(_s);
                _engine.Changed += delegate { Redraw(); };
                _engine.Failed += delegate (string code, ApiResult r) { BeginInvokeSafe(delegate { OnStop(code, r); }); };
                _engine.Watch();
                _inbox = new InboxSync(_s, _engine);
                _inbox.Changed += delegate { Redraw(); };
                _inbox.Failed += delegate (string code, ApiResult r) { BeginInvokeSafe(delegate { OnStop(code, r); }); };
                MakeTray();
                if (_s.Linked) ThreadPool.QueueUserWorkItem(delegate { RefreshMe(); _engine.CheckAll(false); });
            }
            _ui = new System.Windows.Forms.Timer { Interval = 1000 };
            _ui.Tick += delegate { _anim++; if (Visible) Invalidate(); };
            _ui.Start();
            // 1.3.0: a "plan ended" flag saved by an older version is cleared - the app is free now
            if (_s.PlanEnded) { _s.PlanEnded = false; _s.Save(); }
            // ask the site now and then (every 6 h): name, accounts, newest version
            var meTimer = new System.Windows.Forms.Timer { Interval = 6 * 3600 * 1000 };
            meTimer.Tick += delegate { if (_s.Linked) ThreadPool.QueueUserWorkItem(delegate { RefreshMe(); }); };
            meTimer.Start();
            var auto = new System.Windows.Forms.Timer { Interval = 1500 };
            auto.Tick += delegate
            {
                auto.Stop();
                if (AutoAction == "link" && !_s.Linked) StartLink();
                else if (AutoAction == "sync") SyncNow();
            };
            auto.Start();
            Place();
        }

        int S(float v) { return (int)Math.Round(v * _scale); }

        static Icon AppIcon(int size)
        {
            try
            {
                using (Stream s = Assembly.GetExecutingAssembly().GetManifestResourceStream("app.ico"))
                    if (s != null) return new Icon(s, size, size);
            }
            catch { }
            using (var b = Theme.ShieldBitmap(size)) return Icon.FromHandle(b.GetHicon());
        }

        void Place()
        {
            var wa = Screen.PrimaryScreen.WorkingArea;
            if (_setup) Location = new Point(wa.Left + (wa.Width - Width) / 2, wa.Top + (wa.Height - Height) / 2);
            else Location = new Point(wa.Right - Width - S(16), wa.Bottom - Height - S(16));
        }

        protected override CreateParams CreateParams
        {
            get { var cp = base.CreateParams; cp.ClassStyle |= 0x20000; /* drop shadow */ return cp; }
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
        public void ShowMe()
        {
            _allowShow = true;
            if (!Visible) { Place(); Show(); }
            if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
            Activate(); BringToFront();
        }
        void HideMe()
        {
            Hide();
            if (!_s.ToldTray && _tray != null)
            {
                _s.ToldTray = true; _s.Save();
                _tray.ShowBalloonTip(5000, "Mastercraft Sync", "Still here, by the clock. Your Mastercraft data keeps going to the site after every log out.", ToolTipIcon.Info);
            }
        }
        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (!_setup && e.CloseReason == CloseReason.UserClosing && !_quitting) { e.Cancel = true; HideMe(); return; }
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
            if (e.KeyCode == Keys.Escape) { if (_setup) Close(); else HideMe(); }
            base.OnKeyDown(e);
        }

        void Redraw() { BeginInvokeSafe(delegate { Invalidate(); }); }
        void BeginInvokeSafe(MethodInvoker m) { try { if (IsHandleCreated && !IsDisposed) BeginInvoke(m); } catch { } }

        /* ---------------- tray ---------------- */
        void MakeTray()
        {
            _tray = new NotifyIcon { Icon = AppIcon(SystemInformation.SmallIconSize.Width), Text = "Mastercraft Sync", Visible = true };
            var m = new ContextMenuStrip { Renderer = new TavernMenu(), ShowImageMargin = false, Font = Theme.Text(14) };
            var open = new ToolStripMenuItem("Open Mastercraft Sync", null, delegate { ShowMe(); }) { Font = Theme.TextBold(14) };
            m.Items.Add(open);
            m.Items.Add(new ToolStripMenuItem("Sync now", null, delegate { SyncNow(); }));
            m.Items.Add(new ToolStripSeparator());
            _miStartup = new ToolStripMenuItem("Start with Windows", null, delegate { Installer.SetStartup(!Installer.Startup); Invalidate(); });
            m.Items.Add(_miStartup);
            m.Items.Add(new ToolStripMenuItem("Terms of use", null, delegate { OpenUrl(Api.Site + "/terms/#sync"); }));
            m.Items.Add(new ToolStripSeparator());
            m.Items.Add(new ToolStripMenuItem("Quit", null, delegate { Quit(); }));
            m.Opening += delegate { _miStartup.Checked = Installer.Startup; };
            _tray.ContextMenuStrip = m;
            _tray.MouseClick += delegate (object o, MouseEventArgs e) { if (e.Button == MouseButtons.Left) { if (Visible) HideMe(); else ShowMe(); } };
            _tray.BalloonTipClicked += delegate { if (_balloonUrl != null) OpenUrl(_balloonUrl); else ShowMe(); };
            _tray.BalloonTipClosed += delegate { _balloonUrl = null; };
        }

        /* ---------------- actions ---------------- */
        void SyncNow()
        {
            if (!_s.Linked) { ShowMe(); return; }
            _msg = null;
            if (_s.Wow == null) { Note("Pick your WoW Forever folder first.", Theme.QYellow); ShowMe(); return; }
            if (_engine.List().Count == 0) { Note("No Mastercraft.lua yet. Log in to a character once, then log out.", Theme.QYellow); }
            ThreadPool.QueueUserWorkItem(delegate { RefreshMe(); _engine.CheckAll(true); _inbox.AfterUploads(); });
            Invalidate();
        }

        void Note(string m, Color c) { _msg = m; _msgColor = c; Redraw(); }

        static void OpenUrl(string u) { try { Process.Start(new ProcessStartInfo(u) { UseShellExecute = true }); } catch { } }

        void PickFolder()
        {
            using (var d = new FolderBrowserDialog())
            {
                d.Description = "Pick your World of Warcraft folder (or the _forever_ folder inside it).";
                d.ShowNewFolderButton = false;
                if (_s.Wow != null) d.SelectedPath = _s.Wow;
                else if (Directory.Exists(@"D:\World of Warcraft")) d.SelectedPath = @"D:\World of Warcraft";
                if (d.ShowDialog(this) != DialogResult.OK) return;
                string n = WowFinder.Normalize(d.SelectedPath);
                if (n == null) { Note("That folder has no WTF\\Account inside. Pick World of Warcraft\\_forever_.", Theme.QOrange); return; }
                _s.Wow = n; _s.Save();
                _engine.Watch();
                Note("Watching " + n, Theme.QGreen);
                if (_s.Linked) _engine.CheckAll(false);
            }
        }

        void RefreshMe()
        {
            ApiResult r = Api.Me(_s);
            if (r.Ok)
            {
                _s.Name = r.Get("name"); _s.Plan = r.Get("plan"); _s.PlanEnded = false;
                object o;
                if (r.Json.TryGetValue("accounts", out o) && o is Dictionary<string, object>)
                    foreach (var kv in (Dictionary<string, object>)o)
                    {
                        var d = kv.Value as Dictionary<string, object>;
                        if (d == null) continue;
                        var st = _engine.State(kv.Key);
                        object lab, n;
                        if (d.TryGetValue("label", out lab) && lab != null) st.Label = lab.ToString();
                        if (d.TryGetValue("n", out n) && n != null) st.Chars = Convert.ToInt32(n);
                    }
                _s.Save();
                string latest = r.Get("latest");
                if (!string.IsNullOrEmpty(latest) && Newer(latest, Api.Version))
                {
                    _update = latest;
                    if (_s.ToldVersion != latest)
                    {
                        _s.ToldVersion = latest; _s.Save();
                        BeginInvokeSafe(delegate
                        {
                            if (_tray == null) return;
                            _balloonUrl = Api.UpdatePage;
                            _tray.ShowBalloonTip(8000, "Mastercraft Sync " + latest + " is out", "Click here to get it from getmastercraft.com.", ToolTipIcon.Info);
                        });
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
            Settings.Log("Stopped by the site: " + code);
            if (code == "revoked")
            {
                _s.SetToken(null); _s.Save();
                Note("This PC was unlinked from your account. Link it again to keep syncing.", Theme.QOrange);
                if (_tray != null) _tray.ShowBalloonTip(6000, "Mastercraft Sync", "This PC was unlinked from your account.", ToolTipIcon.Warning);
            }
            // 1.3.0: free for all. An older site that still answers plan_ended / not_open gets a plain note, no plan or
            // payment words, and nothing is marked ended (the next upload simply tries again).
            else Note("The site does not take uploads from this account right now. Your files stay safe on this PC.", Theme.QYellow);
            Invalidate();
        }

        void StartLink()
        {
            _msg = null;
            ThreadPool.QueueUserWorkItem(delegate
            {
                ApiResult r = Api.Start(_s);
                BeginInvokeSafe(delegate
                {
                    if (!r.Ok) { Note(r.Get("msg") ?? r.Error ?? "The site did not answer. Try again.", Theme.QOrange); return; }
                    _req = r.Get("req"); _secret = r.Get("secret"); _code = r.Get("code"); _linkUrl = r.Get("url");
                    _linkUntil = DateTime.UtcNow.AddSeconds(590);
                    Settings.Log("Link page: " + _linkUrl + "  seal " + _code);
                    OpenUrl(_linkUrl);
                    _linkStop = false;
                    _poller = new Thread(PollLoop) { IsBackground = true };
                    _poller.Start();
                    Invalidate();
                });
            });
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
                if (r.Error != null) continue;
                string st = r.Get("st");
                if (st == "pending") continue;
                BeginInvokeSafe(delegate
                {
                    if (req != _req) return;
                    Settings.Log("Link answer: " + st + " " + r.Code);
                    _req = null; _code = null;
                    if (st == "approved" && !string.IsNullOrEmpty(r.Get("token")))
                    {
                        _s.SetToken(r.Get("token")); _s.Name = r.Get("name"); _s.PlanEnded = false; _s.Save();
                        Note("Linked. Your data is on its way.", Theme.QGreen);
                        ThreadPool.QueueUserWorkItem(delegate { RefreshMe(); _engine.CheckAll(true); _inbox.AfterUploads(); });
                    }
                    else if (st == "full") Note(r.Get("msg") ?? "Two PCs are already linked to this account. Unlink one of them first.", Theme.QOrange);
                    else if (r.Code == "plan_ended" || r.Code == "not_open") Note("The site cannot link this account right now. Try again later.", Theme.QYellow);
                    else if (st == "denied") Note("Not linked: it was turned down on the site.", Theme.QYellow);
                    else Note("The link ran out of time. Press Link this PC again.", Theme.QYellow);
                    Invalidate();
                });
                return;
            }
            BeginInvokeSafe(delegate { if (req == _req) { _req = null; _code = null; if (!_linkStop) Note("The link ran out of time. Press Link this PC again.", Theme.QYellow); Invalidate(); } });
        }

        void Unlink()
        {
            if (MessageBox.Show(this, "Unlink this PC from your account? Mastercraft Sync stops sending it until you link again.", "Mastercraft Sync", MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK) return;
            var copy = _s;
            ThreadPool.QueueUserWorkItem(delegate { Api.Unlink(copy); BeginInvokeSafe(delegate { _s.SetToken(null); _s.Save(); Note("This PC is unlinked.", Theme.InkSoft); }); });
        }

        View Current
        {
            get
            {
                if (_setup) return View.Setup;
                if (_code != null) return View.Linking;
                return _s.Linked ? View.Linked : View.Unlinked;
            }
        }

        /* ---------------- painting ---------------- */
        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.ScaleTransform(_scale, _scale);
            _hits.Clear();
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
                case View.Setup: y = PaintSetup(g, y); break;
                case View.Unlinked: y = PaintUnlinked(g, y); break;
                case View.Linking: y = PaintLinking(g, y); break;
                default: y = PaintLinked(g, y); break;
            }
            Theme.Frame(g, new RectangleF(0, 0, W, H));

            int want = S(y + 26);
            if (Math.Abs(want - ClientSize.Height) > 1)
                BeginInvokeSafe(delegate
                {
                    var wa = Screen.FromControl(this).WorkingArea;
                    int bottom = Bottom;
                    ClientSize = new Size(S(W), want);
                    if (!_setup && Top + Height > wa.Bottom - S(8)) Top = Math.Max(wa.Top, wa.Bottom - Height - S(16));
                    else if (!_setup && bottom > 0 && Visible) Top = Math.Max(wa.Top, bottom - Height);
                    Invalidate();
                });
        }

        float TitleBar(Graphics g)
        {
            Theme.Shield(g, new RectangleF(22, 16, 34, 34));
            using (var b = Theme.GoldBrush(new RectangleF(66, 18, 260, 24), 90f)) g.DrawString("MASTERCRAFT", Theme.Display(19), b, 64, 15);
            using (var b = new SolidBrush(Theme.InkDim)) g.DrawString("SYNC  ·  FREE TO USE", Theme.Display(10.5f), b, 66, 38);
            var xr = new RectangleF(W - 52, 14, 34, 34);
            Add(xr, "close", delegate { if (_setup) Close(); else HideMe(); });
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
            return y + sz.Height;
        }
        float Message(Graphics g, float y)
        {
            if (string.IsNullOrEmpty(_msg)) return y;
            float h = g.MeasureString(_msg, Theme.Text(13.5f), (int)(W - 80)).Height + 14;
            var r = new RectangleF(24, y, W - 48, h);
            using (var p = Theme.Round(r, 8))
            {
                using (var b = new SolidBrush(Theme.A(_msgColor, .08))) g.FillPath(b, p);
                using (var pen = new Pen(Theme.A(_msgColor, .45), 1)) g.DrawPath(pen, p);
            }
            Theme.Dot(g, 38, y + 15, _msgColor);
            Para(g, _msg, Theme.Text(13.5f), Theme.Ink, 50, y + 6, W - 82);
            return y + h + 12;
        }
        void Add(RectangleF r, string id, Action a) { _hits.Add(new Hit { R = r, Id = id, Do = a }); }
        void Btn(Graphics g, RectangleF r, string id, string text, bool gold, Action a, bool on = true)
        {
            _hits.Add(new Hit { R = r, Id = id, Do = a, On = on });
            Theme.Button(g, r, text, gold, _hover == id, on, _down == id);
        }
        void LinkText(Graphics g, string t, float x, float y, string id, Action a, Color c, bool right = false)
        {
            var f = Theme.TextBold(13.5f);
            var sz = g.MeasureString(t, f);
            if (right) x -= sz.Width;
            var r = new RectangleF(x, y, sz.Width, sz.Height);
            Add(r, id, a);
            using (var b = new SolidBrush(_hover == id ? Theme.GoldHi : c)) g.DrawString(t, f, b, x, y);
            if (_hover == id) using (var pen = new Pen(Theme.GoldHi, 1)) g.DrawLine(pen, x + 3, r.Bottom - 3, r.Right - 3, r.Bottom - 3);
        }
        float Section(Graphics g, string t, float y)
        {
            using (var b = new SolidBrush(Theme.InkDim)) g.DrawString(t.ToUpperInvariant(), Theme.Display(11), b, 26, y);
            return y + 24;
        }

        float ToggleRow(Graphics g, float y, string label, bool on, Action a, string id)
        {
            var r = new RectangleF(24, y, W - 48, 42);
            Add(r, id, a);
            using (var b = new SolidBrush(Theme.Ink)) g.DrawString(label, Theme.TextBold(15), b, 26, y + 10);
            Theme.Toggle(g, new RectangleF(W - 24 - 46, y + 10, 46, 24), on, _hover == id);
            return y + 46;
        }
        float FolderRow(Graphics g, float y)
        {
            using (var b = new SolidBrush(Theme.InkDim)) g.DrawString("WOW FOREVER FOLDER", Theme.Display(10.5f), b, 26, y);
            string p = _s.Wow ?? "Not found yet";
            var f = Theme.Text(13.5f);
            var fmt = new StringFormat { Trimming = StringTrimming.EllipsisPath, FormatFlags = StringFormatFlags.NoWrap };
            using (var b = new SolidBrush(_s.Wow == null ? Theme.QOrange : Theme.Rune)) g.DrawString(p, f, b, new RectangleF(26, y + 17, W - 130, 22), fmt);
            LinkText(g, _s.Wow == null ? "Choose" : "Change", W - 26, y + 15, "folder", PickFolder, Theme.Gold, true);
            return y + 46;
        }
        void Rule(Graphics g, float y) { using (var pen = new Pen(Theme.A(Theme.Edge, .9f), 1)) g.DrawLine(pen, 24, y, W - 24, y); }

        float PaintSetup(Graphics g, float y)
        {
            y += 6;
            using (var b = new SolidBrush(Theme.GoldHi)) g.DrawString("Install Mastercraft Sync", Theme.Display(21), b, 24, y);
            y += 38;
            y = Para(g, "The small app that sends your Mastercraft data to getmastercraft.com every time you log out of WoW Forever. Free for every player.", Theme.Text(15), Theme.InkSoft, 24, y, W - 48) + 14;
            var r = new RectangleF(24, y, W - 48, 104);
            Theme.Panel(g, r, 12, true);
            float ly = y + 14;
            foreach (string t in new[] { "For you only: no admin rights, nothing else changes.", "Waits by the clock and wakes when the game saves.", "Remove it any time in Settings > Apps." })
            {
                Theme.Dot(g, 42, ly + 10, Theme.Gold);
                using (var b = new SolidBrush(Theme.Ink)) g.DrawString(t, Theme.Text(14), b, 56, ly);
                ly += 26;
            }
            y += 118;
            y = ToggleRow(g, y, "Start with Windows", _setupStartup, delegate { _setupStartup = !_setupStartup; Invalidate(); }, "sst");
            y = Para(g, "Free and open source (GPL-3.0). We are not responsible for lost data or damage from files changed outside Mastercraft and this app. By installing you accept the terms:", Theme.Text(12.5f), Theme.InkDim, 26, y + 2, W - 52);
            LinkText(g, "getmastercraft.com/terms", 26, y, "terms", delegate { OpenUrl(Api.Site + "/terms/#sync"); }, Theme.Gold, false);
            y += 24;
            y = Message(g, y + 4);
            Btn(g, new RectangleF(24, y + 6, W - 48 - 130, 46), "install", "Install", true, DoInstall);
            Btn(g, new RectangleF(W - 24 - 120, y + 6, 120, 46), "cancel", "Cancel", false, delegate { Close(); });
            return y + 56;
        }
        void DoInstall()
        {
            string err = Installer.Install(_setupStartup);
            if (err != null) { Note(err, Theme.QOrange); return; }
            Application.Exit();
        }

        float PaintUnlinked(Graphics g, float y)
        {
            y += 4;
            var r = new RectangleF(24, y, W - 48, 10);
            float inner = y + 18;
            float h = g.MeasureString("x", Theme.Text(14.5f)).Height;
            // measure first, then draw the panel behind
            string t = "Link this PC to your getmastercraft.com account. Your browser opens getmastercraft.com: sign in, check the seal, press Link this PC.";
            float th = g.MeasureString(t, Theme.Text(14.5f), (int)(W - 88)).Height;
            r.Height = 18 + 30 + th + 14 + 46 + 20;
            Theme.Panel(g, r, 12, true);
            using (var b = new SolidBrush(Theme.GoldHi)) g.DrawString("Link this PC", Theme.Display(20), b, 44, inner);
            inner += 34;
            inner = Para(g, t, Theme.Text(14.5f), Theme.InkSoft, 44, inner, W - 88) + 14;
            Btn(g, new RectangleF(44, inner, W - 88, 46), "link", "Link this PC", true, StartLink);
            y = r.Bottom + 14;
            y = Message(g, y);
            y = AccountsList(g, y, false);
            y = Footer(g, y, false);
            return y;
        }

        float PaintLinking(Graphics g, float y)
        {
            y += 4;
            string intro = "Your browser opened getmastercraft.com. Not signed in there? Copy the link below into the browser you use for the site. Check the seal, then press Link this PC.";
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
            Add(lr, "linkbox", CopyLink);
            using (var p = Theme.Round(lr, 8))
            {
                using (var b = new SolidBrush(Theme.A(Color.Black, .4))) g.FillPath(b, p);
                using (var pen = new Pen(_hover == "linkbox" ? Theme.Gold : Theme.Edge, 1)) g.DrawPath(pen, p);
            }
            using (var b = new SolidBrush(Theme.Rune))
                g.DrawString(_linkUrl ?? "", Theme.Text(12f), b, new RectangleF(lr.X + 10, lr.Y + 4, lr.Width - 16, lr.Height - 6), new StringFormat { Trimming = StringTrimming.EllipsisCharacter, LineAlignment = StringAlignment.Center });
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
        public void DemoLink() { _code = "XNR-KE3"; _linkUrl = Api.Site + "/?mc_link=4ad6926e4e1cee623bed3feba50b3b7d"; _linkUntil = DateTime.UtcNow.AddMinutes(9); }
        public void DemoUpdate() { if (Settings.DirOverride == null) return; _s.SetToken("shot"); _update = "1.3.4"; } // screenshots only, on the temp copy
        public void DemoLinked() { if (Settings.DirOverride == null) return; _s.SetToken("shot"); _s.Name = "Adventurer"; _update = null; } // screenshots only
        DateTime _copiedUntil;
        void CopyLink()
        {
            if (string.IsNullOrEmpty(_linkUrl)) return;
            try { Clipboard.SetText(_linkUrl); _copiedUntil = DateTime.UtcNow.AddSeconds(2); Settings.Log("Link copied"); } catch { }
            Invalidate();
        }
        static string Spaced(string s) { return string.Join(" ", s.ToCharArray()).Replace("-", "·").Replace(" · ", "  ·  "); }

        float PaintLinked(Graphics g, float y)
        {
            y += 4;
            var r = new RectangleF(24, y, W - 48, 66);
            Theme.Panel(g, r, 12, true);
            // 1.3.0: free for every player - no plan line, no "plan ended / Renew" card
            Theme.Dot(g, 44, y + 22, Theme.QGreen);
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
            using (var b = new SolidBrush(Theme.Ink)) g.DrawString("Version " + _update + " is out", Theme.TextBold(14.5f), b, 52, y + 7);
            using (var b = new SolidBrush(Theme.InkSoft)) g.DrawString("You have " + Api.Version + ". Get it from getmastercraft.com.", Theme.Text(12.5f), b, 52, y + 27);
            Btn(g, new RectangleF(W - 24 - 10 - 104, y + 9, 104, 34), "update", "Download", true, delegate { OpenUrl(Api.UpdatePage); });
            return r.Bottom + 12;
        }

        // Craft requests from the site: how many went into the game, or why they wait.
        float RequestsRow(Graphics g, float y)
        {
            // 1.3.0: shown only while there are open requests (the crafter pages are off; no empty "None open" row)
            if (_inbox == null || _s.InboxCount <= 0) return y;
            using (var b = new SolidBrush(Theme.InkDim)) g.DrawString("CRAFT REQUESTS", Theme.Display(11), b, 26, y);
            string t; Color c;
            if (_inbox.WowRunning) { t = "WoW is open: they come in after you close it"; c = Theme.QYellow; }
            else if (_s.InboxAt > 0) { t = (_s.InboxCount == 0 ? "None open" : _s.InboxCount + " open") + "  ·  in the game " + Ago(_s.InboxAt); c = _s.InboxCount > 0 ? Theme.QGreen : Theme.InkSoft; }
            else { t = "Not fetched yet"; c = Theme.InkDim; }
            var f = Theme.Text(12.5f);
            var sz = g.MeasureString(t, f);
            using (var b = new SolidBrush(c)) g.DrawString(t, f, b, W - 26 - sz.Width, y - 1);
            Theme.Dot(g, W - 26 - sz.Width - 8, y + 8, c);
            return y + 30;
        }

        float AccountsList(Graphics g, float y, bool status)
        {
            var list = _engine.List();
            using (var b = new SolidBrush(Theme.InkDim)) g.DrawString("WOW ACCOUNTS", Theme.Display(11), b, 26, y);
            if (_s.Wow != null)
            {
                string w = status ? "Watching" : "Found " + list.Count;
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
                string t = _s.Wow == null ? "WoW Forever was not found. Pick its folder below." : "No Mastercraft.lua yet. Log in to a character once, then log out.";
                Para(g, t, Theme.Text(13.5f), _s.Wow == null ? Theme.QOrange : Theme.InkSoft, 40, y + 11, W - 80);
                y += 70;
            }
            int shown = 0;
            foreach (string a in list)
            {
                if (++shown > 6) break;
                AccountState st = _engine.State(a);
                var r = new RectangleF(24, y, W - 48, 54);
                Theme.Panel(g, r, 10, false);
                string label = string.IsNullOrEmpty(st.Label) ? a : st.Label;
                string sub = (label == a ? "WTF\\Account\\" + a : a) + (st.Chars > 0 ? "  ·  " + st.Chars + (st.Chars == 1 ? " character" : " characters") : "");
                string right; Color rc;
                if (!status) { right = "Ready"; rc = Theme.InkDim; }
                else if (_engine.Busy != null && string.Equals(_engine.Busy, a, StringComparison.OrdinalIgnoreCase)) { right = "Sending" + new string('.', 1 + _anim % 3); rc = Theme.Rune; }
                else if (_engine.Pending(a)) { right = "Waiting for the game"; rc = Theme.QYellow; }
                else if (st.Msg != null) { right = "Not sent"; rc = Theme.QOrange; sub = st.Msg; }
                else if (st.At > 0) { right = "Synced " + Ago(st.At); rc = Theme.QGreen; }
                else { right = "Not sent yet"; rc = Theme.InkDim; }
                var rf = Theme.TextBold(13.5f);
                float rw = g.MeasureString(right, rf).Width;
                var nf = new StringFormat { Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap };
                using (var b = new SolidBrush(Theme.GoldHi)) g.DrawString(label, Theme.TextBold(15.5f), b, new RectangleF(38, y + 8, W - 100 - rw, 22), nf);
                using (var b = new SolidBrush(st.Msg != null && status ? Theme.A(Theme.QOrange, .9) : Theme.InkDim)) g.DrawString(sub, Theme.Text(12.5f), b, new RectangleF(38, y + 29, W - 90 - (st.Msg != null ? 0 : rw), 18), nf);
                Theme.Dot(g, W - 38 - rw - 4, y + 18, rc);
                using (var b = new SolidBrush(rc)) g.DrawString(right, rf, b, W - 36 - rw, y + 9);
                y += 60;
            }
            if (list.Count > 6) using (var b = new SolidBrush(Theme.InkDim)) { g.DrawString("+ " + (list.Count - 6) + " more", Theme.Text(13), b, 26, y); y += 22; }
            return y + 6;
        }

        float Footer(Graphics g, float y, bool linked)
        {
            y = ToggleRow(g, y, "Start with Windows", Installer.Startup, delegate { Installer.SetStartup(!Installer.Startup); Invalidate(); }, "startup");
            Rule(g, y + 2);
            y = FolderRow(g, y + 12);
            Rule(g, y + 2);
            y += 12;
            if (linked) LinkText(g, "Unlink this PC", 22, y, "unlink", Unlink, Theme.InkSoft);
            else LinkText(g, "Open the site", 22, y, "site", delegate { OpenUrl(Api.Site + "/"); }, Theme.InkSoft);
            using (var b = new SolidBrush(Theme.InkDim))
            {
                string v = "v" + Api.Version;
                var sz = g.MeasureString(v, Theme.Text(12.5f));
                g.DrawString(v, Theme.Text(12.5f), b, W - 26 - sz.Width, y + 2);
            }
            return y + 30;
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
            if (h == null)
            {
                if (e.Y / _scale < 64) { ReleaseCapture(); SendMessage(Handle, 0xA1, (IntPtr)2, IntPtr.Zero); } // drag by the title
                return;
            }
            _down = h.Id; Invalidate();
        }
        protected override void OnMouseUp(MouseEventArgs e)
        {
            var h = At(e.Location);
            string was = _down; _down = null;
            if (h != null && h.On && h.Id == was && h.Do != null) h.Do();
            Invalidate();
        }

        [DllImport("user32.dll")] static extern bool ReleaseCapture();
        [DllImport("user32.dll")] static extern IntPtr SendMessage(IntPtr h, int msg, IntPtr w, IntPtr l);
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
