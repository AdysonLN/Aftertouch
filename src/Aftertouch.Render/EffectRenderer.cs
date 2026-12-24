using System;
using System.Numerics;
using System.Runtime.InteropServices;
using TerraFX.Interop.DirectX;
using static TerraFX.Interop.DirectX.D3D11_BIND_FLAG;
using static TerraFX.Interop.DirectX.DXGI_FORMAT;

namespace Aftertouch.Render;

/// <summary>What to draw, and from where it's seen.</summary>
public readonly ref struct EffectFrame {
    /// <summary>The sprites, from the furthest to the nearest. No more than <see cref="EffectRenderer.Capacity"/>.</summary>
    public required ReadOnlySpan<EffectSprite> Sprites { get; init; }
    /// <summary>What the sprites' places are round, in the world.</summary>
    public required Vector3 Anchor { get; init; }
    /// <summary>The game camera's view and projection.</summary>
    public required Matrix4x4 ViewProjection { get; init; }
    /// <summary>Seconds, from any start: what makes them move. Wrap it now and then, a float loses its fractions.</summary>
    public required float Time { get; init; }
}

/// <summary>
/// Draws small effects - smoke, a flame and its glow, sparks, poured liquid - into the finished scene, all in one draw.
/// They are soft where they touch the scene and hidden behind it, and smoke is as light as the picture round it.
/// <para>As with <see cref="OverlayRenderer"/>: make it on a worker thread, and never run <see cref="Draw"/>,
/// <see cref="ReleaseTargets"/> and <see cref="Dispose"/> at the same time as each other.</para>
/// </summary>
public sealed unsafe class EffectRenderer : IDisposable {
    private ID3D11Device* device;
    private GameViews game;
    private ID3D11VertexShader* vs;
    private ID3D11PixelShader* ps;
    private ID3D11InputLayout* layout;
    private ID3D11Buffer* sprites, constants;
    private ID3D11ShaderResourceView* atlas;
    private PictureCopy picture;
    private ID3D11RasterizerState* raster;
    private ID3D11BlendState* alpha;
    private ID3D11DepthStencilState* noDepth;
    private ID3D11SamplerState* sampler;

    [StructLayout(LayoutKind.Sequential)]
    private struct FrameConstants {
        public Matrix4x4 ViewProjection;
        public Vector4 Anchor, Right, Up, Depth, Screen;
    }

    /// <param name="device">The game's device.</param>
    /// <param name="atlas">Sixteen pictures of smoke, four by four, one byte of thickness for each pixel. Then the same at half
    /// the size, and so on, for as many sizes as there are. The pictures also stir each other and the flame, so they
    /// should be soft and not empty.</param>
    /// <param name="atlasSize">The whole atlas' width and height in pixels, a power of two.</param>
    /// <param name="capacity">The most sprites in one frame.</param>
    public EffectRenderer(ID3D11Device* device, ReadOnlySpan<byte> atlas, int atlasSize, int capacity) {
        if(device == null) throw new ArgumentNullException(nameof(device));
        ArgumentOutOfRangeException.ThrowIfLessThan(capacity, 1);
        if(atlasSize < 4 || !BitOperations.IsPow2(atlasSize)) throw new ArgumentException("Needs to be a power of two.", nameof(atlasSize));
        var levels = Levels(atlas.Length, atlasSize);
        Capacity = capacity;
        device->AddRef();
        this.device = device;
        game = new GameViews(device);
        picture = new PictureCopy(device);
        try {
            MakeShaders();
            MakeAtlas(atlas, atlasSize, levels);
            raster = D3D.BothSides(device);
            alpha = D3D.AlphaBlend(device);
            noDepth = D3D.DepthState(device, false, D3D11_COMPARISON_FUNC.D3D11_COMPARISON_ALWAYS);
            constants = D3D.Constants(device, sizeof(FrameConstants));
            sprites = D3D.Instances(device, capacity, sizeof(EffectSprite));
            Rehearse();
        } catch {
            Dispose();
            throw;
        }
    }

    /// <summary>The most sprites in one frame.</summary>
    public int Capacity { get; }

    /// <summary>The last <see cref="Draw"/> could tell what the scene hides.</summary>
    public bool HasSceneDepth { get; private set; }

    /// <summary>The last <see cref="Draw"/> copied the screen, to light its sprites by.</summary>
    internal bool CopiedPicture { get; private set; }

