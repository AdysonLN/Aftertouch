using System;
using System.Numerics;
using System.Runtime.InteropServices;
using TerraFX.Interop.DirectX;
using static TerraFX.Interop.DirectX.D3D11_BIND_FLAG;
using static TerraFX.Interop.DirectX.DXGI_FORMAT;

namespace Aftertouch.Render;

/// <summary>What the scene was at places round one on the screen: <see cref="DepthProbe.Side"/> each way, from the top left.</summary>
public sealed class DepthPatch {
    private readonly Vector3?[] places = new Vector3?[DepthProbe.Side * DepthProbe.Side];

    internal unsafe DepthPatch(in DepthProbe.Question asked, byte* rows, uint pitch) {
        Centre = asked.Centre / asked.Screen;
        const int side = DepthProbe.Side;
        for(var y = 0; y < side; y++) for(var x = 0; x < side; x++) {
            var depth = ((float*)(rows + y * (long)pitch))[x];
            var pixel = asked.Centre + (new Vector2(x + 0.5f, y + 0.5f) / side * 2f - Vector2.One) * asked.Radius;
            pixel = new Vector2(MathF.Floor(pixel.X), MathF.Floor(pixel.Y));
            if(pixel.X < 0 || pixel.Y < 0 || pixel.X >= asked.Screen.X || pixel.Y >= asked.Screen.Y) continue;
            // (the middle of the texel that was read: below the screen's resolution that's not the pixel's own)
            var texel = (pixel + new Vector2(0.5f)) * asked.Texels;
            var on = new Vector2(MathF.Floor(texel.X) + 0.5f, MathF.Floor(texel.Y) + 0.5f) / asked.Texels / asked.Screen;
            var p = Vector4.Transform(new Vector4(on.X * 2f - 1f, 1f - on.Y * 2f, depth, 1f), asked.Back);
            var off = new Vector3(p.X, p.Y, p.Z) / p.W;
            if(float.IsFinite(off.LengthSquared()) && off.LengthSquared() < DepthProbe.Furthest * DepthProbe.Furthest) places[y * side + x] = asked.Near + off;
        }
    }

    /// <summary>The place on the screen it was asked at, 0 to 1 each way.</summary>
    public Vector2 Centre { get; }

    /// <summary>Where in the world the scene is there. Null: off the screen, or nothing there but sky.</summary>
    public Vector3? this[int x, int y] => places[y * DepthProbe.Side + x];
}

/// <summary>
/// Tells where in the world the scene is under a place on the screen: anything that's drawn, whether it can be walked into or not.
/// The answer comes a few frames later, so the graphics card is never waited for.
/// <para>As with <see cref="OverlayRenderer"/>: make it on a worker thread, and never run its other methods at the same time as
/// each other.</para>
/// </summary>
public sealed unsafe class DepthProbe : IDisposable {
    /// <summary>How many places are read each way.</summary>
    public const int Side = 32;
    internal const float Furthest = 500f;                     // (metres: beyond that it's the sky)
    private const int Waiting = 4;                           // (asked at most before the first is answered)
    private const int Pause = 500;                           // (milliseconds without a question: what was asked before is of no use now)

    private ID3D11Device* device;
    private GameViews game;
    private ID3D11VertexShader* vs;
    private ID3D11PixelShader* ps;
    private ID3D11Buffer* constants;
    private ID3D11RasterizerState* raster;
    private ID3D11BlendState* replace;
    private ID3D11DepthStencilState* noDepth;
    private ID3D11Texture2D* small;
    private ID3D11RenderTargetView* smallView;
    private readonly nint[] answers = new nint[Waiting];     // (ID3D11Texture2D*)
    private readonly Question[] questions = new Question[Waiting];
    private int first, asked;                                // (the oldest that isn't answered, and how many aren't)
    private long askedAt;                                    // (the last one)

    [StructLayout(LayoutKind.Sequential)]
    private struct Constants {
        public Vector2 Centre;
        public float Radius, Side;
        public Vector2 Screen, Texels;
    }

    internal struct Question {
        public Vector2 Centre, Screen, Texels;
        public float Radius;
        public Vector3 Near;
        public Matrix4x4 Back;
    }

