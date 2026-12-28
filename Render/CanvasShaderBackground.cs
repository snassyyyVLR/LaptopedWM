using System.Numerics;
using System.Runtime.InteropServices;
using LaptopedWM.Core;
using Vortice.DCommon;
using Vortice.Direct2D1;
using DcAlphaMode = Vortice.DCommon.AlphaMode;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Vortice.Mathematics;
using PixelFormat = Vortice.DCommon.PixelFormat;

namespace LaptopedWM.Render;

/// <summary>
/// Renders LaptopedUI's "ink-marble" shader wallpapers (laptoped-rose-quartz /
/// laptoped-midnight-violet, GLSL ES 1.00 ported to HLSL) as the infinite canvas background.
/// The field is a pure function of canvas position and u_time, and the animation is a loop of
/// <see cref="CanvasPhases.Count"/> frames (u_time = 2*PI*phase/Count, 5 s per phase). Each
/// 512x512 canvas chunk is baked once per phase on the GPU and cached as a D2D bitmap; drawing
/// crossfades phase i into phase i+1 with two blits, so there is no per-frame shader cost.
/// Phase i+2 is pre-baked a few chunks per frame during the current phase so the 5 s phase
/// change never stalls. Panning and zooming only blit cached chunks under the camera transform
/// — no repetition as far as you pan. Zoomed-out views bake coarser chunks (LOD) so the cached
/// area stays proportional to the screen instead of the visible world.
/// </summary>
internal sealed class CanvasShaderBackground : IDisposable
{
    public const int ChunkSize = 512;
    // Chunks are baked with a Pad-texel apron on every side and drawn overlapping their
    // neighbours: bilinear filtering then never samples clamped edge texels, so there are no
    // visible seams between chunks.
    private const int Pad = 2;
    private const int TexSize = ChunkSize + Pad * 2;
    // Three phases of the visible chunk set (current, next, pre-baking after-next) are kept:
    // ~20 chunks x 3 phases at 1080p is ~61 MB, so 80 textures is enough headroom for a pan.
    private const int MaxChunks = 80; // ~81 MB of 516x516 BGRA textures at most
    private const int MaxLod = 6;
    // Negative LODs bake supersampled chunks (2^k texels per canvas px) so the shader stays
    // sharp when the canvas is zoomed in past 100%.
    private const int MinLod = -3;
    // Chunks of the upcoming phase baked per EnsureVisible call (spread over the 5 s phase).
    private const int PhasePrefetchBudget = 2;

    private readonly ID3D11Device _device;
    private readonly ID3D11DeviceContext _ctx;
    private readonly ID2D1DeviceContext _d2d;

    private ID3D11VertexShader? _vs;
    private ID3D11Buffer? _cbuf;
    private ID3D11RasterizerState? _raster;
    private readonly Dictionary<string, ID3D11PixelShader> _pixelShaders = new(StringComparer.OrdinalIgnoreCase);

    private sealed class Chunk
    {
        public required ID3D11Texture2D Texture;
        public required ID2D1Bitmap Bitmap;
        public required float WorldSize;
        public long LastUsed;
    }

    private readonly Dictionary<(int Lod, int X, int Y, int Phase), Chunk> _chunks = new();
    private readonly HashSet<(int Lod, int X, int Y, int Phase)> _visible = new();
    private string _palette = "";
    private bool _broken;

    public CanvasShaderBackground(ID3D11Device device, ID3D11DeviceContext ctx, ID2D1DeviceContext d2d)
    {
        _device = device;
        _ctx = ctx;
        _d2d = d2d;
    }

    public bool Broken => _broken;
    public int ChunkCount => _chunks.Count;
    public long BakeCount => _bakes;
    private long _bakes;

    [StructLayout(LayoutKind.Sequential)]
    private struct CanvasParams
    {
        public Vector2 Origin;
        public Vector2 Size;
        public float Time;
        public Vector3 _pad;
    }

