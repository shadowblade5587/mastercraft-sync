// Mastercraft Sync - the tavern look: the site's colours (style.css :root), Cinzel + Alegreya Sans, gold rims and ornate corners.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;

namespace MastercraftSync
{
    public static class Theme
    {
        // :root tokens of the site
        public static readonly Color Canvas = Hex("#110B07"), Surface = Hex("#1D140E"), Surface2 = Hex("#2A1D14"), Oak = Hex("#3A2716");
        public static readonly Color Ink = Hex("#F4E7CE"), InkSoft = Hex("#BCA98B"), InkDim = Hex("#8E7C63");
        public static readonly Color Gold = Hex("#E9B54C"), GoldHi = Hex("#FFE19A"), GoldLo = Hex("#9A6A1F"), GoldInk = Hex("#1A1006");
        public static readonly Color Ember = Hex("#FF7A2E"), Rune = Hex("#7FE0FF");
        public static readonly Color QOrange = Hex("#FF8040"), QYellow = Hex("#FFD24A"), QGreen = Hex("#40C040");
        public static readonly Color PanelTop = Hex("#22170F"), PanelBot = Hex("#170F0A"), Rim = Hex("#B8893A"), RimDark = Hex("#4A2C0C"), Edge = Hex("#5A3E14");

        static PrivateFontCollection _pfc = new PrivateFontCollection();
        static FontFamily _display, _text, _textBold;
        static readonly List<IntPtr> _mem = new List<IntPtr>();

        public static Color Hex(string h) { return ColorTranslator.FromHtml(h); }
        public static Color A(Color c, double a) { return Color.FromArgb((int)(a * 255), c); }

        public static void LoadFonts()
        {
            foreach (string n in new[] { "Cinzel-Bold.ttf", "AlegreyaSans-Regular.ttf", "AlegreyaSans-Bold.ttf" })
            {
                using (Stream s = Assembly.GetExecutingAssembly().GetManifestResourceStream(n))
                {
                    if (s == null) continue;
                    byte[] b = new byte[s.Length];
                    s.Read(b, 0, b.Length);
                    IntPtr p = Marshal.AllocCoTaskMem(b.Length);
                    Marshal.Copy(b, 0, p, b.Length);
                    _pfc.AddMemoryFont(p, b.Length);
                    _mem.Add(p);
                }
            }
            foreach (FontFamily f in _pfc.Families)
            {
                if (f.Name.StartsWith("Cinzel")) _display = f;
                else if (f.Name.StartsWith("Alegreya")) _text = f;
            }
            _textBold = _text;
        }

        static readonly Dictionary<string, Font> _cache = new Dictionary<string, Font>();
        // Sizes in pixels (the form scales the whole canvas for DPI).
        public static Font Display(float px) { return F("d", px, FontStyle.Bold); }
        public static Font Text(float px) { return F("t", px, FontStyle.Regular); }
        public static Font TextBold(float px) { return F("b", px, FontStyle.Bold); }
        static Font F(string k, float px, FontStyle st)
        {
            string key = k + px;
            Font f;
            if (_cache.TryGetValue(key, out f)) return f;
            FontFamily fam = k == "d" ? _display : _text;
            try
            {
                if (fam == null) throw new Exception();
                if (!fam.IsStyleAvailable(st)) st = fam.IsStyleAvailable(FontStyle.Bold) ? FontStyle.Bold : FontStyle.Regular;
                f = new Font(fam, px, st, GraphicsUnit.Pixel);
            }
            catch { f = new Font(k == "d" ? "Georgia" : "Segoe UI", px, k == "t" ? FontStyle.Regular : FontStyle.Bold, GraphicsUnit.Pixel); }
            _cache[key] = f;
            return f;
        }

        public static GraphicsPath Round(RectangleF r, float rad)
        {
            var p = new GraphicsPath();
            float d = rad * 2;
            if (rad <= 0) { p.AddRectangle(r); return p; }
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }

        public static LinearGradientBrush GoldBrush(RectangleF r, float angle)
        {
            var b = new LinearGradientBrush(new RectangleF(r.X - 1, r.Y - 1, r.Width + 2, r.Height + 2), Color.Black, Color.Black, angle);
            var cb = new ColorBlend();
            cb.Colors = new[] { Hex("#FFF1BE"), Hex("#E9B54C"), Hex("#8A5A14"), Hex("#F2C462"), Hex("#6B430E") };
            cb.Positions = new[] { 0f, .3f, .55f, .8f, 1f };
            b.InterpolationColors = cb;
            return b;
        }