    /// <param name="device">The game's device.</param>
    public DepthProbe(ID3D11Device* device) {
        if(device == null) throw new ArgumentNullException(nameof(device));
        device->AddRef();
        this.device = device;
        game = new GameViews(device);
        try {
            vs = D3D.VertexShader(device, "ProbeVS", out _);
            ps = D3D.PixelShader(device, "ProbePS");
            constants = D3D.Constants(device, sizeof(Constants));
            raster = D3D.BothSides(device);
            replace = D3D.Replace(device);
            noDepth = D3D.DepthState(device, false, D3D11_COMPARISON_FUNC.D3D11_COMPARISON_ALWAYS);
            var desc = new D3D11_TEXTURE2D_DESC {
                Width = Side, Height = Side, MipLevels = 1, ArraySize = 1, Format = DXGI_FORMAT_R32_FLOAT, SampleDesc = new DXGI_SAMPLE_DESC(1, 0),
                BindFlags = (uint)D3D11_BIND_RENDER_TARGET,
            };
            ID3D11Texture2D* texture;
            D3D.Check(device->CreateTexture2D(&desc, null, &texture), "create the probe's target");
            small = texture;
            ID3D11RenderTargetView* view;
            D3D.Check(device->CreateRenderTargetView((ID3D11Resource*)texture, null, &view), "create a view of the probe's target");
            smallView = view;
            desc.BindFlags = 0;
            desc.Usage = D3D11_USAGE.D3D11_USAGE_STAGING;
            desc.CPUAccessFlags = (uint)D3D11_CPU_ACCESS_FLAG.D3D11_CPU_ACCESS_READ;
            for(var i = 0; i < Waiting; i++) {
                D3D.Check(device->CreateTexture2D(&desc, null, &texture), "create the probe's answer");
                answers[i] = (nint)texture;
            }
            Rehearse();
        } catch {
            Dispose();
            throw;
        }
    }

    /// <summary>Asks for it. The context's state is left as it was, but for unordered access views at the output stage. False: there's no
    /// depth to read, or too many answers are still to come.</summary>
    /// <param name="immediate">The game's immediate context, on the thread the game uses it from.</param>
    /// <param name="sceneDepth">The scene's depth.</param>
    /// <param name="sceneSize">The part of the depth texture the scene was drawn to (smaller when the game renders below
    /// the screen's resolution). Zero: all of it.</param>
    /// <param name="screen">The screen's size in pixels.</param>
    /// <param name="centre">Where on it, in pixels.</param>
    /// <param name="radius">How far round there, in pixels.</param>
    /// <param name="near">A place in the world somewhere near, such as the character's: the answer is the more exact for it.</param>
    /// <param name="viewProjection">The game camera's view and projection, of this frame.</param>
    public bool Ask(ID3D11DeviceContext* immediate, ID3D11Texture2D* sceneDepth, Vector2 sceneSize, Vector2 screen, Vector2 centre, float radius, Vector3 near, in Matrix4x4 viewProjection) {
        ObjectDisposedException.ThrowIf(device == null, this);
        ForgetOld();
        if(asked == Waiting || !(screen.X >= 1f && screen.Y >= 1f) || !Matrix4x4.Invert(Matrix4x4.CreateTranslation(near) * viewProjection, out var back)) return false;
        var scene = game.SceneDepth(sceneDepth, out var sceneTexture);
        if(scene == null) return false;
        var texels = GameViews.TexelsPerPixel(sceneSize, sceneTexture, screen);
        var values = new Constants { Centre = centre, Radius = radius, Side = Side, Screen = screen, Texels = texels };
        var slot = (first + asked) % Waiting;
        var c = game.Context(immediate);
        SavedState.Take(c, out var saved);
        var textures = SavedTextures.Take(c);
        try {
            saved.ClearInterfering(c);
            var context = (ID3D11DeviceContext*)c;
            D3D.Write(context, constants, &values, sizeof(Constants));
            var target = smallView;
            context->OMSetRenderTargets(1, &target, null);
            context->OMSetDepthStencilState(noDepth, 0);
            context->OMSetBlendState(replace, null, uint.MaxValue);
            context->RSSetState(raster);
            var viewport = new D3D11_VIEWPORT(0, 0, Side, Side, 0, 1);
            context->RSSetViewports(1, &viewport);
            context->IASetPrimitiveTopology(D3D_PRIMITIVE_TOPOLOGY.D3D_PRIMITIVE_TOPOLOGY_TRIANGLELIST);
            context->IASetInputLayout(null);
            context->VSSetShader(vs, null, 0);
            context->PSSetShader(ps, null, 0);
            var buffer = constants;
            context->PSSetConstantBuffers(0, 1, &buffer);
            context->PSSetShaderResources(0, 1, &scene);
            context->Draw(3, 0);
            ID3D11ShaderResourceView* none = null;
            context->PSSetShaderResources(0, 1, &none);
            context->CopyResource((ID3D11Resource*)answers[slot], (ID3D11Resource*)small);
        } finally {
            saved.Restore(c);
            textures.Restore(c);
        }
        questions[slot] = new Question { Centre = centre, Screen = screen, Texels = texels, Radius = radius, Near = near, Back = back };
        asked++;
        askedAt = Environment.TickCount64;
        return true;
    }

