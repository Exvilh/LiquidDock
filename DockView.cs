using System.Numerics;

namespace LiquidDock;

/// <summary>
/// Geometría y dibujo. Todo se calcula en dos ejes: "a lo largo" del dock y "profundidad" desde el borde
/// de la pantalla; Box() lo traduce a píxeles según esté abajo, a la izquierda o a la derecha.
/// </summary>
sealed partial class Dock
{
    int ox, oy; List<WinInfo> zwins = new();
    float Gap => 5.5f * S;
    float Len => pos == 0 ? W : H;
    float Along => pos == 0 ? mx : my;
    float Depth => pos == 0 ? H - my : pos == 1 ? mx : W - mx;
    (float x, float y, float w, float h) Box(float a, float c, float la, float lc) => pos switch { 0 => (a, H - c - lc, la, lc), 1 => (c, a, lc, la), _ => (W - c - lc, a, lc, la) };
    int FirstApp { get { int k = items.FindIndex(i => i.Kind == Kind.App); return k >= 0 ? k : EndApps; } }
    int EndApps { get { int k = items.FindIndex(i => i.Kind is Kind.Sep or Kind.Update or Kind.Downloads or Kind.Trash); return k >= 0 ? k : items.Count; } }

    void Layout()
    {
        float units = 0; foreach (var i in items) units += (i.Kind == Kind.Sep ? .34f : 1) * i.Appear;
        T = Math.Min(cfg.TileSize * S, Len * 0.93f / Math.Max(units, 1));
        float M = Math.Max(cfg.MagnifiedSize * S / T, 1), pad = T * .10f, R = T * 3f, at = Along;
        float total = 0; foreach (var i in items) { i.Cell = (i.Kind == Kind.Sep ? .34f : 1) * T * i.Appear; total += i.Cell; }
        float left = Len / 2f - total / 2, x = left; foreach (var i in items) { i.Rest = x + i.Cell / 2; x += i.Cell; }
        // Ampliación: el punto bajo el cursor queda fijo y el resto se aparta
        float m = Math.Clamp(at, left, left + total), acc = 0, nm = 0; bool found = false;
        foreach (var i in items)
        {
            float c = MathF.Cos(MathF.PI / 2 * Math.Min(1, Math.Abs(at - i.Rest) / R));
            i.Scale = i.Kind == Kind.Sep ? 1 : 1 + (M - 1) * mag * c * c;
            i.Wd = i.Cell * i.Scale; float a = i.Rest - i.Cell / 2;
            if (!found && m <= a + i.Cell + .001f) { nm = acc + (i.Cell > .01f ? (m - a) / i.Cell : 0) * i.Wd; found = true; }
            acc += i.Wd;
        }
        if (!found) nm = acc;
        float off = m - nm; x = off; foreach (var i in items) { i.X = x + i.Wd / 2; x += i.Wd; }
        float hb = T * 1.17f;
        barL = off - pad; barR = x + pad; barN = inset + Gap - hideT * (hb + Gap + inset + 14 * S); barF = barN + hb;

        var (l, t, w, h) = Box(barL - 30 * S, 0, barR - barL + 60 * S, hovered ? barN + T * M * 1.05f : Math.Max(barF, 0) + 30 * S);
        float rr = l + w, b = t + h;
        if (menu != null) { l = Math.Min(l, menuX - 30 * S); t = Math.Min(t, menuY - 30 * S); rr = Math.Max(rr, menuX + menuW + 30 * S); b = Math.Max(b, menuY + menuH + 30 * S); }
        r?.SetActiveRegion(l, t, rr, b);
    }
    const float Margin = (1 - Icons.BodyFrac) / 2;
    /// <summary>Distancia del borde de la pantalla al borde cercano de la ficha.</summary>
    float TileN(DockItem i) => barN + .21f * T - Margin * T * i.Scale + Bounce(i) + i.Lift;

