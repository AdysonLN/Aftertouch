using System;
using System.Numerics;
using System.Runtime.InteropServices;
using TerraFX.Interop.DirectX;
using static TerraFX.Interop.DirectX.D3D11_BIND_FLAG;
using static TerraFX.Interop.DirectX.DXGI_FORMAT;

namespace Aftertouch.Render;

/// <summary>Liquid to draw, and from where it's seen.</summary>
public readonly ref struct LiquidFrame {
    /// <summary>All of it, in any order that looks right: later ones are drawn over earlier ones. No more than <see cref="ScreenRenderer.Capacity"/>.</summary>
    public required ReadOnlySpan<LiquidPiece> Pieces { get; init; }
    /// <summary>What the pieces' places are round, in the world.</summary>
    public required Vector3 Anchor { get; init; }
    /// <summary>The game camera's view and projection.</summary>
    public required Matrix4x4 ViewProjection { get; init; }
    /// <summary>Seconds, from any start: what makes the rings run. Wrap it now and then, a float loses its fractions.</summary>
    public required float Time { get; init; }
}

/// <summary>How the whole screen looks to someone who's had a few.</summary>
public readonly struct MoodFrame {
    /// <summary>0 to 1: the room sways and swims, there are two of all that isn't looked at, lights bloom, the corners close in.</summary>
    public float Drunk { get; init; }
    /// <summary>0 to 1: colours turn into each other, edges have a rainbow, what moves leaves a trail.</summary>
    public float High { get; init; }
    /// <summary>Seconds since it began: what makes it move.</summary>
    public required float Time { get; init; }
    /// <summary>How far off what's looked at is, in metres: that stays sharp.</summary>
    public required float Focus { get; init; }
    /// <summary>A place in the world near what's looked at.</summary>
    public required Vector3 Near { get; init; }
    /// <summary>The game camera's view and projection.</summary>
    public required Matrix4x4 ViewProjection { get; init; }
    /// <summary>How far shut the eyes are: 0 open, 1 shut.</summary>
    public float Eyelids { get; init; }
    /// <summary>How much of the moving about is left out, for those it makes sick: 0 none, 1 all of it. The trails go too.</summary>
    public float Calm { get; init; }
    /// <summary>Going under, 0 to 1: all of it soft, till there's nothing left but lights.</summary>
    public float Blur { get; init; }
    /// <summary>...and dark, from the sides in. 1: next to nothing left.</summary>
    public float Dark { get; init; }

    /// <summary>Too much caffeine, 0 to 1: every edge harder, the light colder.</summary>
    public float Sharp { get; init; }
    /// <summary>Eyes that won't rest, 0 to 1: sharp only at <see cref="Eyes"/>. Smear: how fast they're on their way there.</summary>
    public float Dart { get; init; }
    /// <inheritdoc cref="Dart"/>
    public float Smear { get; init; }
    /// <summary>Where they look, on the screen: 0 to 1 each way.</summary>
    public Vector2 Eyes { get; init; }
    /// <summary>A heartbeat, 0 to 1. Ring: how far its wave is out, in screen heights from the middle.</summary>
    public float Thump { get; init; }
    /// <inheritdoc cref="Thump"/>
    public float Ring { get; init; }
    /// <summary>Thin streaks run in from the sides, 0 to 1.</summary>
    public float Rays { get; init; }
    /// <summary>Every outline drawn over and over by a hand that shakes, 0 to 1.</summary>
    public float Scrawl { get; init; }
    /// <summary>One corner of an eyelid that jumps, 0 to 1.</summary>
    public float Twitch { get; init; }
    /// <summary>All of the picture that much off its place this moment, in parts of the screen: a hundredth is a lot.</summary>
    public Vector2 Quake { get; init; }
    internal bool Wired => Sharp + Dart + Thump + Rays + Scrawl + Twitch + Quake.LengthSquared() * 1e6f > 0.002f;

    /// <summary>What's seen at a place on the screen was here before it swayed (0 to 1 each way, both). For the mouse: send it through
    /// this before looking for what's under it. The same sums as MoodWarp in Mood.hlsl.</summary>
    /// <param name="uv">The place on the screen.</param>
    /// <param name="aspect">The screen's width over its height.</param>
    public Vector2 Source(Vector2 uv, float aspect) {
        float drunk = Drunk * (1f - Calm), high = High * (1f - Calm), time = Time;
        var half = new Vector2(0.5f);
        var wide = new Vector2(aspect, 1f);
        var c = (uv - half) * wide;
        var edge = Math.Clamp(c.Length() * 1.25f, 0f, 1f);
        var roll = drunk * drunk * 0.020f * (MathF.Sin(time * 0.41f) + 0.5f * MathF.Sin(time * 0.23f + 1.7f));
        var close = 1f - (0.066f * drunk * drunk + 0.030f * high) - 0.006f * drunk * MathF.Sin(time * 0.37f + 0.6f);
        var (s, k) = MathF.SinCos(roll);
        c = new Vector2(c.X * k - c.Y * s, c.X * s + c.Y * k) * close;
        var swim = new Vector2(MathF.Sin(c.Y * 3.1f + time * 0.57f) + 0.6f * MathF.Sin(c.Y * 6.7f - time * 0.43f + 2f),
            MathF.Cos(c.X * 2.7f + time * 0.49f) + 0.6f * MathF.Cos(c.X * 5.9f + time * 0.38f + 1f));
        c += swim * (0.0062f * drunk * drunk * (0.35f + 0.65f * edge));
        var cell = new Vector2(MathF.Sin(c.X * 9f + 1.3f * MathF.Sin(c.Y * 5f + time * 0.31f)), MathF.Sin(c.Y * 10f + 1.3f * MathF.Sin(c.X * 6f - time * 0.27f)));
        c += cell * (0.0040f * high * (0.6f + 0.4f * MathF.Sin(time * 0.7f)) * (0.30f + 0.70f * edge));
        return c / wide + half + Quake;
    }
}

