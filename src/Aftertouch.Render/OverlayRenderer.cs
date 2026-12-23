using System;
using System.Numerics;
using System.Runtime.InteropServices;
using TerraFX.Interop.DirectX;
using TerraFX.Interop.Windows;
using static TerraFX.Interop.DirectX.D3D11_BIND_FLAG;
using static TerraFX.Interop.DirectX.DXGI_FORMAT;

namespace Aftertouch.Render;

/// <summary>What to draw, and from where it's seen.</summary>
public readonly record struct OverlayFrame {
    /// <summary>The mesh.</summary>
    public required SkinnedMesh Mesh { get; init; }
    /// <summary>One matrix for each of the mesh's bones, from the rest pose to the world round <see cref="Anchor"/>. Give
    /// a new array for a new pose, and never change one that was given: the same array means the same pose, which costs
    /// next to nothing.</summary>
    public required Matrix4x4[] Bones { get; init; }
    /// <summary>Change it when the next pose shouldn't be eased into from the last one (another actor, a redraw).</summary>
    public int Generation { get; init; }
    /// <summary>Where the mesh is in the world. This one isn't eased.</summary>
    public required Vector3 Anchor { get; init; }
    /// <summary>Colour and opacity.</summary>
    public required Vector4 Tint { get; init; }
    /// <summary>The game camera's view and projection.</summary>
    public required Matrix4x4 ViewProjection { get; init; }
    /// <summary>Where the camera is.</summary>
    public required Vector3 Camera { get; init; }
    /// <summary>Now, from <see cref="System.Diagnostics.Stopwatch.GetTimestamp"/>.</summary>
    public required long Time { get; init; }
}

/// <summary>
/// Draws a skinned, see-through mesh into the finished scene: hidden where the scene is in front of it, and one even layer
/// where the mesh overlaps itself. It is drawn small into a tile of its own first, then blended onto the screen.
/// <para>Making one is slow (shaders, textures, code compiled for the first time): do that on a worker thread and start
/// drawing once it's there. <see cref="Draw"/>, <see cref="ReleaseTargets"/> and <see cref="Dispose"/> must not run at
/// the same time as each other.</para>
/// </summary>
public sealed unsafe class OverlayRenderer : IDisposable {
    private const int TileSize = 384;
    private PoseBlend blend = new();
    private ID3D11Device* device;
    private ID3D11DeviceContext1* immediate1;
    private ID3D11DeviceContext* immediateSeen;
    private ID3D11VertexShader* skinVs, compositeVs;
    private ID3D11PixelShader* meshPs, compositePs;
    private ID3D11InputLayout* layout;
    private ID3D11Buffer* frameConstants, boneConstants;
    private ID3D11RenderTargetView* tileTarget;
    private ID3D11ShaderResourceView* tileView;
    private ID3D11DepthStencilView* tileDepth;
    private ID3D11DepthStencilState* forwardDepth, reversedDepth, noDepth;
    private ID3D11RasterizerState* raster;
    private ID3D11BlendState* alpha;
    private ID3D11SamplerState* sampler;
    // (each view keeps its texture alive, so the address can't come to mean another one - until ReleaseTargets)
    private ID3D11Texture2D* backbufferSeen, sceneDepthSeen;
    private ID3D11RenderTargetView* backbufferView;
    private ID3D11ShaderResourceView* sceneDepthView;
    private bool bonesSent;

    [StructLayout(LayoutKind.Sequential)]
    private struct FrameConstants {
        public Matrix4x4 LocalToClip;
        public Vector4 SceneTexel, SceneLimitAndUv, Style, Bias, Tint;
    }

    /// <param name="device">The game's device.</param>
    public OverlayRenderer(ID3D11Device* device) {
        if(device == null) throw new ArgumentNullException(nameof(device));
        device->AddRef();
        this.device = device;
        try {
            MakeShaders();
            MakeStates();
            MakeTile();
            frameConstants = D3D.Constants(device, sizeof(FrameConstants));
            boneConstants = D3D.Constants(device, SkinnedMesh.MaxBones * 3 * sizeof(Vector4));
            Rehearse();
        } catch {
            Dispose();
            throw;
        }
    }