    float Bounce(DockItem i)
    {
        if (i.BounceStart < 0) return 0;
        const double P = 0.62; double t = (now - i.BounceStart) / P; int n = (int)t; double f = t - n;
        bool stop = i.Launching ? n >= 1 && i.Wins.Count > 0 || n >= 16 : n >= i.BounceCount;
        if (stop) { i.BounceStart = -1; i.Launching = false; return 0; }
        return (float)(4 * f * (1 - f)) * T * .62f;
    }

    bool InZone()
    {
        if (forceHidden) return false;
        float a = Along, d = Depth; bool inBar = a >= barL && a <= barR && d >= -2;
        if (hideT > .5f && !hovered) return inBar && d <= 3;
        float far = hovered && cfg.AutoHide ? Math.Max(barF, inset + Gap + T * 1.17f) : barF;
        if (inBar && d <= far) return true;
        if (!hovered || d < -2) return false;
        foreach (var i in items) if (i.Kind != Kind.Sep && Math.Abs(a - i.X) <= i.Wd / 2 && d <= TileN(i) + T * i.Scale - T * .08f) return true;
        return false;
    }
    void UpdateHover()
    {
        bool z = InZone(); if (z) lastHover = now;
        hovered = z; hot = -1; float a = Along;
        if (z) for (int k = 0; k < items.Count; k++) if (Math.Abs(a - items[k].X) <= items[k].Wd / 2 && items[k].Kind != Kind.Sep) { hot = k; break; }
        if (drag != null && dragOut) { labelText = "Eliminar"; labelAt = a - grab; labelC = Depth + T * .55f; }
        else if (hot >= 0 && menu == null) { var i = items[hot]; labelText = i.Name; labelAt = i.X; labelC = TileN(i) + (1 - Margin) * T * i.Scale; }
    }
    int SepAt() { float a = Along; for (int k = 0; k < items.Count; k++) if (items[k].Kind == Kind.Sep && Math.Abs(a - items[k].X) <= Math.Max(items[k].Wd / 2, 6 * S)) return k; return -1; }

    /// <summary>¿Hay alguna ventana encima de la zona del dock en esta pantalla?</summary>
    void Cover()
    {
        bool c = false; float hb = T * 1.17f;
        var (x, y, w, h) = Box(barL, 0, barR - barL, inset + Gap + hb);
        foreach (var win in zwins)
        {
            if (!Native.IsWindowVisible(win.H) || Native.IsIconic(win.H)) continue;
            if (Native.DwmGetWindowAttribute(win.H, 9, out RECT q, 16) != 0) continue;      // límites visibles, sin el borde invisible
            if (q.R > ox + x && q.L < ox + x + w && q.B > oy + y && q.T < oy + y + h) { c = true; break; }
        }
        if (c != covered) { covered = c; dirty = true; }
    }

    void PlaceInput()
    {
        float l, t, w, h, len = barR - barL;
        if (menu != null && !menuClosing) (l, t, w, h) = (0, 0, W, H);
        else if (hideT > .5f && !hovered) (l, t, w, h) = Box(barL, 0, len, 2);
        else if (hovered || drag != null)
        {
            float ext = T * 2.2f, a0 = Math.Max(0, Len / 2 - len / 2 - ext), a1 = Math.Min(Len, Len / 2 + len / 2 + ext);
            float far = cfg.Magnify ? inset + Gap + Math.Max(cfg.MagnifiedSize * S, T) * 1.1f + T * .2f : inset + Gap + T * 1.17f;
            (l, t, w, h) = Box(a0, inset, a1 - a0, far - inset);
        }
        else (l, t, w, h) = Box(barL, inset, len, Math.Max(2, barF - inset));
        int il = Math.Max(0, (int)l), it = Math.Max(0, (int)t);
        var q = new RECT { L = ox + il, T = oy + it, R = ox + Math.Min(W, (int)MathF.Ceiling(l + w)), B = oy + Math.Min(H, (int)MathF.Ceiling(t + h)) };
        if (q.L == inRect.L && q.T == inRect.T && q.R == inRect.R && q.B == inRect.B) return;
        inRect = q; Native.SetWindowPos(inp, -1, q.L, q.T, q.W, q.H, 0x10 | 0x200);
    }

