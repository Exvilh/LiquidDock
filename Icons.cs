using System.Collections.Concurrent;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Runtime.InteropServices;

namespace LiquidDock;

/// <summary>Convierte cualquier icono de Windows en una ficha "squircle" de macOS 26.</summary>
static class Icons
{
    public const int Tile = 384, Body = 308, Margin = (Tile - Body) / 2;
    public const float BodyFrac = Body / (float)Tile;

    static readonly BlockingCollection<Action> jobs = new();
    static Icons()
    {
        var t = new Thread(() => { foreach (var j in jobs.GetConsumingEnumerable()) try { j(); } catch { } }) { IsBackground = true, Name = "iconos" };
        t.SetApartmentState(ApartmentState.STA); t.Start();
    }
    public static void Queue(Action a) => jobs.Add(a);

    // ---- fuentes de icono
    public static Bitmap FromShell(string path)
    {
        var iid = typeof(IShellItemImageFactory).GUID;
        if (string.IsNullOrEmpty(path) || Native.SHCreateItemFromParsingName(path, 0, ref iid, out var o) != 0) return null;
        try
        {
            if (((IShellItemImageFactory)o).GetImage(256L << 32 | 256L, 0x4 | 0x1, out nint hbm) != 0) return null;
            try { return FromHBitmap(hbm); } finally { Native.DeleteObject(hbm); }
        }
        finally { Marshal.ReleaseComObject(o); }
    }
    static Bitmap FromHBitmap(nint hbm)
    {
        nint dc = Native.GetDC(0);
        var bi = new BITMAPINFOHEADER { size = 40 };
        Native.GetDIBits(dc, hbm, 0, 0, null, ref bi, 0);
        int w = bi.w, h = Math.Abs(bi.h); var bits = new byte[w * h * 4];
        bi = new BITMAPINFOHEADER { size = 40, w = w, h = -h, planes = 1, bpp = 32 };
        Native.GetDIBits(dc, hbm, 0, (uint)h, bits, ref bi, 0); Native.ReleaseDC(0, dc);
        bool any = false; for (int i = 3; i < bits.Length; i += 4) if (bits[i] != 0) { any = true; break; }
        if (!any) for (int i = 3; i < bits.Length; i += 4) bits[i] = 255;
        return ToBitmap(bits, w, h);
    }
    public static Bitmap FromResource(string spec)   // "archivo.dll,-55"
    {
        spec = Environment.ExpandEnvironmentVariables(spec); int c = spec.LastIndexOf(',');
        var ic = new nint[1];
        if (Native.PrivateExtractIconsW(spec[..c], int.Parse(spec[(c + 1)..]), 256, 256, ic, new uint[1], 1, 0) == 0 || ic[0] == 0) return null;
        try { using var i = Icon.FromHandle(ic[0]); return i.ToBitmap(); } finally { Native.DestroyIcon(ic[0]); }
    }

    // ---- conversiones
    public static Bitmap ToBitmap(byte[] pbgra, int w, int h)
    {
        var b = new Bitmap(w, h, PixelFormat.Format32bppPArgb);
        var d = b.LockBits(new(0, 0, w, h), ImageLockMode.WriteOnly, b.PixelFormat); Marshal.Copy(pbgra, 0, d.Scan0, pbgra.Length); b.UnlockBits(d); return b;
    }
    public static byte[] Bytes(Bitmap b)
    {
        var d = b.LockBits(new(0, 0, b.Width, b.Height), ImageLockMode.ReadOnly, PixelFormat.Format32bppPArgb);
        var r = new byte[b.Width * b.Height * 4]; Marshal.Copy(d.Scan0, r, 0, r.Length); b.UnlockBits(d); return r;
    }

    static float Sd(float x, float y, float h, float r)
    {
        float qx = Math.Abs(x) - h + r, qy = Math.Abs(y) - h + r, mx = Math.Max(qx, 0), my = Math.Max(qy, 0);
        return Math.Min(Math.Max(qx, qy), 0) + MathF.Pow(MathF.Pow(mx, 2.6f) + MathF.Pow(my, 2.6f), 1 / 2.6f) - r;
    }

