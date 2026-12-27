using System.Numerics;
using System.Runtime.InteropServices;
using Vortice.D3DCompiler;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DirectComposition;
using Vortice.DXGI;
using Vortice.Mathematics;
using D3D11MapFlags = Vortice.Direct3D11.MapFlags;

namespace LiquidDock;

[StructLayout(LayoutKind.Sequential)]
struct ItemCB { public Vector4 View, Rect, Color, Shape, P1, P2, Tint, P3; }

sealed class Tex : IDisposable
{
    public ID3D11Texture2D T; public ID3D11ShaderResourceView Srv; public int W, H;
    public void Dispose() { Srv?.Dispose(); T?.Dispose(); Srv = null; T = null; }
}

struct Glass
{
    public float X, Y, W, H, Radius, Bezel, Refraction, Blur, ShadowRadius, ShadowAlpha, Saturation, Specular, Opacity;
    public Vector4 Tint;
    public float ArrowX, ArrowY, ArrowW; public int ArrowDir;   // 0 abajo, 1 izquierda, 2 derecha
}

/// <summary>Direct3D 11 + DirectComposition + captura en vivo de lo que hay detrás del dock.</summary>
sealed class Renderer : IDisposable
{
    public int W, H; public float Scale = 1;
    public readonly EventWaitHandle Wake = new(false, EventResetMode.AutoReset);
    public volatile bool BackdropDirty;
    public bool HasBackdrop => hasBackdrop;
    public long CapturedFrames, WokenFrames;
    public volatile bool Eco, Busy;                    // modo ahorro / el dock ya se está redibujando solo
    public bool Weak { get; private set; }             // gráfica integrada o por software
    public bool Software { get; private set; }
    public int Hz { get; private set; } = 60;
    public static bool ForceSoftware;                  // diagnóstico: simula un equipo sin gráfica
    public bool FullBackdrop;                          // diagnóstico: mantener el fondo completo

    ID3D11Device dev; ID3D11DeviceContext ctx; IDXGIFactory2 factory; IDXGIOutput1 output;
    IDXGISwapChain1 swap; IDXGISwapChain2 swap2; ID3D11RenderTargetView rtv; nint waitable;
    IDCompositionDevice dcomp; IDCompositionTarget target; IDCompositionVisual visual;
    ID3D11VertexShader vs; ID3D11PixelShader psGlass, psLite, psImage, psSolid, psAdaptive, psBlurH, psBlurV;
    ID3D11Buffer cb; ID3D11SamplerState smpClamp, smpIcon; ID3D11BlendState blend, noBlend; ID3D11RasterizerState raster;
    ID3D11Device capDev; ID3D11DeviceContext capCtx; ID3D11Texture2D capTex, sharedTex; IDXGIKeyedMutex capMutex, sharedMutex;   // captura en un dispositivo aparte
    Tex backdrop, blurA, blurB; ID3D11RenderTargetView blurARtv, blurBRtv;

    Thread capThread; volatile bool capRun, capPaused, hasBackdrop, gotFrame; volatile bool forceCopy;
    readonly ManualResetEventSlim capResume = new(true);
    int originX, originY;
    volatile int actL, actT, actR, actB;