/// <summary>
/// Draws what's made of the finished scene itself: see-through liquid that bends what's behind it, what's seen from under water or
/// through steam, and a drunk or dizzy look over the whole screen. Before the game's own windows, so those stay sharp.
/// <para>As with <see cref="OverlayRenderer"/>: make it on a worker thread, and never run its Draw methods,
/// <see cref="ReleaseTargets"/> and <see cref="Dispose"/> at the same time as each other.</para>
/// </summary>
public sealed unsafe class ScreenRenderer : IDisposable {
    private const float TrailsLast = 0.25f;                  // (seconds without a picture, and the last one's too old to trail)
    private ID3D11Device* device;
    private GameViews game;
    private PictureCopy picture;
    private ID3D11VertexShader* liquidVs, moodVs, roomVs;
    private ID3D11PixelShader* liquidPs, moodPs, roomPs;
    private ID3D11InputLayout* layout;
    private ID3D11Buffer* pieces, liquidConstants, moodConstants, roomConstants;
    private ID3D11ShaderResourceView* noise, last;
    private ID3D11Texture2D* lastTexture;
    private (uint Width, uint Height, DXGI_FORMAT Format) lastOf;
    private float? lastAt;
    private ID3D11RasterizerState* raster;
    private ID3D11BlendState* alpha, replace;
    private ID3D11DepthStencilState* noDepth;
    private ID3D11SamplerState* sampler;

    [StructLayout(LayoutKind.Sequential)]
    private struct LiquidConstants {
        public Matrix4x4 ViewProjection;
        public Vector4 Anchor, Right, Up, Depth, Screen;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MoodConstants {
        public float Drunk, High, Time, Focus;
        public Vector4 Depth;
        public Vector2 Size, Texels;
        public float Eyelids, HasLast, Calm, Blur;
        public float Dark, Unused1, Unused2, Unused3;
        public Vector2 Eyes;
        public float Dart, Smear;
        public float Sharp, Scrawl, Rays, Twitch;
        public float Ring, Thump;
        public Vector2 Quake;
    }