    /// <summary>Devuelve BGRA premultiplicado de Tile x Tile.</summary>
    public static byte[] Bake(Bitmap src, bool plate = true)
    {
        int w = src.Width, h = src.Height; var p = Bytes(src);
        int x0 = w, y0 = h, x1 = -1, y1 = -1; double cover = 0;
        for (int y = 0; y < h; y++) for (int x = 0; x < w; x++) { int a = p[(y * w + x) * 4 + 3]; if (a > 24) { x0 = Math.Min(x0, x); x1 = Math.Max(x1, x); y0 = Math.Min(y0, y); y1 = Math.Max(y1, y); } }
        if (x1 < 0) { x0 = y0 = 0; x1 = w - 1; y1 = h - 1; }
        int bw = x1 - x0 + 1, bh = y1 - y0 + 1;
        double lum = 0, sat = 0, aw = 0; double er = 0, eg = 0, eb = 0, e2 = 0, en = 0; int opaqueRing = 0, ring = 0;
        float cx = (x0 + x1) / 2f, cy = (y0 + y1) / 2f;
        for (int y = y0; y <= y1; y++) for (int x = x0; x <= x1; x++)
            {
                int i = (y * w + x) * 4; double a = p[i + 3] / 255.0; cover += a; if (a < .1) continue;
                double b = p[i] / 255.0 / a, g = p[i + 1] / 255.0 / a, r = p[i + 2] / 255.0 / a;
                lum += (0.2126 * r + 0.7152 * g + 0.0722 * b) * a; sat += (Math.Max(r, Math.Max(g, b)) - Math.Min(r, Math.Min(g, b))) * a; aw += a;
                double rr = Math.Sqrt(Math.Pow((x - cx) / (bw / 2.0), 2) + Math.Pow((y - cy) / (bh / 2.0), 2));
                if (rr is > .86 and < .94) { ring++; if (a > .95) { opaqueRing++; er += r; eg += g; eb += b; e2 += r * r + g * g + b * b; en++; } }
            }
        cover /= bw * bh; lum /= aw; sat /= aw;
        bool square = Math.Abs(bw / (double)bh - 1) < .08;
        bool full = square && cover > .925;
        double var_ = 1; if (en > 0) { er /= en; eg /= en; eb /= en; var_ = e2 / en - (er * er + eg * eg + eb * eb); }
        bool disc = !full && square && cover is > .74 and < .83 && opaqueRing > ring * .95 && var_ < .035;

        Color top, bot; float content;
        if (full || disc)
        {
            var c = Color.FromArgb((int)(Math.Clamp(er, 0, 1) * 255), (int)(Math.Clamp(eg, 0, 1) * 255), (int)(Math.Clamp(eb, 0, 1) * 255));
            top = bot = c; content = full ? 1.015f : 0.97f;
        }
        else if (lum > .80 && sat < .18) { top = Color.FromArgb(74, 76, 84); bot = Color.FromArgb(32, 33, 38); content = .70f; }
        else { top = Color.FromArgb(255, 255, 255); bot = Color.FromArgb(229, 231, 236); content = square && cover is > .74 and < .83 ? .80f : .74f; }

        using var img = new Bitmap(Tile, Tile, PixelFormat.Format32bppPArgb);
        using (var g = Graphics.FromImage(img))
        {
            g.InterpolationMode = InterpolationMode.HighQualityBicubic; g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            if (plate) using (var br = new LinearGradientBrush(new Rectangle(0, Margin - 1, Tile, Body + 2), top, bot, 90f)) g.FillRectangle(br, 0, Margin - 1, Tile, Body + 2);
            else content = 1.0f;
            float k = Body * content / Math.Max(bw, bh), dw = bw * k, dh = bh * k;
            using var ia = new ImageAttributes(); ia.SetWrapMode(WrapMode.TileFlipXY);
            g.DrawImage(src, new[] { new PointF(Tile / 2f - dw / 2, Tile / 2f - dh / 2), new PointF(Tile / 2f + dw / 2, Tile / 2f - dh / 2), new PointF(Tile / 2f - dw / 2, Tile / 2f + dh / 2) }, new RectangleF(x0, y0, bw, bh), GraphicsUnit.Pixel, ia);
        }
        var o = Bytes(img); if (!plate) return o;

        // Máscara squircle, canto de cristal y sombra
        float hb = Body / 2f, rad = Body * .275f;
        for (int y = 0; y < Tile; y++) for (int x = 0; x < Tile; x++)
            {
                float fx = x + .5f - Tile / 2f, fy = y + .5f - Tile / 2f, ix = Math.Abs(fx), iy = Math.Abs(fy);
                if (ix < hb - 10 && iy < hb - 10 && (ix < hb - rad || iy < hb - rad)) continue;      // interior: sin canto ni sombra que calcular
                float d = Sd(fx, fy, hb, rad), cov = Math.Clamp(.5f - d, 0, 1);
                int i = (y * Tile + x) * 4; float b = o[i], g = o[i + 1], r = o[i + 2];
                if (cov > 0 && d > -9)
                {
                    float gx = Sd(fx + 1, fy, hb, rad) - Sd(fx - 1, fy, hb, rad), gy = Sd(fx, fy + 1, hb, rad) - Sd(fx, fy - 1, hb, rad), l = MathF.Max(MathF.Sqrt(gx * gx + gy * gy), 1e-4f);
                    float nl = (gx * -.5f + gy * -.866f) / l, dir = nl > 0 ? MathF.Pow(nl, 1.4f) : .55f * MathF.Pow(-nl, 2);
                    float rim = Math.Clamp((d + 5.5f) / 3f, 0, 1) * (.10f + .62f * dir) + Math.Clamp((d + 9) / 9f, 0, 1) * .10f * dir;
                    b += (255 - b) * rim; g += (255 - g) * rim; r += (255 - r) * rim;
                }
                float ds = Sd(fx, fy - 6, hb, rad), sh = .30f * MathF.Exp(-MathF.Pow(Math.Max(ds, 0) / 13f, 1.3f));
                float edge = Math.Min(Math.Min(x, y), Math.Min(Tile - 1 - x, Tile - 1 - y)); sh *= Math.Clamp(edge / 12f, 0, 1);
                float al = cov * 255 + sh * 255 * (1 - cov);
                o[i] = (byte)(b * cov); o[i + 1] = (byte)(g * cov); o[i + 2] = (byte)(r * cov); o[i + 3] = (byte)Math.Min(255, al);
            }
        return o;
    }