    public void Attach(nint hwnd, nint monitor, int w, int h, int offX, int offY, float scale)
    {
        W = w; H = h; Scale = scale; originX = offX; originY = offY;
        factory = DXGI.CreateDXGIFactory1<IDXGIFactory2>();
        IDXGIAdapter1 chosen = null;
        for (uint a = 0; chosen == null && factory.EnumAdapters1(a, out var ad).Success; a++)
        {
            for (uint o = 0; ad.EnumOutputs(o, out var op).Success; o++)
            {
                if (op.Description.Monitor == monitor) { output = op.QueryInterface<IDXGIOutput1>(); chosen = ad; op.Dispose(); break; }
                op.Dispose();
            }
            if (chosen == null) ad.Dispose();
        }
        var levels = new[] { FeatureLevel.Level_11_0, FeatureLevel.Level_10_1, FeatureLevel.Level_10_0 };     // también gráficas de hace más de 15 años
        Weak = chosen == null || (ulong)chosen.Description1.DedicatedVideoMemory < 1UL << 30;
        if (output != null) { nint dc = Native.CreateDCW("DISPLAY", output.Description.DeviceName, null, 0); if (dc != 0) { int hz = Native.GetDeviceCaps(dc, 116); if (hz > 1) Hz = hz; Native.DeleteDC(dc); } }
        if (ForceSoftware || D3D11.D3D11CreateDevice(chosen, chosen != null ? DriverType.Unknown : DriverType.Hardware, DeviceCreationFlags.BgraSupport, levels, out dev, out ctx).Failure)
        {
            D3D11.D3D11CreateDevice((IDXGIAdapter)null, DriverType.Warp, DeviceCreationFlags.BgraSupport, levels, out dev, out ctx).CheckError();   // sin gráfica: por software
            Weak = Software = true; output?.Dispose(); output = null;
        }
        if (output != null)
        {
            // AcquireNextFrame bloquea su dispositivo mientras espera: por eso no puede ser el mismo que dibuja
            D3D11.D3D11CreateDevice(chosen, DriverType.Unknown, DeviceCreationFlags.BgraSupport, levels, out capDev, out capCtx).CheckError();
            capTex = capDev.CreateTexture2D(new Texture2DDescription(Format.B8G8R8A8_UNorm, (uint)w, (uint)h, 1, 1, BindFlags.ShaderResource | BindFlags.RenderTarget, miscFlags: ResourceOptionFlags.SharedKeyedMutex));
            capMutex = capTex.QueryInterface<IDXGIKeyedMutex>();
            using (var res = capTex.QueryInterface<IDXGIResource>()) sharedTex = dev.OpenSharedResource<ID3D11Texture2D>(res.SharedHandle);
            sharedMutex = sharedTex.QueryInterface<IDXGIKeyedMutex>();
        }
        chosen?.Dispose();

        var desc = new SwapChainDescription1((uint)w, (uint)h, Format.B8G8R8A8_UNorm, false, Usage.RenderTargetOutput, 2,
            Scaling.Stretch, SwapEffect.FlipSequential, Vortice.DXGI.AlphaMode.Premultiplied, SwapChainFlags.FrameLatencyWaitableObject);
        swap = factory.CreateSwapChainForComposition(dev, desc);
        swap2 = swap.QueryInterface<IDXGISwapChain2>();
        swap2.MaximumFrameLatency = 1;
        waitable = swap2.FrameLatencyWaitableObject;
        using (var bb = swap.GetBuffer<ID3D11Texture2D>(0)) rtv = dev.CreateRenderTargetView(bb);

        using (var dxgi = dev.QueryInterface<IDXGIDevice>()) dcomp = DComp.DCompositionCreateDevice<IDCompositionDevice>(dxgi);
        dcomp.CreateTargetForHwnd(hwnd, true, out target).CheckError();
        dcomp.CreateVisual(out visual).CheckError();
        visual.SetContent(swap); target.SetRoot(visual); dcomp.Commit();

        string src; using (var st = typeof(Renderer).Assembly.GetManifestResourceStream("Shaders.hlsl")) using (var rd = new StreamReader(st)) src = rd.ReadToEnd();
        string model = dev.FeatureLevel >= FeatureLevel.Level_11_0 ? "5_0" : dev.FeatureLevel == FeatureLevel.Level_10_1 ? "4_1" : "4_0";
        ID3D11PixelShader PS(string n) => dev.CreatePixelShader(Bytecode(src, n, "ps_" + model));
        vs = dev.CreateVertexShader(Bytecode(src, "VSQuad", "vs_" + model));
        psGlass = PS("PSGlass"); psLite = PS("PSGlassLite"); psImage = PS("PSImage"); psSolid = PS("PSSolid"); psAdaptive = PS("PSAdaptive"); psBlurH = PS("PSBlurH"); psBlurV = PS("PSBlurV");

        cb = dev.CreateBuffer((uint)Marshal.SizeOf<ItemCB>(), BindFlags.ConstantBuffer, ResourceUsage.Dynamic, CpuAccessFlags.Write);
        smpClamp = dev.CreateSamplerState(SamplerDescription.LinearClamp);
        var ic = SamplerDescription.LinearClamp; ic.MipLODBias = -0.6f;
        smpIcon = dev.CreateSamplerState(ic);
        blend = dev.CreateBlendState(new BlendDescription(Blend.One, Blend.InverseSourceAlpha));
        noBlend = dev.CreateBlendState(BlendDescription.Opaque);
        raster = dev.CreateRasterizerState(RasterizerDescription.CullNone);

        backdrop = MakeRT(w, h); blurA = MakeRT((w + 1) / 2, (h + 1) / 2); blurB = MakeRT((w + 1) / 2, (h + 1) / 2);
        blurARtv = dev.CreateRenderTargetView(blurA.T); blurBRtv = dev.CreateRenderTargetView(blurB.T);
        hasBackdrop = false;
        if (output != null)
        {
            capRun = true;
            capThread = new Thread(CaptureLoop) { IsBackground = true, Name = "captura", Priority = ThreadPriority.AboveNormal };
            capThread.Start();
        }
    }