    /// <param name="device">The game's device.</param>
    /// <param name="capacity">The most pieces of liquid in one frame.</param>
    public ScreenRenderer(ID3D11Device* device, int capacity) {
        if(device == null) throw new ArgumentNullException(nameof(device));
        ArgumentOutOfRangeException.ThrowIfLessThan(capacity, 1);
        Capacity = capacity;
        device->AddRef();
        this.device = device;
        game = new GameViews(device);
        picture = new PictureCopy(device);
        try {
            liquidVs = D3D.VertexShader(device, "LiquidVS", out var code);
            layout = D3D.SpriteLayout(device, code);
            liquidPs = D3D.PixelShader(device, "LiquidPS");
            moodVs = D3D.VertexShader(device, "MoodVS", out _);
            moodPs = D3D.PixelShader(device, "MoodPS");
            // (compiled later than the others: without them everything else still draws)
            if(D3D.Has("RoomVS") && D3D.Has("RoomPS")) { roomVs = D3D.VertexShader(device, "RoomVS", out _); roomPs = D3D.PixelShader(device, "RoomPS"); }
            sampler = D3D.LinearSampler(device);
            raster = D3D.BothSides(device);
            alpha = D3D.AlphaBlend(device);
            replace = D3D.Replace(device);
            noDepth = D3D.DepthState(device, false, D3D11_COMPARISON_FUNC.D3D11_COMPARISON_ALWAYS);
            liquidConstants = D3D.Constants(device, sizeof(LiquidConstants));
            moodConstants = D3D.Constants(device, sizeof(MoodConstants));
            roomConstants = D3D.Constants(device, sizeof(RoomConstants));
            pieces = D3D.Instances(device, capacity, sizeof(LiquidPiece));
            MakeNoise();
            Rehearse();
        } catch {
            Dispose();
            throw;
        }
    }

    /// <summary>The most pieces of liquid in one frame.</summary>
    public int Capacity { get; }

    /// <summary>The last draw could tell what the scene hides, or how far off it is.</summary>
    public bool HasSceneDepth { get; private set; }

    /// <summary>Draws liquid onto the backbuffer. The context's state is left as it was, but for unordered access views at the
    /// output stage. False: nothing to draw, or a backbuffer it can't draw to.</summary>
    /// <param name="immediate">The game's immediate context, on the thread the game uses it from.</param>
    /// <param name="backbuffer">What to draw onto.</param>
    /// <param name="sceneDepth">The scene's depth, or null: then nothing hides it.</param>
    /// <param name="sceneSize">The part of the depth texture the scene was drawn to (smaller when the game renders below
    /// the screen's resolution). Zero: all of it.</param>
    /// <param name="frame">What to draw.</param>
    public bool Draw(ID3D11DeviceContext* immediate, ID3D11Texture2D* backbuffer, ID3D11Texture2D* sceneDepth, Vector2 sceneSize, in LiquidFrame frame) {
        ObjectDisposedException.ThrowIf(device == null, this);
        if(frame.Pieces.Length > Capacity) throw new ArgumentException($"{frame.Pieces.Length} pieces, with room for {Capacity}.", nameof(frame));
        if(frame.Pieces.IsEmpty) return false;
        if(!Begin(backbuffer, sceneDepth, sceneSize, frame.ViewProjection, frame.Anchor, out var on)) return false;
        var values = new LiquidConstants {
            ViewProjection = frame.ViewProjection,
            Anchor = new Vector4(frame.Anchor, frame.Time),
            Right = new Vector4(Projection.Right(frame.ViewProjection), 0f),
            Up = new Vector4(Projection.Up(frame.ViewProjection), 0f),
            Depth = on.Distance,
            Screen = new Vector4(1f, on.Size.Y, on.Texels.X, on.Texels.Y),
        };
        var c = game.Context(immediate);
        SavedState.Take(c, out var saved);
        var textures = SavedTextures.Take(c);
        try {
            saved.ClearInterfering(c);
            var context = (ID3D11DeviceContext*)c;
            fixed(LiquidPiece* data = frame.Pieces) D3D.Write(context, pieces, data, frame.Pieces.Length * sizeof(LiquidPiece));
            D3D.Write(context, liquidConstants, &values, sizeof(LiquidConstants));
            Record(context, backbuffer, on, alpha, liquidConstants, liquidVs, liquidPs, null, frame.Pieces.Length);
        } finally {
            saved.Restore(c);
            textures.Restore(c);
        }
        return true;
    }