    /// <summary>Draws them onto the backbuffer. The context's state is left as it was, but for unordered access views at
    /// the output stage. False: nothing to draw, or a backbuffer it can't draw to.</summary>
    /// <param name="immediate">The game's immediate context, on the thread the game uses it from.</param>
    /// <param name="backbuffer">What to draw onto.</param>
    /// <param name="sceneDepth">The scene's depth, or null: then nothing hides them.</param>
    /// <param name="sceneSize">The part of the depth texture the scene was drawn to (smaller when the game renders below
    /// the screen's resolution). Zero: all of it.</param>
    /// <param name="frame">What to draw.</param>
    public bool Draw(ID3D11DeviceContext* immediate, ID3D11Texture2D* backbuffer, ID3D11Texture2D* sceneDepth, Vector2 sceneSize, in EffectFrame frame) {
        ObjectDisposedException.ThrowIf(device == null, this);
        if(frame.Sprites.Length > Capacity) throw new ArgumentException($"{frame.Sprites.Length} sprites, with room for {Capacity}.", nameof(frame));
        if(frame.Sprites.IsEmpty) return false;
        D3D11_TEXTURE2D_DESC back;
        backbuffer->GetDesc(&back);
        if(back.Width == 0 || back.Height == 0 || back.SampleDesc.Count != 1) return false;
        if(!Projection.TryDistance(frame.ViewProjection, frame.Anchor, out var a, out var b)) return false;

        var target = game.Backbuffer(backbuffer);
        var scene = game.SceneDepth(sceneDepth, out var sceneTexture);
        HasSceneDepth = scene != null;
        // (a copy of the whole screen and all its smaller sizes: nearly all the cost of a few sprites, so only for those that use it)
        var lit = TakesLight(frame.Sprites) && picture.Fit(back);
        CopiedPicture = lit;
        var screen = new Vector2(back.Width, back.Height);
        var texels = GameViews.TexelsPerPixel(sceneSize, sceneTexture, screen);
        var m = frame.ViewProjection;
        var values = new FrameConstants {
            ViewProjection = m,
            Anchor = new Vector4(frame.Anchor, frame.Time),
            Right = new Vector4(Projection.Right(m), 0f),
            Up = new Vector4(Projection.Up(m), 0f),
            Depth = new Vector4(a, b, scene != null ? 1f : 0f, 0.8f),
            Screen = new Vector4(lit ? 1f : 0f, 0f, texels.X, texels.Y),
        };

        var c = game.Context(immediate);
        SavedState.Take(c, out var saved);
        var textures = SavedTextures.Take(c);
        try {
            saved.ClearInterfering(c);
            Record((ID3D11DeviceContext*)c, backbuffer, target, scene, lit, screen, values, frame.Sprites);
        } finally {
            saved.Restore(c);
            textures.Restore(c);
        }
        return true;
    }

    /// <summary>Lets go of the game's textures. Call it before ResizeBuffers, which fails while anything holds the
    /// backbuffer. Everything else stays.</summary>
    public void ReleaseTargets() => game.ReleaseTargets();

    /// <summary>Whether any of them is as light as the picture round it. Flames, jets, their glow and sparks shine by themselves.</summary>
    private static bool TakesLight(ReadOnlySpan<EffectSprite> sprites) {
        foreach(ref readonly var sprite in sprites)
            if(sprite.Kind is not (EffectKind.Flame or EffectKind.Jet or EffectKind.Glow or EffectKind.Spark)) return true;
        return false;
    }

    private void Record(ID3D11DeviceContext* c, ID3D11Texture2D* backbuffer, ID3D11RenderTargetView* target, ID3D11ShaderResourceView* scene, bool lit,
        Vector2 screen, in FrameConstants values, ReadOnlySpan<EffectSprite> all) {
        if(lit) picture.Take(c, backbuffer);                 // (blurred by its own smaller sizes: how light it is round each sprite)
        fixed(EffectSprite* data = all) D3D.Write(c, sprites, data, all.Length * sizeof(EffectSprite));
        fixed(FrameConstants* data = &values) D3D.Write(c, constants, data, sizeof(FrameConstants));

        c->OMSetRenderTargets(1, &target, null);
        c->OMSetDepthStencilState(noDepth, 0);
        c->OMSetBlendState(alpha, null, uint.MaxValue);
        c->RSSetState(raster);
        var viewport = new D3D11_VIEWPORT(0, 0, screen.X, screen.Y, 0, 1);
        c->RSSetViewports(1, &viewport);
        c->IASetPrimitiveTopology(D3D_PRIMITIVE_TOPOLOGY.D3D_PRIMITIVE_TOPOLOGY_TRIANGLELIST);
        c->IASetInputLayout(layout);
        var buffer = sprites;
        uint stride = (uint)sizeof(EffectSprite), offset = 0;
        c->IASetVertexBuffers(0, 1, &buffer, &stride, &offset);
        c->VSSetShader(vs, null, 0);
        c->PSSetShader(ps, null, 0);
        buffer = constants;
        c->VSSetConstantBuffers(0, 1, &buffer);
        c->PSSetConstantBuffers(0, 1, &buffer);
        var views = stackalloc ID3D11ShaderResourceView*[] { atlas, scene, lit ? picture.View : null };
        c->VSSetShaderResources(0, 3, views);
        c->PSSetShaderResources(0, 3, views);
        var sample = sampler;
        c->VSSetSamplers(0, 1, &sample);
        c->PSSetSamplers(0, 1, &sample);
        c->DrawInstanced(6, (uint)all.Length, 0, 0);
        // (let go of, before the game's targets come back)
        views[0] = views[1] = views[2] = null;
        c->VSSetShaderResources(0, 3, views);
        c->PSSetShaderResources(0, 3, views);
    }