    static readonly Dictionary<string, byte[]> bytecode = new();
    /// <summary>Compila una sola vez: comparte entre pantallas y guarda en disco para arrancar rápido.</summary>
    static byte[] Bytecode(string src, string entry, string profile)
    {
        lock (bytecode)
        {
            string key = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(entry + profile + src)))[..24];
            if (bytecode.TryGetValue(key, out var b)) return b;
            string dir = Path.Combine(Config.Dir, "cache"), file = Path.Combine(dir, key + ".cso");
            try { if (File.Exists(file)) { b = File.ReadAllBytes(file); if (b.Length > 32 && b[0] == 'D' && b[1] == 'X' && b[2] == 'B' && b[3] == 'C' && BitConverter.ToInt32(b, 24) == b.Length) return bytecode[key] = b; } } catch { }
            b = Compiler.Compile(src, entry, "Shaders.hlsl", profile, ShaderFlags.OptimizationLevel3).ToArray();
            try { Directory.CreateDirectory(dir); File.WriteAllBytes(file, b); } catch { }
            return bytecode[key] = b;
        }
    }

    Tex MakeRT(int w, int h)
    {
        var t = dev.CreateTexture2D(new Texture2DDescription(Format.B8G8R8A8_UNorm, (uint)w, (uint)h, 1, 1, BindFlags.ShaderResource | BindFlags.RenderTarget));
        return new Tex { T = t, Srv = dev.CreateShaderResourceView(t), W = w, H = h };
    }

    // ------------------------------------------------------------ captura
    /// <summary>IDXGIKeyedMutex::AcquireSync directo: el envoltorio no distingue WAIT_TIMEOUT de S_OK.</summary>
    static unsafe bool Lock(IDXGIKeyedMutex m, uint ms) => ((delegate* unmanaged[Stdcall]<nint, ulong, uint, int>)(*(void***)m.NativePointer)[8])(m.NativePointer, 0, ms) == 0;
    public void SetActiveRegion(float l, float t, float r, float b) { actL = (int)l; actT = (int)t; actR = (int)r; actB = (int)b; }
    public void PauseCapture(bool p) { if (capPaused == p) return; capPaused = p; if (p) capResume.Reset(); else capResume.Set(); }

    unsafe void CaptureLoop()
    {
        IDXGIOutputDuplication dup = null;
        var rects = new Vortice.RawRect[256]; var moves = new OutduplMoveRect[64];
        while (capRun)
        {
            if (capPaused) { dup?.Dispose(); dup = null; capResume.Wait(500); continue; }
            try
            {
                if (dup == null) { dup = output.DuplicateOutput(capDev); forceCopy = true; }
                var hr = dup.AcquireNextFrame(250, out var info, out var res);
                if (hr == Vortice.DXGI.ResultCode.WaitTimeout) continue;
                hr.CheckError();
                using (res)
                {
                    if (info.LastPresentTime != 0 || forceCopy)
                    {
                        bool inWindow = true, inActive = true;
                        if (!forceCopy && info.TotalMetadataBufferSize > 0)
                        {
                            inWindow = inActive = false;
                            bool ok = dup.GetFrameMoveRects((uint)(moves.Length * sizeof(OutduplMoveRect)), moves, out var mb).Success;
                            for (int i = 0; ok && i < mb / sizeof(OutduplMoveRect); i++) { var m = moves[i].DestinationRect; Test(m.Left, m.Top, m.Right, m.Bottom, ref inWindow, ref inActive); }
                            if (ok) ok = dup.GetFrameDirtyRects((uint)(rects.Length * sizeof(Vortice.RawRect)), rects, out var db).Success && Each(rects, (int)(db / sizeof(Vortice.RawRect)), ref inWindow, ref inActive);
                            if (!ok) inWindow = inActive = true;
                        }
                        if (inWindow)
                        {
                            using var tex = res.QueryInterface<ID3D11Texture2D>();
                            if (Lock(capMutex, 100))
                            {
                                capCtx.CopySubresourceRegion(capTex, 0, 0, 0, 0, tex, 0, new Box(originX, originY, 0, originX + W, originY + H, 1));
                                capMutex.ReleaseSync(0); capCtx.Flush(); forceCopy = false; gotFrame = true; BackdropDirty = true; CapturedFrames++;
                            }
                            if (!Busy && inActive && Changed(tex)) { WokenFrames++; Wake.Set(); }     // si ya se está animando no hace falta comparar
                        }
                    }
                }
                dup.ReleaseFrame();
                Thread.Sleep(Eco ? 60 : Busy ? 14 : 5);     // Windows acumula los cambios intermedios
            }
            catch (Exception)   // cambio de modo, UAC, juego en exclusiva...: se reintenta
            {
                dup?.Dispose(); dup = null;
                if (capRun) Thread.Sleep(400);
            }
        }
        dup?.Dispose();
    }
    // Windows marca toda la ventana del dock como "modificada" cada vez que éste dibuja, aunque esté excluida de la captura.
    // Para no realimentarse se comparan los píxeles reales que hay detrás de la zona visible.
    ID3D11Texture2D cmpTex; int cmpW, cmpH, cmpX, cmpY; byte[] cmpBuf;
    unsafe bool Changed(ID3D11Texture2D desktop)
    {
        int x = Math.Clamp(actL, 0, W), y = Math.Clamp(actT, 0, H), w = Math.Clamp(actR, 0, W) - x, h = Math.Clamp(actB, 0, H) - y;
        if (w <= 0 || h <= 0) return true;
        bool moved = x != cmpX || y != cmpY || w != cmpW || h != cmpH;
        if (cmpTex == null || w != cmpW || h != cmpH)
        {
            cmpTex?.Dispose(); cmpBuf = new byte[w * h * 4];
            cmpTex = capDev.CreateTexture2D(new Texture2DDescription(Format.B8G8R8A8_UNorm, (uint)w, (uint)h, 1, 1, BindFlags.None, ResourceUsage.Staging, CpuAccessFlags.Read));
        }
        cmpX = x; cmpY = y; cmpW = w; cmpH = h;
        capCtx.CopySubresourceRegion(cmpTex, 0, 0, 0, 0, desktop, 0, new Box(originX + x, originY + y, 0, originX + x + w, originY + y + h, 1));
        var m = capCtx.Map(cmpTex, 0, MapMode.Read, D3D11MapFlags.None); bool diff = false;
        for (int r = 0; r < h; r += Eco ? 2 : 1)
        {
            var now = new ReadOnlySpan<byte>((byte*)m.DataPointer + r * (long)m.RowPitch, w * 4); var old = cmpBuf.AsSpan(r * w * 4, w * 4);
            if (!now.SequenceEqual(old)) { diff = true; now.CopyTo(old); }
        }
        capCtx.Unmap(cmpTex, 0);
        return diff || moved;
    }
    bool Each(Vortice.RawRect[] r, int n, ref bool w, ref bool a) { for (int i = 0; i < n; i++) Test(r[i].Left, r[i].Top, r[i].Right, r[i].Bottom, ref w, ref a); return true; }
    void Test(int l, int t, int r, int b, ref bool w, ref bool a)
    {
        l -= originX; r -= originX; t -= originY; b -= originY;
        if (r > 0 && b > 0 && l < W && t < H) w = true;
        if (r > actL && b > actT && l < actR && t < actB) a = true;
    }

    // ------------------------------------------------------------ dibujo
    unsafe void Set(ItemCB v)
    {
        var m = ctx.Map(cb, MapMode.WriteDiscard); *(ItemCB*)m.DataPointer = v; ctx.Unmap(cb);
    }
    void Quad(ItemCB v, ID3D11PixelShader ps)
    {
        if (track) { bl = Math.Min(bl, v.Rect.X); bt = Math.Min(bt, v.Rect.Y); br = Math.Max(br, v.Rect.X + v.Rect.Z); bb = Math.Max(bb, v.Rect.Y + v.Rect.W); }
        Set(v); ctx.PSSetShader(ps); ctx.Draw(4, 0); }
    Vector4 View => new(W, H, hasBackdrop ? 1 : 0, Scale);

    public void Begin()
    {
        if (waitable != 0) Native.WaitForSingleObject(waitable, 60);
        ctx.IASetInputLayout(null); ctx.IASetPrimitiveTopology(PrimitiveTopology.TriangleStrip);
        ctx.VSSetShader(vs); ctx.RSSetState(raster);
        ctx.VSSetConstantBuffer(0, cb); ctx.PSSetConstantBuffer(0, cb);
        ctx.PSSetSampler(0, smpClamp);
        if (BackdropDirty)
        {
            BackdropDirty = false; ready = false;
        }
        (pl, pt, pr, pb) = (wl, wt, wr, wb); wl = wt = bl = bt = 1e9f; wr = wb = br = bb = -1e9f; track = true;
        ctx.OMSetRenderTargets(rtv); ctx.RSSetViewport(0, 0, W, H);
        ctx.ClearRenderTargetView(rtv, new Color4(0, 0, 0, 0));
        ctx.OMSetBlendState(blend);
        ctx.PSSetShaderResource(1, blurB.Srv);
    }

    public void DrawGlass(in Glass g)
    {
        Backdrop(g.X, g.Y, g.X + g.W, g.Y + g.H);
        float m = g.ShadowRadius * 2 + 2 + g.ArrowW * 1.5f;
        ctx.PSSetSampler(0, smpClamp); ctx.PSSetShaderResource(0, backdrop.Srv);
        Quad(new ItemCB
        {
            View = View, Rect = new(g.X - m, g.Y - m, g.W + 2 * m, g.H + 2 * m), Color = new(g.ArrowDir, 0, 0, 0),
            Shape = new(g.X + g.W / 2, g.Y + g.H / 2, g.W / 2, g.H / 2),
            P1 = new(g.Radius, g.Bezel, g.Refraction, g.Blur), P2 = new(g.ShadowRadius, g.ShadowAlpha, g.Saturation, g.Specular),
            Tint = g.Tint, P3 = new(g.ArrowX, g.ArrowY, g.ArrowW, g.Opacity)
        }, Eco ? psLite : psGlass);
    }
    public void DrawImage(Tex t, float x, float y, float w, float h, Vector4 color)
    {
        if (t?.Srv == null) return;
        ctx.PSSetSampler(0, smpIcon); ctx.PSSetShaderResource(0, t.Srv);
        Quad(new ItemCB { View = View, Rect = new(x, y, w, h), Color = color }, psImage);
    }
    public void DrawSolid(float x, float y, float w, float h, float radius, Vector4 color, bool adaptive = false, Vector4 tint = default)
    {
        ctx.PSSetSampler(0, smpClamp);
        Quad(new ItemCB { View = View, Rect = new(x - 1, y - 1, w + 2, h + 2), Color = color, Shape = new(x + w / 2, y + h / 2, w / 2, h / 2), P1 = new(radius, 0, 0, 0), Tint = tint }, adaptive ? psAdaptive : psSolid);
    }
    // Límites de lo dibujado: Windows solo recompone la parte que cambia, no toda la ventana
    readonly System.Diagnostics.Stopwatch pace = System.Diagnostics.Stopwatch.StartNew();
    bool track, presented; float bl, bt, br, bb; Vortice.RawRect lastBounds;
    public bool End()
    {
        if (Software) { double ms = pace.Elapsed.TotalMilliseconds; if (ms < 28) Thread.Sleep((int)(28 - ms)); pace.Restart(); }      // sin gráfica dibuja la CPU: ~30 fps
        int interval = Eco && !Software ? Math.Clamp((int)MathF.Round(Hz / 60f), 1, 4) : 1;      // ahorro: como mucho ~60 fps
        var now = br > bl ? new Vortice.RawRect(Math.Clamp((int)bl - 1, 0, W - 1), Math.Clamp((int)bt - 1, 0, H - 1), Math.Clamp((int)br + 2, 1, W), Math.Clamp((int)bb + 2, 1, H)) : new Vortice.RawRect(0, 0, 1, 1);
        track = false;
        if (!presented) { presented = true; lastBounds = now; return swap.Present((uint)interval, PresentFlags.None).Success; }
        var u = new Vortice.RawRect(Math.Min(now.Left, lastBounds.Left), Math.Min(now.Top, lastBounds.Top), Math.Max(now.Right, lastBounds.Right), Math.Max(now.Bottom, lastBounds.Bottom)); lastBounds = now;
        dirtyRect[0] = u; return swap.Present1((uint)interval, PresentFlags.None, new PresentParameters { DirtyRectangles = dirtyRect }).Success;
    }
    readonly Vortice.RawRect[] dirtyRect = new Vortice.RawRect[1];

    // El fondo se copia y desenfoca bajo demanda y solo donde hay vidrio
    bool ready; int zl, zt, zr, zb; float wl, wt, wr, wb, pl, pt, pr, pb;
    void Backdrop(float l, float t, float r, float b)
    {
        float m = 44 * Scale; l = Math.Max(0, l - m); t = Math.Max(0, t - m); r = Math.Min(W, r + m); b = Math.Min(H, b + m);
        wl = Math.Min(wl, l); wt = Math.Min(wt, t); wr = Math.Max(wr, r); wb = Math.Max(wb, b);
        if (ready && l >= zl - 1 && t >= zt - 1 && r <= zr + 1 && b <= zb + 1) return;
        if (ready) { l = Math.Min(l, zl); t = Math.Min(t, zt); r = Math.Max(r, zr); b = Math.Max(b, zb); }
        else if (pr > pl) { l = Math.Min(l, pl); t = Math.Min(t, pt); r = Math.Max(r, pr); b = Math.Max(b, pb); }      // lo que usó el fotograma anterior
        if (FullBackdrop) { l = t = 0; r = W; b = H; }
        zl = (int)l & ~1; zt = (int)t & ~1; zr = Math.Min(W, ((int)r + 2) & ~1); zb = Math.Min(H, ((int)b + 2) & ~1); ready = true;
        if (zr <= zl || zb <= zt) return;
        if (!fixedBackdrop && sharedMutex != null && Lock(sharedMutex, 8)) { ctx.CopySubresourceRegion(backdrop.T, 0, (uint)zl, (uint)zt, 0, sharedTex, 0, new Box(zl, zt, 0, zr, zb, 1)); sharedMutex.ReleaseSync(0); if (gotFrame) hasBackdrop = true; }
        bool tr = track; track = false;
        ctx.OMSetBlendState(noBlend); ctx.PSSetSampler(0, smpClamp); ctx.RSSetViewport(0, 0, blurA.W, blurA.H);
        var v = new ItemCB { View = new(blurA.W, blurA.H, 1, 1), Rect = new(zl / 2, zt / 2, (zr - zl) / 2 + 1, (zb - zt) / 2 + 1) };
        ctx.PSSetShaderResource(1, null); ctx.PSSetShaderResource(0, null);
        ctx.OMSetRenderTargets(blurARtv); ctx.PSSetShaderResource(0, backdrop.Srv); Quad(v, psBlurH);
        ctx.PSSetShaderResource(0, null); ctx.OMSetRenderTargets(blurBRtv); ctx.PSSetShaderResource(0, blurA.Srv); Quad(v, psBlurV);
        ctx.PSSetShaderResource(0, null);
        ctx.OMSetRenderTargets(rtv); ctx.RSSetViewport(0, 0, W, H); ctx.OMSetBlendState(blend); ctx.PSSetShaderResource(1, blurB.Srv); track = tr;
    }

    public unsafe Tex CreateTexture(byte[] bgraPremul, int w, int h, bool mips)
    {
        var t = dev.CreateTexture2D(new Texture2DDescription(Format.B8G8R8A8_UNorm, (uint)w, (uint)h, 1, mips ? 0u : 1u,
            BindFlags.ShaderResource | (mips ? BindFlags.RenderTarget : 0), miscFlags: mips ? ResourceOptionFlags.GenerateMips : 0));
        fixed (byte* p = bgraPremul) ctx.UpdateSubresource(t, 0, null, (nint)p, (uint)(w * 4), 0);
        var srv = dev.CreateShaderResourceView(t);
        if (mips) ctx.GenerateMips(srv);
        return new Tex { T = t, Srv = srv, W = w, H = h };
    }

    bool fixedBackdrop;
    /// <summary>Fondo de prueba en lugar del escritorio.</summary>
    public unsafe void SetTestBackdrop(System.Drawing.Bitmap src)
    {
        using var b = new System.Drawing.Bitmap(W, H, System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
        using (var g = System.Drawing.Graphics.FromImage(b)) { float k = W / (float)src.Width; g.DrawImage(src, 0, H - src.Height * k, W, src.Height * k); }
        var px = Icons.Bytes(b); fixed (byte* p = px) ctx.UpdateSubresource(backdrop.T, 0, null, (nint)p, (uint)(W * 4), 0);
        fixedBackdrop = hasBackdrop = BackdropDirty = true;
    }

    /// <summary>Compone el último fotograma sobre el fondo capturado (para diagnóstico: el dock no sale en capturas normales).</summary>
    public unsafe void SaveShot(string path)
    {
        byte[] Read(ID3D11Texture2D src)
        {
            using var st = dev.CreateTexture2D(new Texture2DDescription(Format.B8G8R8A8_UNorm, (uint)W, (uint)H, 1, 1, BindFlags.None, ResourceUsage.Staging, CpuAccessFlags.Read));
            ctx.CopyResource(st, src);
            var m = ctx.Map(st, 0, MapMode.Read, D3D11MapFlags.None);
            var buf = new byte[W * H * 4];
            for (int y = 0; y < H; y++) Marshal.Copy(m.DataPointer + (nint)(y * m.RowPitch), buf, y * W * 4, W * 4);
            ctx.Unmap(st, 0); return buf;
        }
        byte[] b = Read(backdrop.T), f; using (var bb = swap.GetBuffer<ID3D11Texture2D>(0)) f = Read(bb);
        for (int i = 0; i < b.Length; i += 4)
        {
            int ia = 255 - f[i + 3];
            for (int c = 0; c < 3; c++) b[i + c] = (byte)Math.Min(255, f[i + c] + b[i + c] * ia / 255);
            b[i + 3] = 255;
        }
        using var bmp = new System.Drawing.Bitmap(W, H, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        var d = bmp.LockBits(new(0, 0, W, H), System.Drawing.Imaging.ImageLockMode.WriteOnly, bmp.PixelFormat);
        Marshal.Copy(b, 0, d.Scan0, b.Length); bmp.UnlockBits(d);
        bmp.Save(path);
    }

    public void Dispose()
    {
        capRun = false; capResume.Set(); capThread?.Join(2000); capThread = null;
        foreach (IDisposable d in new IDisposable[] { blurARtv, blurBRtv, backdrop, blurA, blurB, sharedMutex, sharedTex, cmpTex, capMutex, capTex, capCtx, capDev, raster, noBlend, blend, smpIcon, smpClamp, cb,
            psBlurV, psBlurH, psAdaptive, psSolid, psImage, psLite, psGlass, vs, visual, target, dcomp, rtv, swap2, swap, output, ctx, dev, factory }) d?.Dispose();
        if (waitable != 0) { Native.CloseHandle(waitable); waitable = 0; }
        output = null;
    }
}