    /// <summary>Draws the whole screen anew, as it looks to them. After everything else that's to sway with it. Every frame while
    /// it lasts: a trail is made of the frames before.</summary>
    /// <inheritdoc cref="Draw(ID3D11DeviceContext*, ID3D11Texture2D*, ID3D11Texture2D*, Vector2, in LiquidFrame)"/>
    public bool Draw(ID3D11DeviceContext* immediate, ID3D11Texture2D* backbuffer, ID3D11Texture2D* sceneDepth, Vector2 sceneSize, in MoodFrame frame) {
        ObjectDisposedException.ThrowIf(device == null, this);
        if(!(frame.Drunk > 0f || frame.High > 0f || frame.Eyelids > 0f || frame.Blur > 0f || frame.Dark > 0f || frame.Wired)) return false;
        if(!Begin(backbuffer, sceneDepth, sceneSize, frame.ViewProjection, frame.Near, out var on)) return false;
        var trails = frame.High > 0.001f && frame.Calm < 1f && FitLast(on.Desc);
        var follows = trails && lastAt is { } before && frame.Time >= before && frame.Time - before < TrailsLast;
        var values = new MoodConstants {
            Drunk = frame.Drunk, High = frame.High, Time = frame.Time, Focus = frame.Focus, Depth = on.Distance, Size = on.Size, Texels = on.Texels,
            Eyelids = frame.Eyelids, HasLast = follows ? 1f : 0f, Calm = frame.Calm, Blur = frame.Blur, Dark = frame.Dark,
            Eyes = frame.Eyes, Dart = frame.Dart, Smear = frame.Smear, Sharp = frame.Sharp, Scrawl = frame.Scrawl, Rays = frame.Rays, Twitch = frame.Twitch, Ring = frame.Ring, Thump = frame.Thump, Quake = frame.Quake,
        };
        lastAt = null;
        var c = game.Context(immediate);
        SavedState.Take(c, out var saved);
        var textures = SavedTextures.Take(c);
        try {
            saved.ClearInterfering(c);
            var context = (ID3D11DeviceContext*)c;
            D3D.Write(context, moodConstants, &values, sizeof(MoodConstants));
            Record(context, backbuffer, on, replace, moodConstants, moodVs, moodPs, follows ? last : null, 0);
            if(trails) {
                // (as it came out, at half the size: what the next one's trails are made of)
                context->OMSetRenderTargets(0, null, null);
                picture.TakeHalf(context, backbuffer, lastTexture);
                lastAt = frame.Time;
            }
        } finally {
            saved.Restore(c);
            textures.Restore(c);
        }
        return true;
    }

    /// <summary>Draws the screen as it's seen from under water, through steam, down into a pool that looks deeper than it is. Before the
    /// mood: somebody drunk sways under water too.</summary>
    /// <inheritdoc cref="Draw(ID3D11DeviceContext*, ID3D11Texture2D*, ID3D11Texture2D*, Vector2, in LiquidFrame)"/>
    public bool Draw(ID3D11DeviceContext* immediate, ID3D11Texture2D* backbuffer, ID3D11Texture2D* sceneDepth, Vector2 sceneSize, in RoomFrame frame) {
        ObjectDisposedException.ThrowIf(device == null, this);
        if(roomVs == null || roomPs == null || !Begin(backbuffer, sceneDepth, sceneSize, frame.ViewProjection, frame.At, out var on) || !RoomConstants.TryMake(frame, on.Distance, on.Size, on.Texels, out var values)) return false;
        var c = game.Context(immediate);
        SavedState.Take(c, out var saved);
        var textures = SavedTextures.Take(c);
        try {
            saved.ClearInterfering(c);
            var context = (ID3D11DeviceContext*)c;
            D3D.Write(context, roomConstants, &values, sizeof(RoomConstants));
            Record(context, backbuffer, on, replace, roomConstants, roomVs, roomPs, null, 0);
        } finally {
            saved.Restore(c);
            textures.Restore(c);
        }
        return true;
    }

    /// <summary>What there is to draw on, and with.</summary>
    private struct Surface {
        public D3D11_TEXTURE2D_DESC Desc;
        public ID3D11RenderTargetView* Target;
        public ID3D11ShaderResourceView* Scene;
        public Vector2 Size, Texels;
        public Vector4 Distance;
    }