    /// <summary>Bakes any canvas chunks missing for the current view and phase. Call before the
    /// D2D BeginDraw of the frame; returns false when the shader path failed (caller falls back to
    /// the regular background).</summary>
    public bool EnsureVisible(string palette, Camera camera, double seconds)
    {
        if (_broken) return false;
        if (!EnsurePipeline()) return false;
        if (!string.Equals(_palette, palette, StringComparison.OrdinalIgnoreCase))
        {
            ClearChunks();
            _palette = palette;
        }
        ID3D11PixelShader? ps = GetPixelShader(palette);
        if (ps == null) return false;

        float zoom = MathF.Max(0.02f, camera.Zoom);
        int lod = Math.Clamp((int)MathF.Round(-MathF.Log2(zoom)), MinLod, MaxLod);
        float worldChunk = ChunkSize * MathF.Pow(2f, lod);

        GetCoveredWorldRect(camera, out float minX, out float maxX, out float minY, out float maxY);
        int x0 = ClampCell(MathF.Floor(minX / worldChunk));
        int x1 = ClampCell(MathF.Floor(maxX / worldChunk));
        int y0 = ClampCell(MathF.Floor(minY / worldChunk));
        int y1 = ClampCell(MathF.Floor(maxY / worldChunk));
        if ((long)(x1 - x0 + 1) * (y1 - y0 + 1) > 64)
        {
            // Defensive cap: never bake an absurd range (e.g. a transient zoom near zero).
            int mx = (x0 + x1) / 2, my = (y0 + y1) / 2;
            x0 = mx - 2; x1 = mx + 2; y0 = my - 2; y1 = my + 2;
        }

        CanvasPhases.At(seconds, out int phase, out _);
        int next = CanvasPhases.Next(phase);
        int afterNext = CanvasPhases.Next(next);

        long now = Environment.TickCount64;
        _visible.Clear();
        // The two phases on screen right now must exist immediately.
        for (int cy = y0; cy <= y1; cy++)
        {
            for (int cx = x0; cx <= x1; cx++)
            {
                if (!EnsureChunk(ps, (lod, cx, cy, phase), worldChunk, now)) return false;
                if (!EnsureChunk(ps, (lod, cx, cy, next), worldChunk, now)) return false;
            }
        }

        // Pre-bake the phase after next a few chunks per frame, so the 5 s phase change has
        // nothing left to bake all at once.
        int budget = PhasePrefetchBudget;
        for (int cy = y0; cy <= y1 && budget > 0; cy++)
        {
            for (int cx = x0; cx <= x1 && budget > 0; cx++)
            {
                var key = (lod, cx, cy, afterNext);
                if (_chunks.TryGetValue(key, out Chunk? cached))
                {
                    cached.LastUsed = now;
                    _visible.Add(key);
                    continue;
                }
                if (!EnsureChunk(ps, key, worldChunk, now)) return false;
                budget--;
            }
        }

        if (_chunks.Count > MaxChunks) Evict();
        return true;
    }

    private bool EnsureChunk(ID3D11PixelShader ps, (int Lod, int X, int Y, int Phase) key, float worldChunk, long now)
    {
        _visible.Add(key);
        if (_chunks.TryGetValue(key, out Chunk? existing))
        {
            existing.LastUsed = now;
            return true;
        }
        return TryBakeChunk(ps, key, worldChunk, now);
    }

    private static int ClampCell(float cell) => (int)Math.Clamp(cell, -4096f, 4096f);

    /// <summary>World-space rect the chunks must cover: the viewport plus the largest drift
    /// excursion (screen-space shift of ±2.912% W / ±1.792% H at scale 1; the 1.05 scale only
    /// shrinks the sampled world rect). Drift is a screen-space transform, so the margin is added
    /// in screen pixels before mapping to world.</summary>
    private static void GetCoveredWorldRect(Camera camera, out float minX, out float maxX, out float minY, out float maxY)
    {
        float marginX = camera.Viewport.X * CanvasDrift.OffsetXFrac + 2f;
        float marginY = camera.Viewport.Y * CanvasDrift.OffsetYFrac + 2f;
        Vector2 a = camera.ScreenToWorld(new Vector2(-marginX, -marginY));
        Vector2 b = camera.ScreenToWorld(new Vector2(camera.Viewport.X + marginX, camera.Viewport.Y + marginY));
        minX = MathF.Min(a.X, b.X); maxX = MathF.Max(a.X, b.X);
        minY = MathF.Min(a.Y, b.Y); maxY = MathF.Max(a.Y, b.Y);
    }