    /// <summary>The last <see cref="Draw"/> could tell what the scene hides.</summary>
    public bool HasSceneDepth { get; private set; }

    /// <summary>Draws it onto the backbuffer. The context's state is left as it was, but for unordered access views at
    /// the output stage. False: nothing to see (off the screen, behind the camera), or a backbuffer it can't draw to.</summary>
    /// <param name="immediate">The game's immediate context, on the thread the game uses it from.</param>
    /// <param name="backbuffer">What to draw onto.</param>
    /// <param name="sceneDepth">The scene's depth, or null: then nothing hides the mesh.</param>
    /// <param name="sceneSize">The part of the depth texture the scene was drawn to (smaller when the game renders below
    /// the screen's resolution). Zero: all of it.</param>
    /// <param name="frame">What to draw.</param>
    public bool Draw(ID3D11DeviceContext* immediate, ID3D11Texture2D* backbuffer, ID3D11Texture2D* sceneDepth, Vector2 sceneSize, in OverlayFrame frame) {
        ObjectDisposedException.ThrowIf(device == null, this);
        if(frame.Bones.Length != frame.Mesh.BoneCount) throw new ArgumentException($"{frame.Bones.Length} bones for a mesh of {frame.Mesh.BoneCount}.", nameof(frame));
        D3D11_TEXTURE2D_DESC back;
        backbuffer->GetDesc(&back);
        if(back.Width == 0 || back.Height == 0 || back.SampleDesc.Count != 1) return false;

        if(blend.Advance(frame.Mesh, frame.Mesh.Bounds, frame.Bones, frame.Generation, frame.Time)) bonesSent = false;
        var screen = new Vector2(back.Width, back.Height);
        var localToClip = Matrix4x4.CreateTranslation(frame.Anchor) * frame.ViewProjection;
        if(!OverlayCrop.TryMake(localToClip, blend.Min, blend.Max, screen, out var crop)) return false;
        var toCamera = frame.Camera - frame.Anchor;
        var near = Vector4.Transform(new Vector4(toCamera * 0.1f, 1f), localToClip);
        var far = Vector4.Transform(new Vector4(toCamera * -0.1f, 1f), localToClip);
        if(!(near.W > 0f && far.W > 0f)) return false;
        var reversed = near.Z / near.W > far.Z / far.W;

        lock(frame.Mesh.Gate) {
            if(frame.Mesh.Vertices == null) return false;   // (disposed meanwhile)
            var target = BackbufferView(backbuffer);
            var scene = SceneDepthView(sceneDepth, out var sceneTexture);
            HasSceneDepth = scene != null;
            // supersample small silhouettes without filling the whole tile
            var tile = Vector2.Clamp(new Vector2(MathF.Ceiling(crop.Size.X * 1.5f), MathF.Ceiling(crop.Size.Y * 1.5f)), new Vector2(96), new Vector2(TileSize));
            var constants = ConstantsFor(frame, localToClip, crop, screen, tile, sceneSize, sceneTexture, scene != null, reversed, toCamera);

            var c = Immediate1(immediate);
            SavedState.Take(c, out var saved);
            try {
                saved.ClearInterfering(c);
                Record((ID3D11DeviceContext*)c, frame.Mesh, target, scene, constants, crop, tile, reversed);
            } finally { saved.Restore(c); }
        }
        return true;
    }

    /// <summary>Lets go of the game's textures. Call it before ResizeBuffers, which fails while anything holds the
    /// backbuffer. Everything else stays, so drawing goes on after a resize without a hitch.</summary>
    public void ReleaseTargets() {
        D3D.Release(ref backbufferView);
        D3D.Release(ref sceneDepthView);
        backbufferSeen = sceneDepthSeen = null;
    }