    private bool Begin(ID3D11Texture2D* backbuffer, ID3D11Texture2D* sceneDepth, Vector2 sceneSize, in Matrix4x4 viewProjection, Vector3 near, out Surface on) {
        on = default;
        D3D11_TEXTURE2D_DESC back;
        backbuffer->GetDesc(&back);
        if(back.Width == 0 || back.Height == 0 || back.SampleDesc.Count != 1) return false;
        if(!Projection.TryDistance(viewProjection, near, out var a, out var b) || !picture.Fit(back)) return false;
        on.Desc = back;
        on.Target = game.Backbuffer(backbuffer);
        on.Scene = game.SceneDepth(sceneDepth, out var sceneTexture);
        on.Size = new Vector2(back.Width, back.Height);
        on.Texels = GameViews.TexelsPerPixel(sceneSize, sceneTexture, on.Size);
        on.Distance = new Vector4(a, b, on.Scene != null ? 1f : 0f, 0f);
        HasSceneDepth = on.Scene != null;
        return true;
    }

    /// <summary>So many pieces of liquid. None: one triangle over the whole screen.</summary>
    private void Record(ID3D11DeviceContext* c, ID3D11Texture2D* backbuffer, in Surface on, ID3D11BlendState* blend, ID3D11Buffer* constants,
        ID3D11VertexShader* vs, ID3D11PixelShader* ps, ID3D11ShaderResourceView* before, int count) {
        c->OMSetRenderTargets(0, null, null);
        picture.Take(c, backbuffer);
        var target = on.Target;
        c->OMSetRenderTargets(1, &target, null);
        c->OMSetDepthStencilState(noDepth, 0);
        c->OMSetBlendState(blend, null, uint.MaxValue);
        c->RSSetState(raster);
        var viewport = new D3D11_VIEWPORT(0, 0, on.Size.X, on.Size.Y, 0, 1);
        c->RSSetViewports(1, &viewport);
        c->IASetPrimitiveTopology(D3D_PRIMITIVE_TOPOLOGY.D3D_PRIMITIVE_TOPOLOGY_TRIANGLELIST);
        c->VSSetShader(vs, null, 0);
        c->PSSetShader(ps, null, 0);
        c->VSSetConstantBuffers(0, 1, &constants);
        c->PSSetConstantBuffers(0, 1, &constants);
        var views = stackalloc ID3D11ShaderResourceView*[] { noise, on.Scene, picture.View, before };
        c->VSSetShaderResources(0, 3, views);
        c->PSSetShaderResources(0, 4, views);
        var sample = sampler;
        c->VSSetSamplers(0, 1, &sample);
        c->PSSetSamplers(0, 1, &sample);
        if(count > 0) {
            c->IASetInputLayout(layout);
            var buffer = pieces;
            uint stride = (uint)sizeof(LiquidPiece), offset = 0;
            c->IASetVertexBuffers(0, 1, &buffer, &stride, &offset);
            c->DrawInstanced(6, (uint)count, 0, 0);
        } else {
            c->IASetInputLayout(null);
            c->Draw(3, 0);
        }
        // (let go of, before the game's targets come back)
        views[0] = views[1] = views[2] = views[3] = null;
        c->VSSetShaderResources(0, 3, views);
        c->PSSetShaderResources(0, 4, views);
    }

    /// <summary>Room for the picture before, at half the screen's size.</summary>
    private bool FitLast(in D3D11_TEXTURE2D_DESC back) {
        var wanted = (back.Width, back.Height, back.Format);
        if(lastOf == wanted) return last != null;
        ReleaseLast();
        lastOf = wanted;
        return D3D.TryPicture(device, Math.Max(1, back.Width / 2), Math.Max(1, back.Height / 2), back.Format, false, out lastTexture, out last);
    }

    private void ReleaseLast() {
        D3D.Release(ref last);
        D3D.Release(ref lastTexture);
        lastOf = default;
        lastAt = null;
    }

    /// <summary>Lets go of the game's textures. Call it before ResizeBuffers, which fails while anything holds the
    /// backbuffer. Everything else stays.</summary>
    public void ReleaseTargets() => game.ReleaseTargets();