    /// <summary>Draws the cached chunks for the current view in world space, with the slow
    /// screen-space drift applied (translate + tiny scale about the viewport centre, matching
    /// LaptopedUI's wallpaper animation). The current shader phase is drawn opaque and the next
    /// phase again at alpha = blend fraction, which crossfades linearly between the two baked
    /// frames. Call between the frame's BeginDraw/EndDraw with the canvas transform not yet
    /// applied.</summary>
    public void Draw(Camera camera, float opacity, double seconds)
    {
        if (_chunks.Count == 0) return;
        GetCoveredWorldRect(camera, out float minX, out float maxX, out float minY, out float maxY);

        CanvasPhases.At(seconds, out int phase, out float blend);
        int next = CanvasPhases.Next(phase);
        float zoom = MathF.Max(0.02f, camera.Zoom);
        int lod = Math.Clamp((int)MathF.Round(-MathF.Log2(zoom)), MinLod, MaxLod);
        CanvasDrift.Sample(seconds, out float offsetX, out float offsetY, out float scale);
        Vector2 center = camera.Viewport * 0.5f;
        Vector2 driftOffset = new(offsetX * camera.Viewport.X, offsetY * camera.Viewport.Y);
        Matrix3x2 drift = Matrix3x2.CreateTranslation(-center) *
                          Matrix3x2.CreateScale(scale) *
                          Matrix3x2.CreateTranslation(center + driftOffset);

        Matrix3x2 saved = _d2d.Transform;
        _d2d.Transform = camera.WorldMatrix * drift;
        var rt = (ID2D1RenderTarget)_d2d;

        // Pass 1: the current phase, opaque. Chunks overlap by their padded apron so the
        // bilinear-filtered edges are seamless.
        foreach (var (key, c) in _chunks)
        {
            // Only the current level of detail: chunks from a previous zoom level can still be
            // cached and would otherwise draw on top of the current set as mismatched squares.
            if (key.Lod != lod || key.Phase != phase) continue;
            DrawChunk(rt, key, c, minX, maxX, minY, maxY, opacity, clipToNominalRect: false);
        }

        // Pass 2: the next phase at alpha = blend fraction, which crossfades linearly over the
        // opaque pass. Every chunk is clipped to its own nominal rect so the overlapping aprons
        // of neighbouring chunks never double-blend: interleaving the two phases per chunk or
        // double-blending aprons showed up as flickering rectangular seams.
        bool drawNext = blend > 0.001f;
        if (drawNext)
        {
            foreach (var (key, c) in _chunks)
            {
                if (key.Lod != lod || key.Phase != next) continue;
                float ws = c.WorldSize;
                float nx = key.X * ws, ny = key.Y * ws;
                if (nx + ws <= minX || nx >= maxX || ny + ws <= minY || ny >= maxY) continue;
                _d2d.PushAxisAlignedClip(new Rect(nx, ny, ws, ws), AntialiasMode.Aliased);
                DrawChunk(rt, key, c, minX, maxX, minY, maxY, opacity * blend, clipToNominalRect: true);
                _d2d.PopAxisAlignedClip();
            }
        }
        _d2d.Transform = saved;
    }

    private static bool DrawChunk(ID2D1RenderTarget rt, (int Lod, int X, int Y, int Phase) key, Chunk c,
        float minX, float maxX, float minY, float maxY, float opacity, bool clipToNominalRect)
    {
        float ws = c.WorldSize;
        float texel = ws / ChunkSize;
        float ext = ws * TexSize / ChunkSize;
        float x = key.X * ws - Pad * texel, y = key.Y * ws - Pad * texel;
        if (!clipToNominalRect && (x + ext <= minX || x >= maxX || y + ext <= minY || y >= maxY))
            return false;
        rt.DrawBitmap(c.Bitmap, new Rect(x, y, ext, ext), opacity,
            BitmapInterpolationMode.Linear, new Rect(0, 0, TexSize, TexSize));
        return true;
    }