        // The panel: dark oak gradient, black hairline, gold rim, dark inner rim (like .panel + --rim).
        public static void Panel(Graphics g, RectangleF r, float rad, bool glow)
        {
            using (var p = Round(r, rad))
            {
                using (var b = new LinearGradientBrush(r, PanelTop, PanelBot, 90f)) g.FillPath(b, p);
                if (glow)
                    using (var gp = new GraphicsPath())
                    {
                        gp.AddEllipse(r.X - r.Width * .3f, r.Y - r.Height * .5f, r.Width * 1.0f, r.Height * 1.1f);
                        using (var pg = new PathGradientBrush(gp) { CenterColor = A(Hex("#FFB040"), .07), SurroundColors = new[] { Color.Transparent } })
                        {
                            var old = g.Clip; g.SetClip(p, CombineMode.Intersect); g.FillPath(pg, gp); g.Clip = old;
                        }
                    }
                using (var pen = new Pen(Color.Black, 1)) g.DrawPath(pen, p);
            }
            using (var p = Round(new RectangleF(r.X + 1, r.Y + 1, r.Width - 2, r.Height - 2), Math.Max(0, rad - 1)))
            using (var pen = new Pen(Edge, 1)) g.DrawPath(pen, p);
        }

        // The window frame: black, gold rim, dark rim, then the four ornate corners of the site (.ornate .oc).
        public static void Frame(Graphics g, RectangleF r)
        {
            using (var pen = new Pen(Color.Black, 2)) g.DrawRectangle(pen, r.X + 1, r.Y + 1, r.Width - 2, r.Height - 2);
            using (var b = GoldBrush(r, 45f)) using (var pen = new Pen(b, 2)) g.DrawRectangle(pen, r.X + 3, r.Y + 3, r.Width - 6, r.Height - 6);
            using (var pen = new Pen(RimDark, 2)) g.DrawRectangle(pen, r.X + 5, r.Y + 5, r.Width - 10, r.Height - 10);
            using (var pen = new Pen(A(Gold, .18), 1)) g.DrawRectangle(pen, r.X + 7, r.Y + 7, r.Width - 14, r.Height - 14);
            float s = 46;
            Corner(g, r.X + 4, r.Y + 4, s, 1, 1);
            Corner(g, r.Right - 4, r.Y + 4, s, -1, 1);
            Corner(g, r.X + 4, r.Bottom - 4, s, 1, -1);
            Corner(g, r.Right - 4, r.Bottom - 4, s, -1, -1);
        }

        static PointF Q(float x, float y) { return new PointF(x, y); }
        static void AddQuad(GraphicsPath p, PointF a, PointF q, PointF b)
        {
            p.AddBezier(a, new PointF(a.X + 2f / 3 * (q.X - a.X), a.Y + 2f / 3 * (q.Y - a.Y)), new PointF(b.X + 2f / 3 * (q.X - b.X), b.Y + 2f / 3 * (q.Y - b.Y)), b);
        }
        // Same drawing as the site's corner SVG (viewBox 0 0 64 64).
        public static void Corner(Graphics g, float x, float y, float size, int sx, int sy)
        {
            var st = g.Save();
            g.TranslateTransform(x, y);
            g.ScaleTransform(sx * size / 64f, sy * size / 64f);
            var box = new RectangleF(0, 0, 64, 64);
            using (var sh = new Pen(A(Color.Black, .6), 4.5f) { StartCap = LineCap.Round, EndCap = LineCap.Round })
            using (var b = GoldBrush(box, 45f))
            using (var p3 = new Pen(b, 3) { StartCap = LineCap.Round, EndCap = LineCap.Round })
            using (var p14 = new Pen(b, 1.4f) { StartCap = LineCap.Round, EndCap = LineCap.Round })
            using (var p2 = new Pen(b, 2) { StartCap = LineCap.Round, EndCap = LineCap.Round })
            {
                var a = new GraphicsPath(); a.AddLine(3, 62, 3, 16); AddQuad(a, Q(3, 16), Q(3, 3), Q(16, 3)); a.AddLine(16, 3, 62, 3);
                var c = new GraphicsPath(); c.AddLine(10, 62, 10, 20); AddQuad(c, Q(10, 20), Q(10, 10), Q(20, 10)); c.AddLine(20, 10, 62, 10);
                var d = new GraphicsPath(); AddQuad(d, Q(16, 30), Q(16, 16), Q(30, 16));
                var e = new GraphicsPath(); AddQuad(e, Q(22, 40), Q(26, 24), Q(40, 22));
                g.TranslateTransform(0, 1.5f); g.DrawPath(sh, a); g.TranslateTransform(0, -1.5f);
                g.DrawPath(p3, a);
                g.DrawPath(p14, c);
                g.DrawPath(p2, d); g.DrawPath(p2, e);
                // the diamond and the bead
                var dia = new GraphicsPath();
                dia.AddPolygon(new[] { Q(7.5f, 1.1f), Q(13.9f, 7.5f), Q(7.5f, 13.9f), Q(1.1f, 7.5f) });
                g.FillPath(b, dia);
                using (var bead = new SolidBrush(GoldHi)) g.FillEllipse(bead, 16 - 3.2f, 16 - 3.2f, 6.4f, 6.4f);
                a.Dispose(); c.Dispose(); d.Dispose(); e.Dispose(); dia.Dispose();
            }
            g.Restore(st);
        }

