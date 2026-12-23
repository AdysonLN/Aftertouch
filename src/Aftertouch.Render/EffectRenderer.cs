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
    private ID3D11ShaderResourceView* atlas, picture;
    private ID3D11Texture2D* pictureTexture;
    private (uint Width, uint Height, DXGI_FORMAT Format) pictureOf;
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
        try {
            MakeShaders();
            MakeAtlas(atlas, atlasSize, levels);
            raster = D3D.BothSides(device);
            alpha = D3D.AlphaBlend(device);
            noDepth = D3D.DepthState(device, false, D3D11_COMPARISON_FUNC.D3D11_COMPARISON_ALWAYS);
            constants = D3D.Constants(device, sizeof(FrameConstants));
            var desc = new D3D11_BUFFER_DESC {
                ByteWidth = checked((uint)(capacity * sizeof(EffectSprite))), Usage = D3D11_USAGE.D3D11_USAGE_DYNAMIC,
                BindFlags = (uint)D3D11_BIND_VERTEX_BUFFER, CPUAccessFlags = (uint)D3D11_CPU_ACCESS_FLAG.D3D11_CPU_ACCESS_WRITE,
            };
            ID3D11Buffer* buffer;
            D3D.Check(device->CreateBuffer(&desc, null, &buffer), "create the sprites' buffer");
            sprites = buffer;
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
        if(!TryDistance(frame.ViewProjection, frame.Anchor, out var a, out var b)) return false;

        var target = game.Backbuffer(backbuffer);
        var scene = game.SceneDepth(sceneDepth, out var sceneTexture);
        HasSceneDepth = scene != null;
        // (a copy of the whole screen and all its smaller sizes: nearly all the cost of a few sprites, so only for those that use it)
        var lit = TakesLight(frame.Sprites) && MakePicture(back);
        CopiedPicture = lit;
        var screen = new Vector2(back.Width, back.Height);
        var texels = GameViews.TexelsPerPixel(sceneSize, sceneTexture, screen);
        var m = frame.ViewProjection;
        var values = new FrameConstants {
            ViewProjection = m,
            Anchor = new Vector4(frame.Anchor, frame.Time),
            Right = new Vector4(Direction(new Vector3(m.M11, m.M21, m.M31), Vector3.UnitX), 0f),
            Up = new Vector4(Direction(new Vector3(m.M12, m.M22, m.M32), Vector3.UnitY), 0f),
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

    /// <summary>Whether any of them is as light as the picture round it. Flames, their glow and sparks shine by themselves.</summary>
    private static bool TakesLight(ReadOnlySpan<EffectSprite> sprites) {
        foreach(ref readonly var sprite in sprites)
            if(sprite.Kind is not (EffectKind.Flame or EffectKind.Glow or EffectKind.Spark)) return true;
        return false;
    }

    /// <summary>How to get from depth to distance: depth = a + b / distance.</summary>
    private static bool TryDistance(in Matrix4x4 m, Vector3 anchor, out float a, out float b) {
        a = b = 0f;
        var ahead = Direction(new Vector3(m.M14, m.M24, m.M34), Vector3.UnitZ);
        var here = Vector4.Transform(new Vector4(anchor, 1f), m);
        var near = Vector4.Transform(new Vector4(anchor + ahead * (1f - here.W), 1f), m);
        var far = Vector4.Transform(new Vector4(anchor + ahead * (4f - here.W), 1f), m);
        if(!(near.W > 0.01f && far.W > 0.01f && MathF.Abs(near.W - far.W) > 0.01f)) return false;
        b = (near.Z / near.W - far.Z / far.W) / (1f / near.W - 1f / far.W);
        a = near.Z / near.W - b / near.W;
        return float.IsFinite(a + b);
    }

    private static Vector3 Direction(Vector3 v, Vector3 otherwise) {
        var length = v.Length();
        return length > 1e-6f ? v / length : otherwise;
    }

    private void Record(ID3D11DeviceContext* c, ID3D11Texture2D* backbuffer, ID3D11RenderTargetView* target, ID3D11ShaderResourceView* scene, bool lit,
        Vector2 screen, in FrameConstants values, ReadOnlySpan<EffectSprite> all) {
        if(lit) {
            // (the picture so far, blurred by its own smaller sizes: how light it is round each sprite)
            c->CopySubresourceRegion((ID3D11Resource*)pictureTexture, 0, 0, 0, 0, (ID3D11Resource*)backbuffer, 0, null);
            c->GenerateMips(picture);
        }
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
        var views = stackalloc ID3D11ShaderResourceView*[] { atlas, scene, lit ? picture : null };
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

    /// <summary>Room for the picture so far and every smaller size of it. False: not with this format, so all is lit the same.</summary>
    private bool MakePicture(in D3D11_TEXTURE2D_DESC back) {
        var wanted = (back.Width, back.Height, back.Format);
        if(pictureOf == wanted) return picture != null;
        D3D.Release(ref picture);
        D3D.Release(ref pictureTexture);
        pictureOf = wanted;
        var desc = new D3D11_TEXTURE2D_DESC {
            Width = back.Width, Height = back.Height, MipLevels = 0, ArraySize = 1, Format = back.Format, SampleDesc = new DXGI_SAMPLE_DESC(1, 0),
            Usage = D3D11_USAGE.D3D11_USAGE_DEFAULT, BindFlags = (uint)(D3D11_BIND_RENDER_TARGET | D3D11_BIND_SHADER_RESOURCE),
            MiscFlags = (uint)D3D11_RESOURCE_MISC_FLAG.D3D11_RESOURCE_MISC_GENERATE_MIPS,
        };
        ID3D11Texture2D* texture = null;
        if(device->CreateTexture2D(&desc, null, &texture).FAILED) return false;
        ID3D11ShaderResourceView* view = null;
        if(device->CreateShaderResourceView((ID3D11Resource*)texture, null, &view).FAILED) {
            D3D.Release(ref texture);
            return false;
        }
        pictureTexture = texture;
        picture = view;
        return true;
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
        var code = D3D.Shader("EffectVS");
        fixed(byte* bytes = code, position = "POSITION\0"u8, other = "TEXCOORD\0"u8) {
            ID3D11VertexShader* shader;
            D3D.Check(device->CreateVertexShader(bytes, (nuint)code.Length, null, &shader), "create the effects' vertex shader");
            vs = shader;
            const D3D11_INPUT_CLASSIFICATION each = D3D11_INPUT_CLASSIFICATION.D3D11_INPUT_PER_INSTANCE_DATA;
            var elements = stackalloc D3D11_INPUT_ELEMENT_DESC[] {
                new() { SemanticName = (sbyte*)position, Format = DXGI_FORMAT_R32G32B32_FLOAT, InputSlotClass = each, InstanceDataStepRate = 1 },
                new() { SemanticName = (sbyte*)other, Format = DXGI_FORMAT_R32_FLOAT, AlignedByteOffset = 12, InputSlotClass = each, InstanceDataStepRate = 1 },
                new() { SemanticName = (sbyte*)other, SemanticIndex = 1, Format = DXGI_FORMAT_R32G32B32A32_FLOAT, AlignedByteOffset = 16, InputSlotClass = each, InstanceDataStepRate = 1 },
                new() { SemanticName = (sbyte*)other, SemanticIndex = 2, Format = DXGI_FORMAT_R32G32B32A32_FLOAT, AlignedByteOffset = 32, InputSlotClass = each, InstanceDataStepRate = 1 },
            };
            ID3D11InputLayout* input;
            D3D.Check(device->CreateInputLayout(elements, 4, bytes, (nuint)code.Length, &input), "create the sprites' layout");
            layout = input;
        }
        ps = D3D.PixelShader(device, "EffectPS");
        var desc = new D3D11_SAMPLER_DESC {
            Filter = D3D11_FILTER.D3D11_FILTER_MIN_MAG_MIP_LINEAR, AddressU = D3D11_TEXTURE_ADDRESS_MODE.D3D11_TEXTURE_ADDRESS_CLAMP,
            AddressV = D3D11_TEXTURE_ADDRESS_MODE.D3D11_TEXTURE_ADDRESS_CLAMP, AddressW = D3D11_TEXTURE_ADDRESS_MODE.D3D11_TEXTURE_ADDRESS_CLAMP,
            ComparisonFunc = D3D11_COMPARISON_FUNC.D3D11_COMPARISON_NEVER, MaxLOD = float.MaxValue,
        };
        ID3D11SamplerState* state;
        D3D.Check(device->CreateSamplerState(&desc, &state), "create the effects' sampler");
        sampler = state;
    }

    /// <summary>As <see cref="OverlayRenderer"/>'s: everything run once here, so the first real frame has nothing to compile.</summary>
    private void Rehearse() {
        ID3D11DeviceContext* context = null;
        ID3D11Texture2D* screen = null, depth = null;
        try {
            D3D.Check(device->CreateDeferredContext(0, &context), "create a context to rehearse on");
            var desc = new D3D11_TEXTURE2D_DESC {
                Width = 16, Height = 16, MipLevels = 1, ArraySize = 1, Format = DXGI_FORMAT_R8G8B8A8_UNORM,
                SampleDesc = new DXGI_SAMPLE_DESC(1, 0), BindFlags = (uint)D3D11_BIND_RENDER_TARGET,
            };
            D3D.Check(device->CreateTexture2D(&desc, null, &screen), "create a screen to rehearse on");
            desc.Format = DXGI_FORMAT_R24G8_TYPELESS;
            desc.BindFlags = (uint)(D3D11_BIND_DEPTH_STENCIL | D3D11_BIND_SHADER_RESOURCE);
            D3D.Check(device->CreateTexture2D(&desc, null, &depth), "create a depth to rehearse with");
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
        D3D.Release(ref picture); D3D.Release(ref pictureTexture); D3D.Release(ref atlas);
        pictureOf = default;
        D3D.Release(ref constants); D3D.Release(ref sprites);
        D3D.Release(ref layout); D3D.Release(ref ps); D3D.Release(ref vs);
        D3D.Release(ref device);
    }
}