    private bool EnsurePipeline()
    {
        if (_vs != null && _cbuf != null) return true;
        try
        {
            // The palette block must be present for every entry point: D3DCompile validates the
            // whole translation unit, including PSMain's palette() references.
            string vsSource = ShaderSource.Replace("//__PALETTE__", PaletteBlock(CanvasShaders.RoseQuartz));
            byte[]? vsBytes = Compile(vsSource, "VSMain", "vs_5_0", out string vsErr);
            if (vsBytes == null) { Fail("vertex shader: " + vsErr); return false; }
            _vs = _device.CreateVertexShader(vsBytes);
            _cbuf = _device.CreateBuffer((uint)Marshal.SizeOf<CanvasParams>(), BindFlags.ConstantBuffer,
                ResourceUsage.Default, CpuAccessFlags.None, ResourceOptionFlags.None, 0);
            // No culling: the fullscreen triangle's winding must not depend on the D2D state the
            // shared immediate context was left in.
            _raster = _device.CreateRasterizerState(new RasterizerDescription
            {
                FillMode = Vortice.Direct3D11.FillMode.Solid,
                CullMode = CullMode.None,
            });
            return true;
        }
        catch (Exception ex) { Fail("pipeline", ex); return false; }
    }

    private ID3D11PixelShader? GetPixelShader(string palette)
    {
        if (_pixelShaders.TryGetValue(palette, out ID3D11PixelShader? cached)) return cached;
        string src = ShaderSource.Replace("//__PALETTE__", PaletteBlock(palette));
        byte[]? bytes = Compile(src, "PSMain", "ps_5_0", out string err);
        if (bytes == null) { Fail("pixel shader " + palette + ": " + err); return null; }
        try
        {
            ID3D11PixelShader ps = _device.CreatePixelShader(bytes);
            _pixelShaders[palette] = ps;
            return ps;
        }
        catch (Exception ex) { Fail("CreatePixelShader", ex); return null; }
    }

    private bool TryBakeChunk(ID3D11PixelShader ps, (int Lod, int X, int Y, int Phase) key, float worldSize, long now)
    {
        ID3D11Texture2D? tex = null;
        ID2D1Bitmap? bmp = null;
        try
        {
            float texel = worldSize / ChunkSize;
            float extSize = worldSize * TexSize / ChunkSize;
            float extX = key.X * worldSize - Pad * texel;
            float extY = key.Y * worldSize - Pad * texel;
            var desc = new Texture2DDescription
            {
                Width = TexSize,
                Height = TexSize,
                MipLevels = 1,
                ArraySize = 1,
                Format = Format.B8G8R8A8_UNorm,
                SampleDescription = new SampleDescription(1, 0),
                Usage = ResourceUsage.Default,
                BindFlags = BindFlags.RenderTarget | BindFlags.ShaderResource,
                CPUAccessFlags = CpuAccessFlags.None,
                MiscFlags = ResourceOptionFlags.None,
            };
            tex = _device.CreateTexture2D(in desc);

            var p = new CanvasParams
            {
                Origin = new Vector2(extX, extY),
                Size = new Vector2(extSize, extSize),
                Time = CanvasPhases.Angle(key.Phase),
            };
            _ctx.UpdateSubresource<CanvasParams>(in p, _cbuf!, 0, 0, 0, null);
            using (ID3D11RenderTargetView rtv = _device.CreateRenderTargetView(tex))
            {
                _ctx.RSSetViewport(new Viewport(0, 0, TexSize, TexSize, 0f, 1f));
                _ctx.RSSetState(_raster);
                _ctx.OMSetRenderTargets(rtv, (ID3D11DepthStencilView?)null);
                _ctx.IASetInputLayout(null!);
                _ctx.IASetPrimitiveTopology(PrimitiveTopology.TriangleList);
                _ctx.VSSetShader(_vs!);
                _ctx.PSSetShader(ps);
                _ctx.PSSetConstantBuffer(0, _cbuf!);
                _ctx.Draw(3, 0);
                _ctx.UnsetRenderTargets();
                _ctx.RSSetState(null);
            }
            _ctx.Flush();

            using (IDXGISurface surf = tex.QueryInterface<IDXGISurface>())
            {
                var props = new BitmapProperties1(
                    new PixelFormat(Format.B8G8R8A8_UNorm, DcAlphaMode.Premultiplied),
                    96f, 96f, BitmapOptions.None);
                bmp = _d2d.CreateBitmapFromDxgiSurface(surf, props);
            }

            _chunks[key] = new Chunk { Texture = tex, Bitmap = bmp, WorldSize = worldSize, LastUsed = now };
            _bakes++;
            return true;
        }
        catch (Exception ex)
        {
            bmp?.Dispose();
            tex?.Dispose();
            Fail("bake chunk", ex);
            return false;
        }
    }