    /// <summary>Asked before a pause: where things were then. By the time since the last question, not each one's age - at a
    /// few frames a second they're all old.</summary>
    private void ForgetOld() {
        if(asked > 0 && Environment.TickCount64 - askedAt > Pause) first = asked = 0;
    }

    /// <summary>As <see cref="OverlayRenderer"/>'s: asked once here, so the first real question has nothing to compile.</summary>
    private void Rehearse() {
        ID3D11DeviceContext* context = null;
        ID3D11Texture2D* screen = null, depth = null;
        try {
            D3D.RehearsalStage(device, &context, &screen, &depth);
            for(var i = 0; i < 2; i++) Ask(context, depth, Vector2.Zero, new Vector2(16), new Vector2(8), 4f, Vector3.Zero, Matrix4x4.CreatePerspectiveFieldOfView(1f, 1f, 0.1f, 100f));
        } finally {
            first = asked = 0;                               // (never sent to the card: no answer comes)
            ReleaseTargets();
            game.ReleaseContext();
            D3D.Release(ref depth);
            D3D.Release(ref screen);
            D3D.Release(ref context);
        }
    }

    /// <summary>The newest answer that's come. Null: none since the last time. After half a second without a question, what was
    /// asked before is never answered.</summary>
    /// <param name="immediate">As <see cref="Ask"/>'s.</param>
    public DepthPatch? Read(ID3D11DeviceContext* immediate) {
        ObjectDisposedException.ThrowIf(device == null, this);
        ForgetOld();
        DepthPatch? newest = null;
        while(asked > 0) {
            var answer = (ID3D11Resource*)answers[first];
            D3D11_MAPPED_SUBRESOURCE map;
            var result = immediate->Map(answer, 0, D3D11_MAP.D3D11_MAP_READ, (uint)D3D11_MAP_FLAG.D3D11_MAP_FLAG_DO_NOT_WAIT, &map);
            if(result == DXGI.DXGI_ERROR_WAS_STILL_DRAWING) break;
            D3D.Check(result, "read the probe's answer");
            newest = new DepthPatch(questions[first], (byte*)map.pData, map.RowPitch);
            immediate->Unmap(answer, 0);
            first = (first + 1) % Waiting;
            asked--;
        }
        return newest;
    }

    /// <summary>Lets go of the game's textures. Call it before ResizeBuffers. Answers on their way still come.</summary>
    public void ReleaseTargets() => game.ReleaseTargets();

    /// <inheritdoc/>
    public void Dispose() {
        ReleaseTargets();
        game.ReleaseContext();
        for(var i = 0; i < Waiting; i++) {
            var answer = (ID3D11Texture2D*)answers[i];
            D3D.Release(ref answer);
            answers[i] = 0;
        }
        first = asked = 0;
        D3D.Release(ref smallView); D3D.Release(ref small);
        D3D.Release(ref noDepth); D3D.Release(ref replace); D3D.Release(ref raster); D3D.Release(ref constants);
        D3D.Release(ref ps); D3D.Release(ref vs);
        D3D.Release(ref device);
    }
}