    /// <summary>What ripples a stream and stirs the colours: 32 numbers each way, with the first ones once more past each edge.</summary>
    private void MakeNoise() {
        const int n = 34;
        var pixels = stackalloc byte[n * n];
        for(var y = 0; y < n; y++) for(var x = 0; x < n; x++) {
            var h = unchecked((uint)((x - 1) & 31) * 374761393u + (uint)((y - 1) & 31) * 668265263u);
            h = unchecked((h ^ h >> 13) * 1274126177u);
            pixels[y * n + x] = (byte)((h ^ h >> 16) >> 16 & 255);
        }
        ID3D11Texture2D* texture = null;
        try {
            var data = new D3D11_SUBRESOURCE_DATA { pSysMem = pixels, SysMemPitch = n };
            var desc = new D3D11_TEXTURE2D_DESC {
                Width = n, Height = n, MipLevels = 1, ArraySize = 1, Format = DXGI_FORMAT_R8_UNORM, SampleDesc = new DXGI_SAMPLE_DESC(1, 0),
                Usage = D3D11_USAGE.D3D11_USAGE_IMMUTABLE, BindFlags = (uint)D3D11_BIND_SHADER_RESOURCE,
            };
            D3D.Check(device->CreateTexture2D(&desc, &data, &texture), "create the noise");
            ID3D11ShaderResourceView* view;
            D3D.Check(device->CreateShaderResourceView((ID3D11Resource*)texture, null, &view), "create the noise's view");
            noise = view;
        } finally { D3D.Release(ref texture); }
    }

    /// <summary>As <see cref="OverlayRenderer"/>'s: everything run once here, so the first real frame has nothing to compile.</summary>
    private void Rehearse() {
        ID3D11DeviceContext* context = null;
        ID3D11Texture2D* screen = null, depth = null;
        try {
            D3D.RehearsalStage(device, &context, &screen, &depth);
            var view = Matrix4x4.CreateLookAt(new Vector3(0, 0, 5), Vector3.Zero, Vector3.UnitY) * Matrix4x4.CreatePerspectiveFieldOfView(1f, 1f, 0.1f, 100f);
            var one = LiquidPiece.Drop(Vector3.Zero, 0.1f, Vector3.One);
            for(var i = 0; i < 2; i++) {
                Draw(context, screen, depth, Vector2.Zero, new LiquidFrame { Pieces = new ReadOnlySpan<LiquidPiece>(in one), Anchor = Vector3.Zero, ViewProjection = view, Time = i });
                Draw(context, screen, depth, Vector2.Zero, new MoodFrame { Drunk = 0.5f, High = 0.5f, Time = 0.1f * i, Focus = 5f, Near = Vector3.Zero, ViewProjection = view });
                Draw(context, screen, depth, Vector2.Zero, new RoomFrame { ViewProjection = view, Eye = new Vector3(0, 0, 5), At = Vector3.Zero, Turn = Quaternion.Identity, Scale = 1, Steams = i > 0, Shape = new(2, 2, 1, 0), Level = new(1, 0, 0, 2), Colour = new(0.2f, 0.5f, 0.7f, 0.5f), Drops = 0.5f, Time = i });
            }
        } finally {
            ReleaseTargets();
            game.ReleaseContext();
            picture.Release();
            ReleaseLast();
            HasSceneDepth = false;
            D3D.Release(ref depth);
            D3D.Release(ref screen);
            D3D.Release(ref context);
        }
    }

    /// <inheritdoc/>
    public void Dispose() {
        ReleaseTargets();
        game.ReleaseContext();
        picture.Release();
        ReleaseLast();
        D3D.Release(ref noise); D3D.Release(ref sampler); D3D.Release(ref noDepth); D3D.Release(ref alpha); D3D.Release(ref replace); D3D.Release(ref raster);
        D3D.Release(ref liquidConstants); D3D.Release(ref moodConstants); D3D.Release(ref roomConstants); D3D.Release(ref pieces); D3D.Release(ref layout);
        D3D.Release(ref liquidPs); D3D.Release(ref liquidVs); D3D.Release(ref moodPs); D3D.Release(ref moodVs); D3D.Release(ref roomPs); D3D.Release(ref roomVs);
        D3D.Release(ref device);
    }
}