    private void Evict()
    {
        var victims = new List<(int Lod, int X, int Y, int Phase)>();
        foreach (var key in _chunks.Keys)
            if (!_visible.Contains(key)) victims.Add(key);
        victims.Sort((l, r) => _chunks[l].LastUsed.CompareTo(_chunks[r].LastUsed));
        int excess = _chunks.Count - MaxChunks;
        for (int i = 0; i < victims.Count && excess > 0; i++, excess--)
            RemoveChunk(victims[i]);
    }

    private void RemoveChunk((int Lod, int X, int Y, int Phase) key)
    {
        if (!_chunks.Remove(key, out Chunk? c)) return;
        try { c.Bitmap.Dispose(); } catch { }
        try { c.Texture.Dispose(); } catch { }
    }

    public void ClearChunks()
    {
        foreach (var c in _chunks.Values)
        {
            try { c.Bitmap.Dispose(); } catch { }
            try { c.Texture.Dispose(); } catch { }
        }
        _chunks.Clear();
        _visible.Clear();
    }

    /// <summary>Frees the baked chunk textures (overlay hidden) while keeping the compiled
    /// pipeline for the next open.</summary>
    public void ReleaseChunks() => ClearChunks();

    private void Fail(string what, Exception ex)
    {
        _broken = true;
        Core.Log.Write($"CanvasShaderBackground: {what} failed: {ex.Message}");
        Core.Log.Ex("CanvasShaderBackground", ex);
    }

    private void Fail(string message)
    {
        _broken = true;
        Core.Log.Write($"CanvasShaderBackground: {message}");
    }

    public void Dispose()
    {
        ClearChunks();
        foreach (var ps in _pixelShaders.Values) { try { ps.Dispose(); } catch { } }
        _pixelShaders.Clear();
        try { _vs?.Dispose(); } catch { }
        try { _raster?.Dispose(); } catch { }
        try { _cbuf?.Dispose(); } catch { }
        _vs = null;
        _raster = null;
        _cbuf = null;
    }

    private static unsafe byte[]? Compile(string hlsl, string entry, string target, out string error)
    {
        error = "";
        byte[] src = System.Text.Encoding.UTF8.GetBytes(hlsl + "\0");
        int hr = D3DCompile(src, (nuint)src.Length, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero,
            entry, target, 0x8000 /*D3DCOMPILE_OPTIMIZATION_LEVEL3*/, 0, out IntPtr code, out IntPtr errs);
        string errText = errs != IntPtr.Zero ? BlobToString(errs) : "";
        if (errs != IntPtr.Zero) BlobRelease(errs);
        if (hr != 0 || code == IntPtr.Zero)
        {
            error = errText;
            if (code != IntPtr.Zero) BlobRelease(code);
            return null;
        }
        try
        {
            void** vtbl = *(void***)code;
            var getPtr = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr>)vtbl[3];
            var getSize = (delegate* unmanaged[Stdcall]<IntPtr, nuint>)vtbl[4];
            IntPtr ptr = getPtr(code);
            nuint size = getSize(code);
            var bytes = new byte[(int)size];
            Marshal.Copy(ptr, bytes, 0, bytes.Length);
            return bytes;
        }
        finally
        {
            BlobRelease(code);
        }
    }

    private static unsafe string BlobToString(IntPtr blob)
    {
        void** vtbl = *(void***)blob;
        var getPtr = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr>)vtbl[3];
        var getSize = (delegate* unmanaged[Stdcall]<IntPtr, nuint>)vtbl[4];
        int size = (int)getSize(blob);
        if (size <= 0) return "";
        byte[] buf = new byte[size];
        Marshal.Copy(getPtr(blob), buf, 0, size);
        return System.Text.Encoding.UTF8.GetString(buf);
    }

    private static unsafe void BlobRelease(IntPtr blob)
    {
        void** vtbl = *(void***)blob;
        var release = (delegate* unmanaged[Stdcall]<IntPtr, uint>)vtbl[2];
        release(blob);
    }

    [DllImport("d3dcompiler_47.dll", CallingConvention = CallingConvention.StdCall)]
    private static extern int D3DCompile(
        byte[] pSrcData, nuint SrcDataSize, IntPtr pSourceName, IntPtr pDefines, IntPtr pInclude,
        [MarshalAs(UnmanagedType.LPStr)] string pEntrypoint, [MarshalAs(UnmanagedType.LPStr)] string pTarget,
        uint Flags1, uint Flags2, out IntPtr ppCode, out IntPtr ppErrorMsgs);

    private static string PaletteBlock(string palette) => palette.Equals(Core.CanvasShaders.MidnightViolet, StringComparison.OrdinalIgnoreCase)
        ? @"static const float3 C0 = float3(0.020, 0.012, 0.059);