        // The Mastercraft shield (assets/favicon.svg), drawn in a box.
        public static void Shield(Graphics g, RectangleF r)
        {
            var st = g.Save();
            float k = Math.Min(r.Width, r.Height) / 72f;
            g.TranslateTransform(r.X + (r.Width - 72 * k) / 2 + 4 * k, r.Y + (r.Height - 72 * k) / 2);
            g.ScaleTransform(k, k);
            var box = new RectangleF(-4, 0, 72, 72);
            using (var gold = GoldBrush(box, 45f))
            {
                var outer = new GraphicsPath();
                outer.AddLine(32, 2, 60, 12); outer.AddLine(60, 12, 60, 32);
                outer.AddBezier(Q(60, 32), Q(60, 50), Q(48, 62), Q(32, 69));
                outer.AddBezier(Q(32, 69), Q(16, 62), Q(4, 50), Q(4, 32));
                outer.AddLine(4, 32, 4, 12); outer.CloseFigure();
                g.FillPath(gold, outer);
                using (var pen = new Pen(Hex("#2A140A"), 1.5f)) g.DrawPath(pen, outer);

                var inner = new GraphicsPath();
                inner.AddLine(32, 8, 54, 16); inner.AddLine(54, 16, 54, 32);
                inner.AddBezier(Q(54, 32), Q(54, 46), Q(45, 56), Q(32, 62));
                inner.AddBezier(Q(32, 62), Q(19, 56), Q(10, 46), Q(10, 32));
                inner.AddLine(10, 32, 10, 16); inner.CloseFigure();
                using (var pg = new PathGradientBrush(inner) { CenterPoint = Q(32, 25), CenterColor = Hex("#7A1E0E"), SurroundColors = new[] { Hex("#1E0604") } })
                    g.FillPath(pg, inner);

                var anvil = new GraphicsPath();
                anvil.AddBezier(Q(15, 30), Q(21, 30), Q(25, 31), Q(29, 31));
                anvil.AddLine(29, 31, 45, 31); anvil.AddLine(45, 31, 49, 28); anvil.AddLine(49, 28, 49, 34); anvil.AddLine(49, 34, 44, 35);
                anvil.AddBezier(Q(44, 35), Q(41, 36), Q(40, 38), Q(40, 41));
                anvil.AddLine(40, 41, 42, 45); anvil.AddLine(42, 45, 23, 45); anvil.AddLine(23, 45, 25, 41);
                anvil.AddBezier(Q(25, 41), Q(25, 37), Q(22, 35), Q(15, 30));
                anvil.CloseFigure();
                g.FillPath(gold, anvil);
                using (var pen = new Pen(gold, 3) { StartCap = LineCap.Round, EndCap = LineCap.Round }) g.DrawLine(pen, 24, 50, 42, 50);
                var hammer = new GraphicsPath(); hammer.AddPolygon(new[] { Q(38, 12), Q(46, 20), Q(42, 24), Q(34, 16) });
                g.FillPath(gold, hammer);
                using (var pen = new Pen(gold, 2.6f) { StartCap = LineCap.Round, EndCap = LineCap.Round }) g.DrawLine(pen, 40, 18, 32, 26);
                using (var bead = new SolidBrush(GoldHi)) g.FillEllipse(bead, 32 - 2.2f, 12.5f - 2.2f, 4.4f, 4.4f);
                outer.Dispose(); inner.Dispose(); anvil.Dispose(); hammer.Dispose();
            }
            g.Restore(st);
        }

        public static Bitmap ShieldBitmap(int size)
        {
            var bmp = new Bitmap(size, size, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.Clear(Color.Transparent);
                float pad = size <= 16 ? 0 : size * .02f;
                Shield(g, new RectangleF(pad, pad, size - 2 * pad, size - 2 * pad));
            }
            return bmp;
        }