    private static int Levels(int bytes, int size) {
        var levels = 0;
        for(var side = size; side > 0 && bytes > 0; side >>= 1) {
            bytes -= side * side;
            levels++;
        }
        return bytes == 0 && levels > 0 ? levels : throw new ArgumentException($"Not a whole number of sizes, from {size} down.", "atlas");
    }

    private void MakeAtlas(ReadOnlySpan<byte> pixels, int size, int levels) {
        ID3D11Texture2D* texture = null;
        try {
            fixed(byte* data = pixels) {
                var each = stackalloc D3D11_SUBRESOURCE_DATA[levels];
                var at = data;
                for(var l = 0; l < levels; l++) {
                    var side = size >> l;
                    each[l] = new() { pSysMem = at, SysMemPitch = (uint)side };
                    at += side * side;
                }
                var desc = new D3D11_TEXTURE2D_DESC {
                    Width = (uint)size, Height = (uint)size, MipLevels = (uint)levels, ArraySize = 1, Format = DXGI_FORMAT_R8_UNORM,
                    SampleDesc = new DXGI_SAMPLE_DESC(1, 0), Usage = D3D11_USAGE.D3D11_USAGE_IMMUTABLE, BindFlags = (uint)D3D11_BIND_SHADER_RESOURCE,
                };
                D3D.Check(device->CreateTexture2D(&desc, each, &texture), "create the atlas");
            }
            ID3D11ShaderResourceView* view;
            D3D.Check(device->CreateShaderResourceView((ID3D11Resource*)texture, null, &view), "create the atlas' view");
            atlas = view;
        } finally { D3D.Release(ref texture); }
    }

    private void MakeShaders() {
        vs = D3D.VertexShader(device, "EffectVS", out var code);
        layout = D3D.SpriteLayout(device, code);
        ps = D3D.PixelShader(device, "EffectPS");
        sampler = D3D.LinearSampler(device);
    }

    /// <summary>As <see cref="OverlayRenderer"/>'s: everything run once here, so the first real frame has nothing to compile.</summary>
    private void Rehearse() {
        ID3D11DeviceContext* context = null;
        ID3D11Texture2D* screen = null, depth = null;
        try {
            D3D.RehearsalStage(device, &context, &screen, &depth);
            var one = new EffectSprite { Size = 0.1f, Strength = 1f, Stretch = 1f, Light = 1f };
            for(var i = 0; i < 2; i++)
                Draw(context, screen, depth, Vector2.Zero, new EffectFrame {
                    Sprites = new ReadOnlySpan<EffectSprite>(in one), Anchor = Vector3.Zero, Time = i,
                    ViewProjection = Matrix4x4.CreateLookAt(new Vector3(0, 0, 5), Vector3.Zero, Vector3.UnitY) * Matrix4x4.CreatePerspectiveFieldOfView(1f, 1f, 0.1f, 100f),
                });
        } finally {
            ReleaseTargets();
            game.ReleaseContext();
            HasSceneDepth = CopiedPicture = false;
            D3D.Release(ref depth);
            D3D.Release(ref screen);
            D3D.Release(ref context);
        }
    }

    /// <inheritdoc/>
    public void Dispose() {
        ReleaseTargets();
        game.ReleaseContext();
        D3D.Release(ref sampler); D3D.Release(ref noDepth); D3D.Release(ref alpha); D3D.Release(ref raster);
        picture.Release();
        D3D.Release(ref atlas);
        D3D.Release(ref constants); D3D.Release(ref sprites);
        D3D.Release(ref layout); D3D.Release(ref ps); D3D.Release(ref vs);
        D3D.Release(ref device);
    }
}