static const float3 C1 = float3(0.071, 0.039, 0.180);
static const float3 C2 = float3(0.141, 0.067, 0.329);
static const float3 C3 = float3(0.247, 0.122, 0.502);
static const float3 C4 = float3(0.420, 0.231, 0.710);
static const float3 C5 = float3(0.659, 0.482, 0.878);
static const float3 C6 = float3(0.890, 0.831, 1.000);
static const float3 MILKY = float3(0.796, 0.702, 0.941);
static const float3 PALE  = float3(0.906, 0.851, 1.000);
static const float3 INK   = float3(0.102, 0.059, 0.220);"
        : @"static const float3 C0 = float3(0.043, 0.016, 0.035);
static const float3 C1 = float3(0.149, 0.039, 0.102);
static const float3 C2 = float3(0.290, 0.063, 0.188);
static const float3 C3 = float3(0.478, 0.122, 0.306);
static const float3 C4 = float3(0.722, 0.251, 0.467);
static const float3 C5 = float3(0.898, 0.541, 0.671);
static const float3 C6 = float3(1.000, 0.843, 0.894);
static const float3 MILKY = float3(0.949, 0.733, 0.796);
static const float3 PALE  = float3(1.000, 0.867, 0.910);
static const float3 INK   = float3(0.227, 0.063, 0.145);";

    // Direct port of LaptopedUI's ink-marble shader (GLSL ES 1.00 -> HLSL SM5). Keep the math
    // identical to src/static/wallpapers/laptoped-*/shader.glsl: canvas = v_coords * size + u_camera.
    private const string ShaderSource = @"
cbuffer CanvasParams : register(b0)
{
    float2 canvasOrigin;
    float2 chunkSize;
    float u_time;
    float3 _pad;
};

//__PALETTE__

static const float SCALE = 1.0 / 430.0;
static const float WARP = 1.35;
static const float STREAK = 0.42;
static const float FIL_SCALE = 9.0;
static const int OCT_BODY = 5;
static const int OCT_FIL = 5;
static const float VEIN_FREQ = 26.0;
static const float VEIN_AMT = 0.22;
static const float THREAD_AMT = 0.40;
static const float TONE_A = 0.72;
static const float TONE_B = 0.28;
static const float TONE_MID = 0.56;
static const float TONE_SLOPE = 12.0;
static const float TONE_GAIN = 0.16;

struct VSOut
{
    float4 pos : SV_Position;
    float2 uv : TEXCOORD0;
};

VSOut VSMain(uint id : SV_VertexID)
{
    VSOut o;
    float2 p = (id == 0) ? float2(-1.0, 1.0) : ((id == 1) ? float2(3.0, 1.0) : float2(-1.0, -3.0));
    o.pos = float4(p, 0.0, 1.0);
    o.uv = float2(p.x * 0.5 + 0.5, 0.5 - p.y * 0.5);
    return o;
}

float hash21(float2 p)
{
    float3 p3 = frac(float3(p.x, p.y, p.x) * 0.1031);
    p3 += dot(p3, p3.yzx + 33.33);
    return frac((p3.x + p3.y) * p3.z);
}