    // =============================================================== dibujo
    void Render()
    {
        r.Begin();
        float hb = barF - barN; var (bx, by, bw, bh) = Box(barL, barN, barR - barL, hb);
        var bar = Pane(bx, by, bw, bh, hb * .36f);
        bar.Tint = BarTint; bar.Blur = cfg.Tinted ? .97f : .80f; bar.Bezel = T * .30f; bar.Refraction = T * .62f; bar.Saturation = 1.45f; bar.Specular = dark ? .75f : .95f;
        r.DrawGlass(bar);

        foreach (var i in items)
        {
            if (i.Kind == Kind.Sep)
            {
                float h = T * .74f, w = MathF.Max(1, MathF.Round(S)); var (x, y, sw, sh) = Box(MathF.Round(i.X - w / 2), barN + (hb - h) / 2, w, h);
                r.DrawSolid(x, y, sw, sh, w / 2, new(0, 0, 0, .34f * i.Appear), true, BarTint);
            }
            else if (i.Dot > 0 && cfg.Indicators)
            {
                int n = Math.Clamp(i.Wins.Count, 1, 4); float d = 4.2f * S, step = 6.6f * S;      // un punto por ventana (hasta 4)
                for (int k = 0; k < n; k++)
                {
                    var (x, y, sw, sh) = Box(i.X + i.Shift + (k - (n - 1) / 2f) * step - d / 2, barN + T * .085f - d / 2, d, d);
                    r.DrawSolid(x, y, sw, sh, d / 2, new(0, 0, 0, .85f * i.Dot * i.Appear), true, BarTint);
                }
            }
        }
        foreach (var i in items) if (i.Kind != Kind.Sep && i != drag) DrawIcon(i);
        foreach (var p in poofs) { float k = (float)((now - p.Start) / .28), z = p.Size * (1 + .45f * k), a = (1 - k) * (1 - k); r.DrawImage(p.T, p.X - z / 2, p.Y - z / 2, z, z, new(a, a, a, a)); }
        if (drag != null) { float z = T * 1.08f; var (x, y, w, h) = Box(Along - grab - z / 2, Depth - z / 2, z, z); r.DrawImage(drag.Icon, x, y, w, h, new(1, 1, 1, 1)); }

        if (labelA > .01f && labelText != null) DrawLabel();
        if (menu != null) DrawMenu();
    }
    void DrawIcon(DockItem i)
    {
        float full = T * i.Scale, z = full * (.35f + .65f * i.Appear), a = i.Appear, k = (1 - .42f * i.Press) * a; var t = i.Kind == Kind.Trash && trashFull ? i.IconAlt : i.Icon;
        var (x, y, w, h) = Box(i.X + i.Shift - z / 2, TileN(i) + (full - z) / 2, z, z);
        r.DrawImage(t, x, y, w, h, new(k, k, k, a));
    }
    void DrawLabel()
    {
        var t = Txt(labelText, 13.5f * S); float h = 28 * S, w = t.W + 22 * S, tip = labelC + 3 * S, x, y;
        if (pos == 0) { x = Math.Clamp(labelAt - w / 2, 4 * S, Math.Max(4 * S, W - w - 4 * S)); y = H - tip - 7 * S - h; }
        else { x = pos == 1 ? tip + 7 * S : W - tip - 7 * S - w; y = Math.Clamp(labelAt - h / 2, 4 * S, H - h - 4 * S); }
        var g = Pane(x, y, w, h, 10 * S); g.ShadowRadius = 9 * S; g.ShadowAlpha *= .8f; g.Bezel = 9 * S; g.Refraction = 14 * S; g.Opacity = labelA; g.ArrowW = 7 * S; g.ArrowDir = pos;
        (g.ArrowX, g.ArrowY) = pos switch { 0 => (labelAt, H - tip), 1 => (tip, labelAt), _ => (W - tip, labelAt) };
        r.DrawGlass(g); r.DrawImage(t, MathF.Round(x + (w - t.W) / 2), MathF.Round(y + (h - t.H) / 2), t.W, t.H, Ink(labelA * .95f));
    }
}