    /// <summary>Draws a little scene that is then thrown away, on a context of its own. .NET compiles code the first time
    /// it runs, and that took 5 to 10 ms out of the first real frame. This way it happens here, on the caller's worker.</summary>
    private void Rehearse() {
        ID3D11DeviceContext* context = null;
        ID3D11Texture2D* screen = null, depth = null;
        SkinnedMesh? mesh = null;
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
            var vertices = new SkinVertex[3];
            for(var i = 0; i < 3; i++) {
                vertices[i].RestA = new Vector3(i & 1, i >> 1, 0);
                vertices[i].WeightsA[0] = 1;
            }
            mesh = new SkinnedMesh(device, vertices, [0, 1, 2], 1);
            var passes = new ScenePasses();
            // (three frames: a first pose, one eased into, and one that stays)
            Matrix4x4[] first = [Matrix4x4.Identity], second = [Matrix4x4.Identity];
            for(var i = 0; i < 3; i++) {
                Draw(context, screen, depth, Vector2.Zero, new OverlayFrame {
                    Mesh = mesh, Bones = i == 0 ? first : second, Anchor = Vector3.Zero, Tint = Vector4.One, Camera = new Vector3(0, 0, 5), Time = i,
                    ViewProjection = Matrix4x4.CreateLookAt(new Vector3(0, 0, 5), Vector3.Zero, Vector3.UnitY) * Matrix4x4.CreatePerspectiveFieldOfView(1f, 1f, 0.1f, 100f),
                });
                var target = backbufferView;
                passes.Next(1, &target, tileDepth, depth, screen);
                passes.EndFrame();
            }
        } finally {
            ReleaseTargets();
            D3D.Release(ref immediate1);
            immediateSeen = null;
            blend = new PoseBlend();
            bonesSent = false;
            HasSceneDepth = false;
            mesh?.Dispose();
            D3D.Release(ref depth);
            D3D.Release(ref screen);
            D3D.Release(ref context);
        }
    }

    private static FrameConstants ConstantsFor(in OverlayFrame frame, in Matrix4x4 localToClip, OverlayCrop crop, Vector2 screen, Vector2 tile,
        Vector2 sceneSize, Vector2 sceneTexture, bool hasScene, bool reversed, Vector3 toCamera) {
        // from the screen to the crop: x' = x * scale + w * shift
        var scale = screen / crop.Size;
        var centre = (crop.From + crop.Size / 2f) / screen;
        var shift = new Vector2(1f - 2f * centre.X, 2f * centre.Y - 1f) * scale;
        var m = localToClip * new Matrix4x4(
            scale.X, 0, 0, 0,
            0, scale.Y, 0, 0,
            0, 0, 1, 0,
            shift.X, shift.Y, 0, 1);

        var used = new Vector2(sceneSize.X > 0 ? MathF.Min(sceneSize.X, sceneTexture.X) : sceneTexture.X, sceneSize.Y > 0 ? MathF.Min(sceneSize.Y, sceneTexture.Y) : sceneTexture.Y);
        var texels = used / screen;
        // 4 mm toward the camera, projected once here instead of for every pixel
        var length = toCamera.Length();
        var bias = length > 1e-6f ? Vector4.Transform(new Vector4(toCamera * (0.004f / length), 0f), localToClip) : Vector4.Zero;
        return new FrameConstants {
            LocalToClip = m,
            SceneTexel = new Vector4(crop.From * texels, crop.Size.X * texels.X / tile.X, crop.Size.Y * texels.Y / tile.Y),
            SceneLimitAndUv = new Vector4(MathF.Max(sceneTexture.X - 1, 0), MathF.Max(sceneTexture.Y - 1, 0), tile.X / TileSize, tile.Y / TileSize),
            Style = new Vector4(frame.Tint.W, hasScene ? 1f : 0f, reversed ? 1f : -1f, 0f),
            Bias = new Vector4(bias.Z, bias.W, 0f, 0f),
            Tint = frame.Tint,
        };
    }

    private void Record(ID3D11DeviceContext* c, SkinnedMesh mesh, ID3D11RenderTargetView* target, ID3D11ShaderResourceView* scene,
        in FrameConstants constants, OverlayCrop crop, Vector2 tile, bool reversed) {
        fixed(FrameConstants* data = &constants) Write(c, frameConstants, data, sizeof(FrameConstants));
        if(!bonesSent) SendBones(c);

        // the mesh, into the tile
        var tileOut = tileTarget;
        var clear = stackalloc float[] { constants.Tint.X, constants.Tint.Y, constants.Tint.Z, 0f };
        c->OMSetRenderTargets(1, &tileOut, tileDepth);
        c->ClearRenderTargetView(tileOut, clear);
        c->ClearDepthStencilView(tileDepth, (uint)D3D11_CLEAR_FLAG.D3D11_CLEAR_DEPTH, reversed ? 0f : 1f, 0);
        c->OMSetDepthStencilState(reversed ? reversedDepth : forwardDepth, 0);
        c->OMSetBlendState(null, null, uint.MaxValue);
        c->RSSetState(raster);
        var viewport = new D3D11_VIEWPORT(0, 0, tile.X, tile.Y, 0, 1);
        c->RSSetViewports(1, &viewport);
        c->IASetPrimitiveTopology(D3D_PRIMITIVE_TOPOLOGY.D3D_PRIMITIVE_TOPOLOGY_TRIANGLELIST);
        c->IASetInputLayout(layout);
        var vertices = mesh.Vertices;
        uint stride = (uint)sizeof(SkinVertex), offset = 0;
        c->IASetVertexBuffers(0, 1, &vertices, &stride, &offset);
        c->IASetIndexBuffer(mesh.Indices, DXGI_FORMAT_R32_UINT, 0);
        var buffers = stackalloc ID3D11Buffer*[] { frameConstants, boneConstants };
        c->VSSetShader(skinVs, null, 0);
        c->VSSetConstantBuffers(0, 2, buffers);
        c->PSSetShader(meshPs, null, 0);
        c->PSSetConstantBuffers(0, 1, buffers);
        c->PSSetShaderResources(0, 1, &scene);
        var sample = sampler;
        c->PSSetSamplers(0, 1, &sample);
        c->DrawIndexed((uint)mesh.IndexCount, 0, 0);

        // the tile, onto the screen
        c->OMSetRenderTargets(1, &target, null);
        c->OMSetDepthStencilState(noDepth, 0);
        c->OMSetBlendState(alpha, null, uint.MaxValue);
        viewport = new D3D11_VIEWPORT(crop.From.X, crop.From.Y, crop.Size.X, crop.Size.Y, 0, 1);
        c->RSSetViewports(1, &viewport);
        c->IASetInputLayout(null);
        c->VSSetShader(compositeVs, null, 0);
        c->PSSetShader(compositePs, null, 0);
        var image = tileView;
        c->PSSetShaderResources(0, 1, &image);
        c->Draw(3, 0);
        image = null;
        c->PSSetShaderResources(0, 1, &image);
    }

    private void SendBones(ID3D11DeviceContext* c) {
        D3D11_MAPPED_SUBRESOURCE map;
        D3D.Check(c->Map((ID3D11Resource*)boneConstants, 0, D3D11_MAP.D3D11_MAP_WRITE_DISCARD, 0, &map), "write the bones");
        // three rows each: how far along each axis, and where from
        var rows = (Vector4*)map.pData;
        foreach(ref readonly var m in blend.Bones) {
            var t = Matrix4x4.Transpose(m);
            rows[0] = t.X;
            rows[1] = t.Y;
            rows[2] = t.Z;
            rows += 3;
        }
        c->Unmap((ID3D11Resource*)boneConstants, 0);
        bonesSent = true;
    }

    private static void Write(ID3D11DeviceContext* c, ID3D11Buffer* buffer, void* data, int length) {
        D3D11_MAPPED_SUBRESOURCE map;
        D3D.Check(c->Map((ID3D11Resource*)buffer, 0, D3D11_MAP.D3D11_MAP_WRITE_DISCARD, 0, &map), "write the constants");
        Buffer.MemoryCopy(data, map.pData, length, length);
        c->Unmap((ID3D11Resource*)buffer, 0);
    }

    private ID3D11DeviceContext1* Immediate1(ID3D11DeviceContext* immediate) {
        if(immediateSeen == immediate) return immediate1;
        D3D.Release(ref immediate1);
        ID3D11DeviceContext1* c;
        D3D.Check(immediate->QueryInterface(Windows.__uuidof<ID3D11DeviceContext1>(), (void**)&c), "get D3D 11.1");
        immediateSeen = immediate;
        return immediate1 = c;
    }

    private ID3D11RenderTargetView* BackbufferView(ID3D11Texture2D* texture) {
        if(texture == backbufferSeen) return backbufferView;
        D3D.Release(ref backbufferView);
        backbufferSeen = null;
        ID3D11RenderTargetView* view;
        D3D.Check(device->CreateRenderTargetView((ID3D11Resource*)texture, null, &view), "create a view of the backbuffer");
        backbufferSeen = texture;
        return backbufferView = view;
    }

    private ID3D11ShaderResourceView* SceneDepthView(ID3D11Texture2D* texture, out Vector2 size) {
        size = default;
        if(texture == null) return null;
        D3D11_TEXTURE2D_DESC desc;
        texture->GetDesc(&desc);
        size = new Vector2(desc.Width, desc.Height);
        if(texture == sceneDepthSeen) return sceneDepthView;
        D3D.Release(ref sceneDepthView);
        sceneDepthSeen = null;
        var format = desc.Format switch {
            DXGI_FORMAT_R32_TYPELESS => DXGI_FORMAT_R32_FLOAT,
            DXGI_FORMAT_R24G8_TYPELESS => DXGI_FORMAT_R24_UNORM_X8_TYPELESS,
            DXGI_FORMAT_R32G8X24_TYPELESS => DXGI_FORMAT_R32_FLOAT_X8X24_TYPELESS,
            DXGI_FORMAT_R16_TYPELESS => DXGI_FORMAT_R16_UNORM,
            _ => DXGI_FORMAT_UNKNOWN,
        };
        if(format == DXGI_FORMAT_UNKNOWN || desc.SampleDesc.Count != 1 || (desc.BindFlags & (uint)D3D11_BIND_SHADER_RESOURCE) == 0) return null;
        var view = new D3D11_SHADER_RESOURCE_VIEW_DESC { Format = format, ViewDimension = D3D_SRV_DIMENSION.D3D_SRV_DIMENSION_TEXTURE2D };
        view.Texture2D.MipLevels = 1;
        ID3D11ShaderResourceView* made;
        if(device->CreateShaderResourceView((ID3D11Resource*)texture, &view, &made).FAILED) return null;
        sceneDepthSeen = texture;
        return sceneDepthView = made;
    }

    private void MakeTile() {
        ID3D11Texture2D* texture = null;
        try {
            var desc = new D3D11_TEXTURE2D_DESC {
                Width = TileSize, Height = TileSize, MipLevels = 1, ArraySize = 1, Format = DXGI_FORMAT_R8G8B8A8_UNORM,
                SampleDesc = new DXGI_SAMPLE_DESC(1, 0), Usage = D3D11_USAGE.D3D11_USAGE_DEFAULT, BindFlags = (uint)(D3D11_BIND_RENDER_TARGET | D3D11_BIND_SHADER_RESOURCE),
            };
            D3D.Check(device->CreateTexture2D(&desc, null, &texture), "create the overlay's texture");
            ID3D11RenderTargetView* target;
            D3D.Check(device->CreateRenderTargetView((ID3D11Resource*)texture, null, &target), "create the overlay's target");
            tileTarget = target;
            ID3D11ShaderResourceView* view;
            D3D.Check(device->CreateShaderResourceView((ID3D11Resource*)texture, null, &view), "create the overlay's view");
            tileView = view;
            D3D.Release(ref texture);

            desc.Format = DXGI_FORMAT_D32_FLOAT;
            desc.BindFlags = (uint)D3D11_BIND_DEPTH_STENCIL;
            D3D.Check(device->CreateTexture2D(&desc, null, &texture), "create the overlay's depth");
            ID3D11DepthStencilView* depth;
            D3D.Check(device->CreateDepthStencilView((ID3D11Resource*)texture, null, &depth), "create the overlay's depth view");
            tileDepth = depth;
        } finally { D3D.Release(ref texture); }
    }

    private void MakeStates() {
        var rasterDesc = new D3D11_RASTERIZER_DESC { FillMode = D3D11_FILL_MODE.D3D11_FILL_SOLID, CullMode = D3D11_CULL_MODE.D3D11_CULL_NONE, DepthClipEnable = true };
        ID3D11RasterizerState* rasterState;
        D3D.Check(device->CreateRasterizerState(&rasterDesc, &rasterState), "create the raster state");
        raster = rasterState;
        forwardDepth = DepthState(true, D3D11_COMPARISON_FUNC.D3D11_COMPARISON_LESS_EQUAL);
        reversedDepth = DepthState(true, D3D11_COMPARISON_FUNC.D3D11_COMPARISON_GREATER_EQUAL);
        noDepth = DepthState(false, D3D11_COMPARISON_FUNC.D3D11_COMPARISON_ALWAYS);

        var blendDesc = new D3D11_BLEND_DESC();
        blendDesc.RenderTarget[0] = new D3D11_RENDER_TARGET_BLEND_DESC {
            BlendEnable = true, SrcBlend = D3D11_BLEND.D3D11_BLEND_SRC_ALPHA, DestBlend = D3D11_BLEND.D3D11_BLEND_INV_SRC_ALPHA,
            BlendOp = D3D11_BLEND_OP.D3D11_BLEND_OP_ADD, SrcBlendAlpha = D3D11_BLEND.D3D11_BLEND_ONE,
            DestBlendAlpha = D3D11_BLEND.D3D11_BLEND_INV_SRC_ALPHA, BlendOpAlpha = D3D11_BLEND_OP.D3D11_BLEND_OP_ADD, RenderTargetWriteMask = 15,
        };
        ID3D11BlendState* blendState;
        D3D.Check(device->CreateBlendState(&blendDesc, &blendState), "create the blend state");
        alpha = blendState;

        var samplerDesc = new D3D11_SAMPLER_DESC {
            Filter = D3D11_FILTER.D3D11_FILTER_MIN_MAG_LINEAR_MIP_POINT, AddressU = D3D11_TEXTURE_ADDRESS_MODE.D3D11_TEXTURE_ADDRESS_CLAMP,
            AddressV = D3D11_TEXTURE_ADDRESS_MODE.D3D11_TEXTURE_ADDRESS_CLAMP, AddressW = D3D11_TEXTURE_ADDRESS_MODE.D3D11_TEXTURE_ADDRESS_CLAMP,
            ComparisonFunc = D3D11_COMPARISON_FUNC.D3D11_COMPARISON_NEVER,
        };
        ID3D11SamplerState* samplerState;
        D3D.Check(device->CreateSamplerState(&samplerDesc, &samplerState), "create the sampler");
        sampler = samplerState;
    }

    private ID3D11DepthStencilState* DepthState(bool enabled, D3D11_COMPARISON_FUNC comparison) {
        var keep = new D3D11_DEPTH_STENCILOP_DESC {
            StencilFailOp = D3D11_STENCIL_OP.D3D11_STENCIL_OP_KEEP, StencilDepthFailOp = D3D11_STENCIL_OP.D3D11_STENCIL_OP_KEEP,
            StencilPassOp = D3D11_STENCIL_OP.D3D11_STENCIL_OP_KEEP, StencilFunc = D3D11_COMPARISON_FUNC.D3D11_COMPARISON_ALWAYS,
        };
        var desc = new D3D11_DEPTH_STENCIL_DESC {
            DepthEnable = enabled, DepthWriteMask = enabled ? D3D11_DEPTH_WRITE_MASK.D3D11_DEPTH_WRITE_MASK_ALL : D3D11_DEPTH_WRITE_MASK.D3D11_DEPTH_WRITE_MASK_ZERO,
            DepthFunc = comparison, FrontFace = keep, BackFace = keep,
        };
        ID3D11DepthStencilState* state;
        D3D.Check(device->CreateDepthStencilState(&desc, &state), "create a depth state");
        return state;
    }

    private void MakeShaders() {
        ID3D11VertexShader* vs;
        var skin = D3D.Shader("SkinVS");
        fixed(byte* code = skin) {
            D3D.Check(device->CreateVertexShader(code, (nuint)skin.Length, null, &vs), "create the skinning shader");
            skinVs = vs;
            fixed(byte* position = "POSITION\0"u8, slots = "BLENDINDICES\0"u8, weight = "BLENDWEIGHT\0"u8, cut = "TEXCOORD\0"u8) {
                // SkinVertex: two ends of 52 bytes, then the cut and opacity
                var elements = stackalloc D3D11_INPUT_ELEMENT_DESC[11];
                var n = 0;
                for(var end = 0u; end < 2; end++) {
                    var at = end * 52;
                    elements[n++] = new() { SemanticName = (sbyte*)position, SemanticIndex = end, Format = DXGI_FORMAT_R32G32B32_FLOAT, AlignedByteOffset = at };
                    elements[n++] = new() { SemanticName = (sbyte*)slots, SemanticIndex = end * 2, Format = DXGI_FORMAT_R8G8B8A8_UINT, AlignedByteOffset = at + 12 };
                    elements[n++] = new() { SemanticName = (sbyte*)slots, SemanticIndex = end * 2 + 1, Format = DXGI_FORMAT_R8G8B8A8_UINT, AlignedByteOffset = at + 16 };
                    elements[n++] = new() { SemanticName = (sbyte*)weight, SemanticIndex = end * 2, Format = DXGI_FORMAT_R32G32B32A32_FLOAT, AlignedByteOffset = at + 20 };
                    elements[n++] = new() { SemanticName = (sbyte*)weight, SemanticIndex = end * 2 + 1, Format = DXGI_FORMAT_R32G32B32A32_FLOAT, AlignedByteOffset = at + 36 };
                }
                elements[n++] = new() { SemanticName = (sbyte*)cut, Format = DXGI_FORMAT_R32G32_FLOAT, AlignedByteOffset = 104 };
                ID3D11InputLayout* input;
                D3D.Check(device->CreateInputLayout(elements, (uint)n, code, (nuint)skin.Length, &input), "create the vertex layout");
                layout = input;
            }
        }
        var composite = D3D.Shader("CompositeVS");
        fixed(byte* code = composite) D3D.Check(device->CreateVertexShader(code, (nuint)composite.Length, null, &vs), "create the composite vertex shader");
        compositeVs = vs;
        meshPs = PixelShader("MeshPS");
        compositePs = PixelShader("CompositePS");
    }

    private ID3D11PixelShader* PixelShader(string name) {
        var bytes = D3D.Shader(name);
        ID3D11PixelShader* ps;
        fixed(byte* code = bytes) D3D.Check(device->CreatePixelShader(code, (nuint)bytes.Length, null, &ps), $"create the shader {name}");
        return ps;
    }

    /// <inheritdoc/>
    public void Dispose() {
        ReleaseTargets();
        D3D.Release(ref immediate1);
        immediateSeen = null;
        D3D.Release(ref sampler); D3D.Release(ref alpha); D3D.Release(ref raster);
        D3D.Release(ref noDepth); D3D.Release(ref reversedDepth); D3D.Release(ref forwardDepth);
        D3D.Release(ref tileDepth); D3D.Release(ref tileView); D3D.Release(ref tileTarget);
        D3D.Release(ref boneConstants); D3D.Release(ref frameConstants);
        D3D.Release(ref layout); D3D.Release(ref compositePs); D3D.Release(ref meshPs); D3D.Release(ref compositeVs); D3D.Release(ref skinVs);
        D3D.Release(ref device);
    }
}
