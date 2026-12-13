// Generates every CherrySync image from code so the Switch and PC share one logo.
//   out: switch/icon.jpg (256 nro icon), switch/romfs/*.bin (logo, background, fonts),
//        pc/CherrySync.ico, pc/logo.png, art/preview_*.png
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;

static class Art {
    // Free (SIL Open Font License) fonts from assets/fonts: Noto Sans.
    static PrivateFontCollection fonts;
    public static void LoadFonts(string dir) {
        fonts = new PrivateFontCollection();
        foreach (var f in Directory.GetFiles(dir, "*.ttf")) fonts.AddFontFile(f);
    }
    public static FontFamily Fam(string name) {
        var f = fonts.Families.FirstOrDefault(x => x.Name == name);
        if (f == null) throw new Exception("font not found in assets/fonts: " + name);
        return f;
    }
    public static readonly Color Bone = Color.FromArgb(237, 227, 209), Crimson = Color.FromArgb(196, 40, 58),
        Deep = Color.FromArgb(14, 7, 9), Wine = Color.FromArgb(74, 15, 26);

    // The logo, drawn in a 256x256 design space: "cherry sync!" in chunky cream hand-lettering beside a cherry that
    // carries the two sync arrows, on cherry red. bg: 1 = round disk, 2 = full square.
    // Under 64 px only the cherry is shown: the words are unreadable there.
    public static readonly Color Cherry = Color.FromArgb(222, 6, 40), Cream = Color.FromArgb(253, 243, 214);
    public static void Logo(Graphics g, float x, float y, float size, int bg) {
        var st = g.Save();
        g.TranslateTransform(x, y); g.ScaleTransform(size / 256f, size / 256f);
        g.SmoothingMode = SmoothingMode.AntiAlias; g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        if (custom != null) { CustomLogo(g, size, bg); g.Restore(st); return; }
        using (var path = new GraphicsPath()) {
            if (bg == 1) path.AddEllipse(4, 4, 248, 248); else path.AddRectangle(new RectangleF(0, 0, 256, 256));
            g.FillPath(new SolidBrush(Cherry), path);
        }
        if (size < 64) CherryMark(g, 124, 148, bg == 1 ? 72 : 84, Cream, Cherry);
        else {
            var t = g.Save(); g.TranslateTransform(128, 128); g.RotateTransform(-9); g.TranslateTransform(-128, -128);
            Word(g, "cherry", 26, 119, 36);
            Word(g, "sync!", 40, 157, 36);
            g.Restore(t);
            CherryMark(g, 194, 136, 42, Cream, Cherry);
        }
        if (bg == 1) g.DrawEllipse(new Pen(Color.FromArgb(120, Bone), 3), 5.5f, 5.5f, 245, 245);
        g.Restore(st);
    }
    // One word of the logo in chunky, slightly uneven hand-lettering: each letter is nudged, tilted a little and
    // thickened with a round pen. x = left edge, baseline = where the letters sit, em = letter size.
    static float Word(Graphics g, string s, float x, float baseline, float em) {
        var fam = Fam("Noto Sans SemiBold"); var rnd = new Random(s.Length * 31 + s[0]);
        float ascent = em * fam.GetCellAscent(FontStyle.Regular) / fam.GetEmHeight(FontStyle.Regular);
        using (var pen = new Pen(Cream, em * 0.10f) { LineJoin = LineJoin.Round })
            foreach (char c in s)
                using (var p = new GraphicsPath()) {
                    p.AddString(c.ToString(), fam, (int)FontStyle.Regular, em, new PointF(0, 0), StringFormat.GenericTypographic);
                    var bb = p.GetBounds();
                    var m = new Matrix();
                    m.Translate(x - bb.X, baseline - ascent + (float)(rnd.NextDouble() - .5) * em * 0.08f);
                    m.RotateAt((float)(rnd.NextDouble() - .5) * 8, new PointF(bb.X + bb.Width / 2, ascent - em * 0.25f));
                    p.Transform(m);
                    g.FillPath(new SolidBrush(Cream), p); g.DrawPath(pen, p);
                    x += bb.Width + em * 0.14f;
                }
        return x;
    }
    // The header both apps show on the red page: the cherry, then "cherry sync!" on one line, cream on nothing.
    public static Bitmap Wordmark(int w, int h) {   // drawn in a 520x100 design space
        var b = new Bitmap(w, h, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(b)) {
            g.Clear(Color.Transparent); g.SmoothingMode = SmoothingMode.AntiAlias; g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.ScaleTransform(w / 520f, h / 100f);
            CherryMark(g, 50, 62, 33, Cream, Cherry);
            float x = Word(g, "cherry", 106, 78, 62);
            Word(g, "sync!", x + 14, 78, 62);
        }
        return b;
    }
    // The cherry alone, cream on nothing (the Backups screen's header).
    public static Bitmap Mark(int size) {
        var b = new Bitmap(size, size, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(b)) {
            g.Clear(Color.Transparent); g.SmoothingMode = SmoothingMode.AntiAlias; g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.ScaleTransform(size / 256f, size / 256f);
            CherryMark(g, 122, 150, 88, Cream, Cherry);
        }
        return b;
    }
    // The cherry: a slightly lumpy round body, a stem curling up to the right, and the two sync arrows inside (in `glyph`).
    static void CherryMark(Graphics g, float cx, float cy, float r, Color body, Color glyph) {
        float[] wob = { 1.00f, 0.97f, 1.01f, 0.98f, 1.02f, 0.99f, 0.97f, 1.01f, 0.98f, 1.02f }; var pts = new PointF[10];
        for (int i = 0; i < 10; i++) { double a = i * Math.PI / 5; pts[i] = new PointF(cx + r * wob[i] * (float)Math.Cos(a), cy + r * 0.96f * wob[i] * (float)Math.Sin(a)); }
        g.FillClosedCurve(new SolidBrush(body), pts, FillMode.Winding, 0.5f);
        using (var stem = new Pen(body, r * 0.2f) { StartCap = LineCap.Round, EndCap = LineCap.Round })
            g.DrawBezier(stem, cx - r * 0.04f, cy - r * 0.86f, cx - r * 0.06f, cy - r * 1.34f, cx + r * 0.12f, cy - r * 1.56f, cx + r * 0.5f, cy - r * 1.44f);
        // sync arrows: two arcs chasing each other round a circle, each ending in an arrowhead
        float ar = r * 0.5f, w = r * 0.15f, h = w * 1.35f;
        using (var pen = new Pen(glyph, w) { StartCap = LineCap.Round })
            for (int k = 0; k < 2; k++) {
                float start = 200 + k * 180, sweep = 112;
                g.DrawArc(pen, cx - ar, cy - ar, 2 * ar, 2 * ar, start, sweep);
                double e = (start + sweep) * Math.PI / 180; float ex = cx + ar * (float)Math.Cos(e), ey = cy + ar * (float)Math.Sin(e);
                float tx = -(float)Math.Sin(e), ty = (float)Math.Cos(e), nx = (float)Math.Cos(e), ny = (float)Math.Sin(e);
                g.FillPolygon(new SolidBrush(glyph), new[] { new PointF(ex + tx * h * 1.5f, ey + ty * h * 1.5f), new PointF(ex + nx * h, ey + ny * h), new PointF(ex - nx * h, ey - ny * h) });
            }
    }
    // A picture used as the logo in place of the drawn one: art/logo_custom.png or .jpg (square; kept out of the
    // repository). Sizes under 64 px show only its mark: the square "x y size" in art/logo_custom_mark.txt, if that exists.
    static Bitmap custom; static Rectangle customMark;
    public static void LoadCustomLogo(string artDir) {
        foreach (var n in new[] { "logo_custom.png", "logo_custom.jpg" }) { var p = Path.Combine(artDir, n); if (File.Exists(p)) { custom = new Bitmap(p); break; } }
        var mk = Path.Combine(artDir, "logo_custom_mark.txt");
        if (custom != null && File.Exists(mk)) {
            var v = File.ReadAllText(mk).Split(new[] { ' ', '\t', '\r', '\n', ',' }, StringSplitOptions.RemoveEmptyEntries).Select(int.Parse).ToArray();
            if (v.Length == 3) customMark = new Rectangle(v[0], v[1], v[2], v[2]);
        }
    }
    static void CustomLogo(Graphics g, float size, int bg) {   // in the 256x256 design space; bg as for Logo
        bool mark = size < 64 && !customMark.IsEmpty;   // small icons: the mark alone
        using (var tile = new Bitmap(256, 256, PixelFormat.Format32bppArgb)) {
            using (var t = Graphics.FromImage(tile)) {
                t.InterpolationMode = InterpolationMode.HighQualityBicubic; t.PixelOffsetMode = PixelOffsetMode.HighQuality;
                t.Clear(custom.GetPixel(2, 2));   // the picture's own background colour, so a round crop loses nothing
                var src = mark ? customMark : new Rectangle(0, 0, custom.Width, custom.Height);
                float inset = bg == 2 ? 0 : mark ? 30 : 12;   // inside a circle the picture sits a little smaller
                t.DrawImage(custom, new RectangleF(inset, inset, 256 - 2 * inset, 256 - 2 * inset), src, GraphicsUnit.Pixel);
            }
            using (var path = new GraphicsPath()) using (var tb = new TextureBrush(tile)) {
                if (bg == 2) path.AddRectangle(new RectangleF(0, 0, 256, 256)); else path.AddEllipse(4, 4, 248, 248);
                g.FillPath(tb, path);
            }
        }
        if (bg == 1) g.DrawEllipse(new Pen(Color.FromArgb(150, Bone), 3), 5.5f, 5.5f, 245, 245);
    }
    public static GraphicsPath RoundRect(RectangleF r, float rad) {
        var p = new GraphicsPath(); float d = rad * 2;
        p.AddArc(r.X, r.Y, d, d, 180, 90); p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90); p.AddArc(r.X, r.Bottom - d, d, d, 90, 90); p.CloseFigure(); return p;
    }
    static GraphicsPath Ellipse(float cx, float cy, float r) { var p = new GraphicsPath(); p.AddEllipse(cx - r, cy - r, 2 * r, 2 * r); return p; }

    // The page behind everything: Team Cherry's red, a little lighter towards the upper middle. Nothing else on it.
    public static Bitmap Background(int w, int h) {
        var bmp = new Bitmap(w, h, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bmp)) {
            g.SmoothingMode = SmoothingMode.AntiAlias; var edge = Color.FromArgb(200, 2, 34); g.Clear(edge);
            using (var p = Ellipse(w * 0.5f, h * 0.38f, Math.Max(w, h) * 0.8f)) using (var br = new PathGradientBrush(p)) {
                br.CenterColor = Color.FromArgb(234, 22, 54); br.SurroundColors = new[] { edge }; g.FillRectangle(br, 0, 0, w, h);
            }
        }
        return bmp;
    }

    // Font sheet: "SKFT", u16 lineHeight, u16 ascent, u16 count, u16 atlasW, u16 atlasH,
    // count x { u32 codepoint, u16 x, y, w, h, s16 offX, offY (from line top), advance }, atlas (8-bit alpha).
    public static byte[] FontSheet(string family, float px, FontStyle style, IEnumerable<int> cps) {
        var fam = Fam(family); var font = new Font(fam, px, style, GraphicsUnit.Pixel);
        int ascent = (int)Math.Round(px * fam.GetCellAscent(style) / fam.GetEmHeight(style));
        int line = (int)Math.Ceiling(px * fam.GetLineSpacing(style) / fam.GetEmHeight(style));
        var glyphs = new List<Tuple<int, Bitmap, int, int, int>>();  // cp, crop, offX, offY, adv
        var fmt = (StringFormat)StringFormat.GenericTypographic.Clone(); fmt.FormatFlags |= StringFormatFlags.MeasureTrailingSpaces;
        int pad = (int)px;
        foreach (int cp in cps) {
            string s = char.ConvertFromUtf32(cp);
            using (var tmp = new Bitmap((int)(px * 3), (int)(px * 3), PixelFormat.Format32bppArgb))
            using (var g = Graphics.FromImage(tmp)) {
                g.Clear(Color.Black); g.TextRenderingHint = TextRenderingHint.AntiAlias;
                g.DrawString(s, font, Brushes.White, pad, pad, fmt);
                int adv = (int)Math.Round(g.MeasureString(s, font, new PointF(0, 0), fmt).Width);
                int x0 = tmp.Width, y0 = tmp.Height, x1 = -1, y1 = -1;
                for (int yy = 0; yy < tmp.Height; yy++) for (int xx = 0; xx < tmp.Width; xx++)
                    if (tmp.GetPixel(xx, yy).R > 8) { x0 = Math.Min(x0, xx); y0 = Math.Min(y0, yy); x1 = Math.Max(x1, xx); y1 = Math.Max(y1, yy); }
                if (x1 < 0) { glyphs.Add(Tuple.Create(cp, (Bitmap)null, 0, 0, adv)); continue; }
                var crop = tmp.Clone(new Rectangle(x0, y0, x1 - x0 + 1, y1 - y0 + 1), PixelFormat.Format32bppArgb);
                glyphs.Add(Tuple.Create(cp, crop, x0 - pad, y0 - pad, adv));
            }
        }
        int aw = 1024, cx = 0, cy = 0, rowH = 0; var pos = new Dictionary<int, Point>();
        foreach (var gl in glyphs.Where(t => t.Item2 != null)) {
            if (cx + gl.Item2.Width + 1 > aw) { cx = 0; cy += rowH + 1; rowH = 0; }
            pos[gl.Item1] = new Point(cx, cy); cx += gl.Item2.Width + 1; rowH = Math.Max(rowH, gl.Item2.Height);
        }
        int ah = cy + rowH + 1; var atlas = new byte[aw * ah];
        foreach (var gl in glyphs.Where(t => t.Item2 != null)) {
            var p = pos[gl.Item1];
            for (int yy = 0; yy < gl.Item2.Height; yy++) for (int xx = 0; xx < gl.Item2.Width; xx++) atlas[(p.Y + yy) * aw + p.X + xx] = gl.Item2.GetPixel(xx, yy).R;
        }
        var ms = new MemoryStream(); var w = new BinaryWriter(ms);
        w.Write(new[] { (byte)'S', (byte)'K', (byte)'F', (byte)'T' }); w.Write((ushort)line); w.Write((ushort)ascent);
        w.Write((ushort)glyphs.Count); w.Write((ushort)aw); w.Write((ushort)ah);
        foreach (var gl in glyphs) {
            var p = gl.Item2 != null ? pos[gl.Item1] : Point.Empty;
            w.Write((uint)gl.Item1); w.Write((ushort)p.X); w.Write((ushort)p.Y);
            w.Write((ushort)(gl.Item2 == null ? 0 : gl.Item2.Width)); w.Write((ushort)(gl.Item2 == null ? 0 : gl.Item2.Height));
            w.Write((short)gl.Item3); w.Write((short)gl.Item4); w.Write((short)gl.Item5);
        }
        w.Write(atlas); return ms.ToArray();
    }

    static byte[] Rgba(Bitmap b) {  // straight RGBA8 rows
        var d = b.LockBits(new Rectangle(0, 0, b.Width, b.Height), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        var raw = new byte[b.Width * b.Height * 4]; Marshal.Copy(d.Scan0, raw, 0, raw.Length); b.UnlockBits(d);
        for (int i = 0; i < raw.Length; i += 4) { byte t = raw[i]; raw[i] = raw[i + 2]; raw[i + 2] = t; }  // BGRA -> RGBA
        return raw;
    }
    // Small stat icons (original drawings) in the app's own style: flat cherry red with cream details and slightly
    // lumpy, hand-cut outlines, like the cherry in the logo. "mask" = health in both games; "rosary" and "shard" are
    // Silksong's currency and shell shards; "geo" and "essence" are Hollow Knight's. Drawn at 4x and scaled down.
    public static readonly string[] StatKinds = { "mask", "rosary", "shard", "geo", "essence" };
    static GraphicsPath Blob(params float[] xy) {   // a closed, softly rounded outline through the given points
        var pts = new PointF[xy.Length / 2]; for (int i = 0; i < pts.Length; i++) pts[i] = new PointF(xy[2 * i], xy[2 * i + 1]);
        var p = new GraphicsPath(); p.AddClosedCurve(pts, 0.35f); return p;
    }
    static Bitmap StatIcon(string kind, int size) {
        int S = size * 4; var big = new Bitmap(S, S, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(big)) {
            g.Clear(Color.Transparent); g.SmoothingMode = SmoothingMode.AntiAlias; g.PixelOffsetMode = PixelOffsetMode.HighQuality; g.ScaleTransform(S / 100f, S / 100f);
            var red = new SolidBrush(Cherry); var cream = new SolidBrush(Color.FromArgb(255, 250, 238));
            var soft = new Pen(Cherry, 8) { LineJoin = LineJoin.Round };   // rounds off the corners of the angular shapes
            if (kind == "mask") {   // a round-browed mask tapering to the chin, with two slanted eyes
                using (var p = Blob(50, 4, 80, 12, 93, 40, 82, 72, 50, 97, 18, 72, 7, 40, 20, 12)) g.FillPath(red, p);
                foreach (var side in new[] { -1, 1 }) {
                    var st = g.Save(); g.TranslateTransform(50 + side * 19, 54); g.RotateTransform(side * 12);
                    g.FillEllipse(cream, -11, -16, 22, 32); g.Restore(st);
                }
            } else if (kind == "rosary") {   // one bead on its string
                using (var str = new Pen(Cherry, 9) { StartCap = LineCap.Round, EndCap = LineCap.Round }) g.DrawLine(str, 50, 6, 50, 94);
                g.FillEllipse(red, 16, 17, 68, 66);
                g.FillEllipse(cream, 37, 37, 26, 26);
            } else if (kind == "geo") {   // a chunky cut stone
                var pts = new[] { new PointF(50, 9), new PointF(87, 36), new PointF(73, 88), new PointF(27, 88), new PointF(13, 36) };
                g.FillPolygon(red, pts); g.DrawPolygon(soft, pts);
                using (var facet = new Pen(Color.FromArgb(255, 250, 238), 6) { LineJoin = LineJoin.Round, StartCap = LineCap.Round, EndCap = LineCap.Round })
                    g.DrawLines(facet, new[] { new PointF(33, 44), new PointF(50, 30), new PointF(67, 44), new PointF(59, 70), new PointF(41, 70), new PointF(33, 44) });
            } else if (kind == "essence") {   // a wisp: a drop with a curled tip and a bright heart
                using (var p = new GraphicsPath()) {
                    p.AddBezier(58, 4, 62, 30, 90, 44, 86, 68); p.AddBezier(86, 68, 82, 92, 54, 100, 36, 92);
                    p.AddBezier(36, 92, 12, 82, 10, 56, 26, 38); p.AddBezier(26, 38, 38, 24, 40, 16, 58, 4); p.CloseFigure();
                    g.FillPath(red, p);
                }
                g.FillEllipse(cream, 36, 50, 26, 26);
            } else {   // "shard": a jagged splinter of shell with one crack
                var pts = new[] { new PointF(34, 8), new PointF(70, 22), new PointF(88, 58), new PointF(58, 92), new PointF(40, 68), new PointF(14, 44) };
                g.FillPolygon(red, pts); g.DrawPolygon(soft, pts);
                using (var crack = new Pen(Color.FromArgb(255, 250, 238), 6) { LineJoin = LineJoin.Round, StartCap = LineCap.Round, EndCap = LineCap.Round })
                    g.DrawLines(crack, new[] { new PointF(42, 28), new PointF(58, 46), new PointF(52, 62), new PointF(62, 76) });
            }
        }
        var small = new Bitmap(size, size, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(small)) { g.InterpolationMode = InterpolationMode.HighQualityBicubic; g.PixelOffsetMode = PixelOffsetMode.HighQuality; g.DrawImage(big, 0, 0, size, size); }
        big.Dispose(); return small;
    }
    static Bitmap LogoBitmap(int size, int bg) {
        var b = new Bitmap(size, size, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(b)) { g.Clear(Color.Transparent); Logo(g, 0, 0, size, bg); }
        return b;
    }
    static byte[] Ico(int[] sizes) {  // PNG-compressed icon entries
        var pngs = sizes.Select(s => { var ms = new MemoryStream(); LogoBitmap(s, 1).Save(ms, ImageFormat.Png); return ms.ToArray(); }).ToList();
        var o = new MemoryStream(); var w = new BinaryWriter(o);
        w.Write((ushort)0); w.Write((ushort)1); w.Write((ushort)sizes.Length);
        int off = 6 + 16 * sizes.Length;
        for (int i = 0; i < sizes.Length; i++) {
            w.Write((byte)(sizes[i] >= 256 ? 0 : sizes[i])); w.Write((byte)(sizes[i] >= 256 ? 0 : sizes[i]));
            w.Write((byte)0); w.Write((byte)0); w.Write((ushort)1); w.Write((ushort)32); w.Write(pngs[i].Length); w.Write(off); off += pngs[i].Length;
        }
        foreach (var p in pngs) w.Write(p);
        return o.ToArray();
    }

    static int Main(string[] args) {
        // the repository folder: given, or the parent of the folder this tool is in (art/)
        string root = Path.GetFullPath(args.Length > 0 ? args[0] : Path.Combine(AppDomain.CurrentDomain.BaseDirectory, ".."));
        LoadFonts(Path.Combine(root, @"assets\fonts"));
        LoadCustomLogo(Path.Combine(root, "art"));
        string romfs = Path.Combine(root, @"switch\romfs"); Directory.CreateDirectory(romfs);
        // Switch nro icon (256 JPEG, full square)
        using (var b = LogoBitmap(256, 2)) {
            var enc = ImageCodecInfo.GetImageEncoders().First(e => e.MimeType == "image/jpeg");
            var ep = new EncoderParameters(1); ep.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, 95L);
            b.Save(Path.Combine(root, @"switch\icon.jpg"), enc, ep);
        }
        using (var b = Mark(112)) File.WriteAllBytes(Path.Combine(romfs, "logo112.rgba"), Rgba(b));
        using (var b = Wordmark(520, 100)) File.WriteAllBytes(Path.Combine(romfs, "wordmark.rgba"), Rgba(b));
        using (var b = Background(1280, 720)) { File.WriteAllBytes(Path.Combine(romfs, "bg.rgba"), Rgba(b)); b.Save(Path.Combine(root, @"art\preview_bg.png"), ImageFormat.Png); }
        // PC icon + logo
        File.WriteAllBytes(Path.Combine(root, @"pc\CherrySync.ico"), Ico(new[] { 16, 24, 32, 48, 64, 128, 256 }));
        using (var b = Wordmark(1040, 200)) b.Save(Path.Combine(root, @"pc\wordmark.png"), ImageFormat.Png);
        using (var b = LogoBitmap(512, 2)) b.Save(Path.Combine(root, @"art\preview_logo.png"), ImageFormat.Png);
        using (var b = Background(620, 826)) b.Save(Path.Combine(root, @"pc\bg.png"), ImageFormat.Png);
        using (var b = LogoBitmap(256, 2)) b.Save(Path.Combine(root, @"art\preview_icon.png"), ImageFormat.Png);
        // stat icons: Switch (24 px raw RGBA), PC (32 px PNG, drawn at 16-18 px), and a large preview
        var kinds = StatKinds;
        using (var prev = new Bitmap(kinds.Length * 140, 240, PixelFormat.Format32bppArgb)) {
            using (var g = Graphics.FromImage(prev)) {
                g.Clear(Color.FromArgb(255, 250, 238));
                for (int i = 0; i < kinds.Length; i++) {
                    using (var b = StatIcon(kinds[i], 24)) File.WriteAllBytes(Path.Combine(romfs, "ico_" + kinds[i] + ".rgba"), Rgba(b));
                    using (var b = StatIcon(kinds[i], 32)) b.Save(Path.Combine(root, @"pc\ico_" + kinds[i] + ".png"), ImageFormat.Png);
                    using (var b = StatIcon(kinds[i], 120)) g.DrawImage(b, 10 + i * 140, 10);
                    g.InterpolationMode = InterpolationMode.NearestNeighbor; g.PixelOffsetMode = PixelOffsetMode.Half;
                    using (var b = StatIcon(kinds[i], 24)) g.DrawImage(b, 46 + i * 140, 140, 96, 96);   // the Switch size, 4x
                }
            }
            prev.Save(Path.Combine(root, @"art\preview_icons.png"), ImageFormat.Png);
        }
        // fonts for the Switch UI
        var ascii = Enumerable.Range(32, 95).ToList();
        var extra = new List<int>(ascii) { 0x2192, 0x00B7, 0x2026, 0x2014, 0x2194, 0x2212 };
        File.WriteAllBytes(Path.Combine(romfs, "f_title.bin"), FontSheet("Noto Sans SemiBold", 46, FontStyle.Regular, ascii));
        File.WriteAllBytes(Path.Combine(romfs, "f_head.bin"), FontSheet("Noto Sans SemiBold", 24, FontStyle.Regular, ascii));
        File.WriteAllBytes(Path.Combine(romfs, "f_big.bin"), FontSheet("Noto Sans SemiBold", 36, FontStyle.Regular, ascii));
        File.WriteAllBytes(Path.Combine(romfs, "f_body.bin"), FontSheet("Noto Sans", 22, FontStyle.Regular, extra));
        File.WriteAllBytes(Path.Combine(romfs, "f_bold.bin"), FontSheet("Noto Sans SemiBold", 22, FontStyle.Regular, extra));
        File.WriteAllBytes(Path.Combine(romfs, "f_small.bin"), FontSheet("Noto Sans", 18, FontStyle.Regular, extra));
        Console.WriteLine("art written");
        return 0;
    }
}