float noise(float2 p)
{
    float2 i = floor(p);
    float2 f = frac(p);
    f = f * f * (3.0 - 2.0 * f);
    float a = hash21(i);
    float b = hash21(i + float2(1.0, 0.0));
    float c = hash21(i + float2(0.0, 1.0));
    float d = hash21(i + float2(1.0, 1.0));
    return lerp(lerp(a, b, f.x), lerp(c, d, f.x), f.y);
}

float2 rot2(float2 p)
{
    return float2(0.80 * p.x - 0.60 * p.y, 0.60 * p.x + 0.80 * p.y);
}

float fbm(float2 p, int oct)
{
    float v = 0.0;
    float a = 0.5;
    float norm = 0.0;
    [loop]
    for (int i = 0; i < 5; i++)
    {
        if (i >= oct) break;
        v += a * noise(p);
        norm += a;
        p = rot2(p) * 2.03;
        a *= 0.5;
    }
    return v / norm;
}

float turb(float2 p, int oct)
{
    float v = 0.0;
    float a = 0.5;
    float norm = 0.0;
    [loop]
    for (int i = 0; i < 4; i++)
    {
        if (i >= oct) break;
        v += a * abs(noise(p) - 0.5) * 2.0;
        norm += a;
        p = rot2(p) * 2.07;
        a *= 0.5;
    }
    return v / norm;
}

float3 palette(float t)
{
    t = saturate(t);
    if (t < 0.16) return lerp(C0, C1, t / 0.16);
    if (t < 0.34) return lerp(C1, C2, (t - 0.16) / 0.18);
    if (t < 0.54) return lerp(C2, C3, (t - 0.34) / 0.20);
    if (t < 0.74) return lerp(C3, C4, (t - 0.54) / 0.20);
    if (t < 0.90) return lerp(C4, C5, (t - 0.74) / 0.16);
    return lerp(C5, C6, (t - 0.90) / 0.10);
}

float ss(float a, float b, float x)
{
    float t = saturate((x - a) / (b - a));
    return t * t * (3.0 - 2.0 * t);
}

float4 PSMain(VSOut i) : SV_Target
{
    float2 canvas = i.uv * chunkSize + canvasOrigin;
    float2 p = float2(0.94 * canvas.x + 0.34 * canvas.y, -0.34 * canvas.x + 0.94 * canvas.y) * SCALE;

    // LaptopedUI's time loop: u_time is in radians and everything is 2*PI-periodic.
    float2 flow = float2(cos(u_time), sin(u_time)) * 0.25;

    float density = fbm(p * 0.16 + 3.71 + flow * 0.35, 2);

    float wx = fbm(p + float2(1.7, 9.2) + flow, 3);
    float wy = fbm(p + float2(8.3, 2.8) + flow.yx, 3);
    float2 q = p + float2(wx, wy) * WARP;

    q *= float2(1.0 + STREAK, 1.0 - STREAK * 0.55);

    float body = fbm(q + 4.6 + flow * 0.55, OCT_BODY);
    float fil = turb(q * FIL_SCALE + 11.0, OCT_FIL);
    float thread = ss(0.21, 0.02, fil);

    float band = 0.5 + 0.5 * sin((body + fil * 0.30) * VEIN_FREQ + density * 5.0);
    float vein = pow(band, 11.0);

    float u = TONE_A * density + TONE_B * body;
    float x = clamp((u - TONE_MID) * TONE_SLOPE, -3.0, 3.0);
    float t = 0.5 + 0.5 * (x * (27.0 + x * x) / (27.0 + 9.0 * x * x));
    t = saturate(t + (fil - 0.45) * TONE_GAIN);

    float3 col = palette(t);

    float mid = ss(0.16, 0.46, t) * (1.0 - ss(0.64, 0.92, t));
    col = lerp(col, MILKY, vein * mid * VEIN_AMT);
    col = lerp(col, PALE, thread * THREAD_AMT * (1.0 - ss(0.55, 0.95, t)));
    float ink = 1.0 - ss(0.06, 0.42, t);
    col = lerp(col, INK, vein * ink * 0.55);

    float grain = noise(q * 13.0 + 5.5);
    col *= 1.0 + (grain - 0.5) * 0.055;

    col += ss(0.62, 0.99, body) * 0.035;

    return float4(col, 1.0);
}
";
}