    /// <summary>Icono propio para el lanzador de aplicaciones (abre Inicio).</summary>
    public static Bitmap AppsIcon()
    {
        var b = new Bitmap(256, 256, PixelFormat.Format32bppPArgb); using var g = Graphics.FromImage(b); g.SmoothingMode = SmoothingMode.AntiAlias;
        using (var bg = new LinearGradientBrush(new Rectangle(0, 0, 256, 256), Color.FromArgb(250, 251, 254), Color.FromArgb(214, 219, 230), 90f)) g.FillRectangle(bg, 0, 0, 256, 256);
        Color[] c = { Color.FromArgb(255, 95, 87), Color.FromArgb(255, 159, 10), Color.FromArgb(255, 204, 0), Color.FromArgb(52, 199, 89), Color.FromArgb(0, 199, 190), Color.FromArgb(50, 173, 230), Color.FromArgb(0, 122, 255), Color.FromArgb(88, 86, 214), Color.FromArgb(255, 55, 125) };
        for (int i = 0; i < 9; i++)
        {
            float s = 46, x = 41 + i % 3 * 64, y = 41 + i / 3 * 64, r = 28; using var gp = new GraphicsPath();
            gp.AddArc(x, y, r, r, 180, 90); gp.AddArc(x + s - r, y, r, r, 270, 90); gp.AddArc(x + s - r, y + s - r, r, r, 0, 90); gp.AddArc(x, y + s - r, r, r, 90, 90); gp.CloseFigure();
            using var br = new LinearGradientBrush(new RectangleF(x, y - 1, s, s + 2), System.Windows.Forms.ControlPaint.Light(c[i], .35f), c[i], 90f); g.FillPath(br, gp);
        }
        return b;
    }

    /// <summary>Icono «Actualizar»: flecha circular sobre azul.</summary>
    public static Bitmap UpdateIcon()
    {
        var b = new Bitmap(256, 256, PixelFormat.Format32bppPArgb); using var g = Graphics.FromImage(b); g.SmoothingMode = SmoothingMode.AntiAlias;
        using (var bg = new LinearGradientBrush(new Rectangle(0, 0, 256, 256), Color.FromArgb(76, 175, 255), Color.FromArgb(0, 98, 235), 90f)) g.FillRectangle(bg, 0, 0, 256, 256);
        using var pen = new Pen(Color.White, 19) { StartCap = LineCap.Round }; g.DrawArc(pen, 62, 62, 132, 132, -20, 290);
        g.TranslateTransform(128, 128); g.RotateTransform(-90); g.TranslateTransform(66, 0);
        g.FillPolygon(Brushes.White, new PointF[] { new(-31, -4), new(31, -4), new(0, 38) }); return b;
    }

    /// <summary>Texto blanco sobre transparente; el color se aplica al dibujar.</summary>
    public static (byte[] px, int w, int h) Text(string s, float px, bool semibold)
    {
        using var f = new Font(semibold ? "Segoe UI Variable Text Semibold" : "Segoe UI Variable Text", px, FontStyle.Regular, GraphicsUnit.Pixel);
        using var fmt = new StringFormat(StringFormat.GenericTypographic) { FormatFlags = StringFormatFlags.NoWrap | StringFormatFlags.MeasureTrailingSpaces };
        SizeF z; using (var t = new Bitmap(1, 1)) using (var g = Graphics.FromImage(t)) { g.TextRenderingHint = TextRenderingHint.AntiAlias; z = g.MeasureString(s, f, 4000, fmt); }
        int w = (int)MathF.Ceiling(z.Width) + 4, h = (int)MathF.Ceiling(z.Height) + 2;
        using var b = new Bitmap(w, h, PixelFormat.Format32bppPArgb);
        using (var g = Graphics.FromImage(b)) { g.TextRenderingHint = TextRenderingHint.AntiAlias; g.DrawString(s, f, Brushes.White, 2, 1, fmt); }
        return (Bytes(b), w, h);
    }
}
