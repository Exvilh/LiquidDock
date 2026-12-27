using System.Numerics;
using System.Runtime.InteropServices;

namespace LiquidDock;

[StructLayout(LayoutKind.Sequential, Pack = 1)]
struct THUMBPROPS { public uint flags; public RECT dest, src; public byte opacity; public int visible, clientOnly; }

/// <summary>Panel con una miniatura en vivo por ventana, para apps que tienen varias abiertas.</summary>
sealed partial class Dock
{
    [DllImport("dwmapi")] static extern int DwmRegisterThumbnail(nint dst, nint src, out nint thumb);
    [DllImport("dwmapi")] static extern int DwmUnregisterThumbnail(nint thumb);
    [DllImport("dwmapi")] static extern int DwmUpdateThumbnailProperties(nint thumb, ref THUMBPROPS p);
    [DllImport("dwmapi")] static extern int DwmQueryThumbnailSourceSize(nint thumb, out POINT size);

    sealed class Card { public WinInfo Win; public nint Thumb; public float X, Y; public string Title; public RECT Dest; public int Opacity = -1; }
    List<Card> cards; float cardW, cardH, cardHead; nint host; bool overClose;

    /// <summary>Las miniaturas las pinta Windows en una ventana propia, justo encima de la del dock.</summary>
    void CreateHost()
    {
        host = Native.CreateWindowExW(0x00200000 | 0x08000000 | 0x80 | 0x8 | 0x80000 | 0x20, "LiquidDock", "LiquidDock miniaturas", 0x80000000, ox, oy, W, H, 0, 0, Native.GetModuleHandleW(null), 0);
        Native.SetLayeredWindowAttributes(host, 0, 255, 2);
        if (!opt.Sim) Native.SetWindowDisplayAffinity(host, 0x11);
    }

    void OpenPreviews(DockItem it, bool refresh = false)
    {
        ClearPreviews();
        var wins = it.Wins.OrderBy(w => w.H).Take(12).ToList(); int n = wins.Count; bool row = pos == 0;     // orden fijo: no bailan al cambiar de ventana
        float pad = 10 * S, gap = 6 * S; cardHead = 28 * S;
        if (row) { cardW = Math.Min(236 * S, (W - 16 * S - 2 * pad - gap * (n - 1)) / n); cardH = cardHead + (cardW - 12 * S) * .60f + 6 * S; }
        else { cardH = Math.Min(cardHead + 6 * S + 134 * S, (H - 16 * S - 2 * pad - gap * (n - 1)) / n); cardW = 236 * S; }
        menuW = 2 * pad + (row ? n * cardW + (n - 1) * gap : cardW); menuH = 2 * pad + (row ? cardH : n * cardH + (n - 1) * gap);
        menu = wins.Select(w => new Row { Text = w.Title, Act = () => Apps.Activate(w.H) }).ToList(); menuItem = it; menuClosing = false; menuHot = -1; labelA = 0; if (!refresh) menuA = 0;
        PlaceMenu(it.X);
        cards = new();
        for (int k = 0; k < n; k++)
        {
            var c = new Card { Win = wins[k], X = menuX + pad + (row ? k * (cardW + gap) : 0), Y = menuY + pad + (row ? 0 : k * (cardH + gap)) };
            c.Title = Fit(wins[k].Title, cardW - 44 * S);
            if (DwmRegisterThumbnail(host, wins[k].H, out c.Thumb) != 0) c.Thumb = 0;
            cards.Add(c);
        }
        Native.SetWindowPos(host, -1, 0, 0, 0, 0, 0x53);
        dirty = true;
    }
    void ClearPreviews()
    {
        if (cards == null) return;
        foreach (var c in cards) if (c.Thumb != 0) DwmUnregisterThumbnail(c.Thumb);
        cards = null; Native.ShowWindow(host, 0);
    }
    /// <summary>Si se abre o cierra una ventana con el panel a la vista, éste se rehace.</summary>
    void SyncPreviews()
    {
        if (cards == null || menuClosing) return;
        if (menuItem.Wins.Count == 0) { CloseMenu(); return; }
        if (!menuItem.Wins.Take(12).Select(w => w.H).Order().SequenceEqual(cards.Select(c => c.Win.H).Order())) OpenPreviews(menuItem, true);
    }