        // An .ico with PNG frames, for the exe and the tray.
        public static void WriteIco(string path)
        {
            int[] sizes = { 16, 20, 24, 32, 40, 48, 64, 256 };
            var pngs = new List<byte[]>();
            foreach (int s in sizes)
                using (var b = ShieldBitmap(s)) using (var ms = new MemoryStream()) { b.Save(ms, ImageFormat.Png); pngs.Add(ms.ToArray()); }
            using (var fs = File.Create(path))
            using (var w = new BinaryWriter(fs))
            {
                w.Write((short)0); w.Write((short)1); w.Write((short)sizes.Length);
                int off = 6 + 16 * sizes.Length;
                for (int i = 0; i < sizes.Length; i++)
                {
                    w.Write((byte)(sizes[i] >= 256 ? 0 : sizes[i])); w.Write((byte)(sizes[i] >= 256 ? 0 : sizes[i]));
                    w.Write((byte)0); w.Write((byte)0); w.Write((short)1); w.Write((short)32);
                    w.Write(pngs[i].Length); w.Write(off);
                    off += pngs[i].Length;
                }
                foreach (var p in pngs) w.Write(p);
            }
        }

        // Gold button (.btn) or ghost button (.btn--ghost).
        public static void Button(Graphics g, RectangleF r, string text, bool gold, bool hover, bool enabled, bool down)
        {
            if (down) r.Offset(0, 1);
            else if (hover && enabled) r.Offset(0, -1);
            using (var p = Round(r, 9))
            {
                if (gold)
                {
                    using (var sh = Round(new RectangleF(r.X, r.Y + 6, r.Width, r.Height), 9))
                    using (var sb = new SolidBrush(A(Gold, enabled ? (hover ? .30 : .18) : .05))) g.FillPath(sb, sh);
                    var cb = new ColorBlend { Colors = new[] { GoldHi, Gold, GoldLo }, Positions = new[] { 0f, .45f, 1f } };
                    using (var b = new LinearGradientBrush(r, GoldHi, GoldLo, 90f) { InterpolationColors = cb }) g.FillPath(b, p);
                    if (hover && enabled) using (var hb = new SolidBrush(A(Color.White, .08))) g.FillPath(hb, p);
                    using (var pen = new Pen(Hex("#5A3A10"), 1)) g.DrawPath(pen, p);
                    using (var pen = new Pen(A(Color.White, .55), 1)) g.DrawLine(pen, r.X + 8, r.Y + 1.5f, r.Right - 8, r.Y + 1.5f);
                }
                else
                {
                    using (var b = new SolidBrush(A(Surface, .75))) g.FillPath(b, p);
                    using (var pen = new Pen(hover && enabled ? GoldHi : A(Gold, .45), 1)) g.DrawPath(pen, p);
                }
                if (!enabled) using (var b = new SolidBrush(A(Canvas, .45))) g.FillPath(b, p);
            }
            var f = Display(12.5f);
            var fmt = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
            using (var b = new SolidBrush(gold ? GoldInk : (hover && enabled ? GoldHi : Ink)))
                g.DrawString(text.ToUpperInvariant(), f, b, new RectangleF(r.X, r.Y + 1, r.Width, r.Height), fmt);
        }

        // The on/off switch.
        public static void Toggle(Graphics g, RectangleF r, bool on, bool hover)
        {
            using (var p = Round(r, r.Height / 2))
            {
                using (var b = new SolidBrush(on ? A(QGreen, .25) : A(Color.Black, .45))) g.FillPath(b, p);
                using (var pen = new Pen(on ? A(QGreen, .8) : (hover ? Gold : Edge), 1)) g.DrawPath(pen, p);
            }
            float d = r.Height - 6;
            float x = on ? r.Right - d - 3 : r.X + 3;
            var kr = new RectangleF(x, r.Y + 3, d, d);
            using (var b = GoldBrush(kr, 45f)) g.FillEllipse(b, kr);
            using (var pen = new Pen(Hex("#2A140A"), 1)) g.DrawEllipse(pen, kr);
        }

        public static void Dot(Graphics g, float cx, float cy, Color c)
        {
            using (var gp = new GraphicsPath())
            {
                gp.AddEllipse(cx - 9, cy - 9, 18, 18);
                using (var pg = new PathGradientBrush(gp) { CenterColor = A(c, .45), SurroundColors = new[] { Color.Transparent } }) g.FillPath(pg, gp);
            }
            using (var b = new SolidBrush(c)) g.FillEllipse(b, cx - 4, cy - 4, 8, 8);
        }

        // Fine grain like the site's body noise.
        public static TextureBrush Grain()
        {
            var bmp = new Bitmap(128, 128, PixelFormat.Format32bppArgb);
            var rnd = new Random(7);
            for (int y = 0; y < 128; y++)
                for (int x = 0; x < 128; x++)
                {
                    int v = rnd.Next(256);
                    bmp.SetPixel(x, y, Color.FromArgb(v < 128 ? 0 : (v - 128) / 9, 128, 90, 50));
                }
            return new TextureBrush(bmp);
        }
    }
}