    string Fit(string s, float max)
    {
        if (Txt(s.Length > 60 ? s = s[..60] + "…" : s, 12.5f * S).W <= max) return s;
        int lo = 1, hi = s.Length; while (lo < hi) { int m = (lo + hi + 1) / 2; if (Icons.Text(s[..m].TrimEnd() + "…", 12.5f * S, false).w <= max) lo = m; else hi = m - 1; }
        return s[..lo].TrimEnd() + "…";
    }

    int CardHit()
    {
        overClose = false;
        for (int k = 0; k < cards.Count; k++)
        {
            var c = cards[k]; if (mx < c.X || mx >= c.X + cardW || my < c.Y || my >= c.Y + cardH) continue;
            overClose = my < c.Y + cardHead && mx > c.X + cardW - 30 * S; return k;
        }
        return -1;
    }
    /// <summary>Devuelve true si el clic era para cerrar una ventana (el panel sigue abierto).</summary>
    bool ClickClose(int k)
    {
        if (cards == null || !overClose) return false;
        Native.PostMessageW(cards[k].Win.H, 0x10, 0, 0); return true;
    }

    void DrawCards(float a, float dy)
    {
        for (int k = 0; k < cards.Count; k++)
        {
            var c = cards[k]; float x = c.X, y = c.Y + dy; bool on = k == menuHot;
            if (on) r.DrawSolid(x, y, cardW, cardH, 9 * S, dark ? new Vector4(.16f, .16f, .16f, .16f) * a : new Vector4(0, 0, 0, .10f) * a);
            var t = Txt(c.Title, 12.5f * S); r.DrawImage(t, MathF.Round(x + 8 * S), MathF.Round(y + (cardHead - t.H) / 2), t.W, t.H, Ink(.94f * a));
            if (on)
            {
                float d = 18 * S, bx = x + cardW - d - 6 * S, by = y + (cardHead - d) / 2; r.DrawSolid(bx, by, d, d, d / 2, overClose ? new Vector4(1, .27f, .23f, 1) * a : Ink(.18f * a));
                var q = Txt("×", 15 * S); r.DrawImage(q, MathF.Round(bx + (d - q.W) / 2), MathF.Round(by + (d - q.H) / 2), q.W, q.H, overClose ? new Vector4(a, a, a, a) : Ink(.9f * a));
            }
            // Zona de la miniatura, respetando la proporción de la ventana
            float ax = x + 6 * S, ay = y + cardHead, aw = cardW - 12 * S, ah = cardH - cardHead - 6 * S;
            POINT z = default; bool ok = c.Thumb != 0 && DwmQueryThumbnailSourceSize(c.Thumb, out z) == 0 && z.X > 0 && z.Y > 0 && z.Y > 60;
            if (!ok) { float i = Math.Min(aw, ah) * .62f; r.DrawImage(menuItem?.Icon, ax + (aw - i) / 2, ay + (ah - i) / 2, i, i, new(a, a, a, a)); continue; }
            float f = Math.Min(aw / z.X, ah / z.Y), w = z.X * f, h = z.Y * f, tx = ax + (aw - w) / 2, ty = ay + (ah - h) / 2;
            var dest = new RECT { L = (int)MathF.Round(tx), T = (int)MathF.Round(ty), R = (int)MathF.Round(tx + w), B = (int)MathF.Round(ty + h) }; int op = (int)(255 * a);
            if (op == c.Opacity && dest.L == c.Dest.L && dest.T == c.Dest.T && dest.R == c.Dest.R && dest.B == c.Dest.B) continue;
            var p = new THUMBPROPS { flags = 0x1 | 0x4 | 0x8, dest = dest, opacity = (byte)op, visible = 1 };
            DwmUpdateThumbnailProperties(c.Thumb, ref p); c.Dest = dest; c.Opacity = op;
        }
    }
}
