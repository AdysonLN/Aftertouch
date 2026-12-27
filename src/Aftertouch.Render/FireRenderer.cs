using System;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.InteropServices;
using TerraFX.Interop.DirectX;
using static TerraFX.Interop.DirectX.D3D11_BIND_FLAG;

namespace Aftertouch.Render;

/// <summary>What a <see cref="FireBurst"/> is.</summary>
public enum FireKind {
    /// <summary>All of its sparks at once, every way.</summary>
    Burst,
    /// <summary>Sparks for as long as it goes, out of one place, in a cone.</summary>
    Stream,
    /// <summary>The sparks a rocket leaves behind on its way up.</summary>
    Comet,
    /// <summary>A burst that makes a picture: each spark to its own place on a <see cref="FireFrame.Forms">form</see>.</summary>
    Shape,
    /// <summary>No spark: a round light on the air.</summary>
    Glow,
}

/// <summary>One burst or stream of sparks. The card works out where each of them is from <see cref="Age"/> alone, nothing's kept.</summary>
[StructLayout(LayoutKind.Sequential)]
public struct FireBurst {
    /// <summary>Where, round the frame's anchor.</summary>
    public Vector3 At;
    /// <summary>Seconds since it began.</summary>
    public float Age;
    /// <summary>Which way it goes. A shape: which way it faces.</summary>
    public Vector3 Axis;
    private float kind;
    /// <summary>How fast what a stream comes out of moves. A comet: how it swerves. A shape: which way is its right.</summary>
    public Vector3 Side;
    /// <summary>A number of its own, 0 to 50, so that no two are alike.</summary>
    public float Own;
    /// <summary>Its colour, 0 to 1 each: light on light, so no dark ones.</summary>
    public Vector3 First;
    /// <summary>How bright: 1 is usual.</summary>
    public float Strength;
    /// <summary>...and the colour its sparks turn to, at that share of their life (over 1: never).</summary>
    public Vector3 Then;
    /// <inheritdoc cref="Then"/>
    public float Turns;
    /// <summary>How fast sparks leave, how much the air slows them, how hard they fall, how unlike each other they are. (A comet: seconds up, -, -, metres up.)</summary>
    public float Speed, Drag, Falls, Unlike;
    /// <summary>How long one lasts, how unlike they are in that, how many seconds of its way its tail shows, half how thick it is (metres).</summary>
    public float Lasts, LastsUnlike, Tail, Thick;
    /// <summary>Twinkling, 0 to 1. How many sparks there are at a time. A stream's cone, as a cosine (a shape: which form). When a stream lets go of no more.</summary>
    public float Twinkle, Many, Cone, Until;
    /// <summary>A snap as each goes out; how much its tail glitters; how wide the light round it is, in its own thickness; a shape: how many places its form has.</summary>
    public float Pops, Glitter, Halo, Places;

    /// <summary>What it is.</summary>
    public FireKind Kind {
        readonly get => (FireKind)kind;
        set => kind = (float)value;
    }
}

/// <summary>Light on what stands there. At: round the anchor. Reach: how far it goes. Colour: how much brighter it makes things right by it.</summary>
public readonly record struct FireGlare(Vector3 At, float Reach, Vector3 Colour);

/// <summary>What to draw, and from where it's seen.</summary>
public readonly ref struct FireFrame {
    /// <summary>In any order. Kind by kind it's one draw each.</summary>
    public required ReadOnlySpan<FireBurst> Bursts { get; init; }
    /// <summary>Their light on the scene. Only the strongest <see cref="FireRenderer.GlaresMost"/> are drawn.</summary>
    public ReadOnlySpan<FireGlare> Glares { get; init; }
    /// <summary>What shapes are made of: places round the middle, within 1 of it. At most <see cref="FireRenderer.PlacesMost"/> each. Kept on the card for as long as the array's the same one.</summary>
    public ReadOnlySpan<Vector2[]> Forms { get; init; }
    /// <summary>What their places are round, in the world.</summary>
    public required Vector3 Anchor { get; init; }
    /// <summary>The game camera's view and projection.</summary>
    public required Matrix4x4 ViewProjection { get; init; }
    /// <summary>Seconds, from any start: what makes them twinkle.</summary>
    public required float Time { get; init; }
}

/// <summary>
/// Draws fireworks into the finished scene: thousands of sparks, each worked out on the card, and their light on what stands round them.
/// <para>As with <see cref="OverlayRenderer"/>: make it on a worker thread, and never run <see cref="Draw"/>,
/// <see cref="ReleaseTargets"/> and <see cref="Dispose"/> at the same time as each other.</para>
/// </summary>
public sealed unsafe class FireRenderer : IDisposable {
    /// <summary>The most places a form has.</summary>
    public const int PlacesMost = 128;
    /// <summary>The most lights on the scene in one frame.</summary>
    public const int GlaresMost = 8;
    private const int FormsKept = 12, SparkCorners = 6 + 6 * 6;    // (a head, a tail of six pieces: Fire.hlsl)
    private ID3D11Device* device;
    private GameViews game;
    private ID3D11VertexShader* sparkVs, glowVs, lightVs;
    private ID3D11PixelShader* sparkPs, glowPs, lightPs;
    private ID3D11Buffer* frameValues, burstValues, lightValues;
    private readonly List<(Vector2[] Of, nint Buffer)> forms = new();
    private ID3D11RasterizerState* raster;
    private ID3D11BlendState* add, brighten;
    private ID3D11DepthStencilState* noDepth;

    [StructLayout(LayoutKind.Sequential)]
    private struct FrameValues {
        public Matrix4x4 ViewProjection;
        public Vector4 Anchor, Eye, Depth, Screen, RayX, RayY, RayZ;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct LightValues {
        public fixed float At[GlaresMost * 4];
        public fixed float Tint[GlaresMost * 4];
    }

    /// <param name="device">The game's device.</param>
    public FireRenderer(ID3D11Device* device) {
        if(device == null) throw new ArgumentNullException(nameof(device));
        device->AddRef();
        this.device = device;
        game = new GameViews(device);
        try {
            sparkVs = D3D.VertexShader(device, "FireVS", out _);
            sparkPs = D3D.PixelShader(device, "FirePS");
            glowVs = D3D.VertexShader(device, "FireGlowVS", out _);
            glowPs = D3D.PixelShader(device, "FireGlowPS");
            lightVs = D3D.VertexShader(device, "FireLightVS", out _);
            lightPs = D3D.PixelShader(device, "FireLightPS");
            raster = D3D.BothSides(device);
            add = Blend(device, D3D11_BLEND.D3D11_BLEND_ONE);
            brighten = Blend(device, D3D11_BLEND.D3D11_BLEND_DEST_COLOR);
            noDepth = D3D.DepthState(device, false, D3D11_COMPARISON_FUNC.D3D11_COMPARISON_ALWAYS);
            frameValues = D3D.Constants(device, sizeof(FrameValues));
            burstValues = D3D.Constants(device, sizeof(FireBurst));
            lightValues = D3D.Constants(device, sizeof(LightValues));
            Rehearse();
        } catch {
            Dispose();
            throw;
        }
    }

    /// <summary>The last <see cref="Draw"/> could tell what the scene hides. Without that nothing's lit up either.</summary>
    public bool HasSceneDepth { get; private set; }

    /// <summary>Draws them onto the backbuffer. The context's state is left as it was, but for unordered access views at
    /// the output stage. False: nothing to draw, or a backbuffer it can't draw to.</summary>
    /// <param name="immediate">The game's immediate context, on the thread the game uses it from.</param>
    /// <param name="backbuffer">What to draw onto.</param>
    /// <param name="sceneDepth">The scene's depth, or null: then nothing hides them.</param>
    /// <param name="sceneSize">The part of the depth texture the scene was drawn to (smaller when the game renders below
    /// the screen's resolution). Zero: all of it.</param>
    /// <param name="frame">What to draw.</param>
    public bool Draw(ID3D11DeviceContext* immediate, ID3D11Texture2D* backbuffer, ID3D11Texture2D* sceneDepth, Vector2 sceneSize, in FireFrame frame) {
        ObjectDisposedException.ThrowIf(device == null, this);
        if(frame.Bursts.IsEmpty) return false;
        D3D11_TEXTURE2D_DESC back;
        backbuffer->GetDesc(&back);
        if(back.Width == 0 || back.Height == 0 || back.SampleDesc.Count != 1) return false;
        if(!Projection.TryDistance(frame.ViewProjection, frame.Anchor, out var a, out var b) || !Projection.TryRays(frame.ViewProjection, out var eye, out var x, out var y, out var z)) return false;

        var target = game.Backbuffer(backbuffer);
        var scene = game.SceneDepth(sceneDepth, out var sceneTexture);
        HasSceneDepth = scene != null;
        var screen = new Vector2(back.Width, back.Height);
        var values = new FrameValues {
            ViewProjection = frame.ViewProjection,
            Anchor = new Vector4(frame.Anchor, frame.Time),
            Eye = new Vector4(eye - frame.Anchor, 2f * y.Length() / screen.Y),
            Depth = new Vector4(a, b, scene != null ? 1f : 0f, 0f),
            Screen = new Vector4(screen, GameViews.TexelsPerPixel(sceneSize, sceneTexture, screen).X, GameViews.TexelsPerPixel(sceneSize, sceneTexture, screen).Y),
            RayX = new Vector4(x, 0f), RayY = new Vector4(y, 0f), RayZ = new Vector4(z, 0f),
        };
        var c = game.Context(immediate);
        SavedState.Take(c, out var saved);
        var more = SavedValues.Take(c);
        try {
            saved.ClearInterfering(c);
            Record((ID3D11DeviceContext*)c, target, scene, screen, values, frame);
        } finally {
            saved.Restore(c);
            more.Restore(c);
        }
        return true;
    }

    /// <summary>Lets go of the game's textures. Call it before ResizeBuffers, which fails while anything holds the
    /// backbuffer. Everything else stays.</summary>
    public void ReleaseTargets() => game.ReleaseTargets();

    private void Record(ID3D11DeviceContext* c, ID3D11RenderTargetView* target, ID3D11ShaderResourceView* scene, Vector2 screen, in FrameValues values, in FireFrame frame) {
        fixed(FrameValues* data = &values) D3D.Write(c, frameValues, data, sizeof(FrameValues));
        c->OMSetRenderTargets(1, &target, null);
        c->OMSetDepthStencilState(noDepth, 0);
        c->RSSetState(raster);
        var viewport = new D3D11_VIEWPORT(0, 0, screen.X, screen.Y, 0, 1);
        c->RSSetViewports(1, &viewport);
        c->IASetPrimitiveTopology(D3D_PRIMITIVE_TOPOLOGY.D3D_PRIMITIVE_TOPOLOGY_TRIANGLELIST);
        c->IASetInputLayout(null);                             // (every corner's worked out from its number)
        c->PSSetShaderResources(0, 1, &scene);
        var buffer = frameValues;
        c->VSSetConstantBuffers(0, 1, &buffer);
        c->PSSetConstantBuffers(0, 1, &buffer);

        // ---- their light first, on the scene without them
        if(scene != null && WriteLights(c, frame.Glares)) {
            c->OMSetBlendState(brighten, null, uint.MaxValue);
            buffer = lightValues;
            c->PSSetConstantBuffers(3, 1, &buffer);
            c->VSSetShader(lightVs, null, 0);
            c->PSSetShader(lightPs, null, 0);
            c->DrawInstanced(3, 2, 0, 0);                       // (twice over: once more than doubles nothing)
        }

        // ---- sparks and glows
        c->OMSetBlendState(add, null, uint.MaxValue);
        buffer = burstValues;
        c->VSSetConstantBuffers(1, 1, &buffer);
        c->PSSetConstantBuffers(1, 1, &buffer);
        FireKind? on = null;
        foreach(ref readonly var burst in frame.Bursts) {
            var glow = burst.Kind == FireKind.Glow;
            if(on is not { } had || had == FireKind.Glow != glow) {
                c->VSSetShader(glow ? glowVs : sparkVs, null, 0);
                c->PSSetShader(glow ? glowPs : sparkPs, null, 0);
            }
            on = burst.Kind;
            if(burst.Kind == FireKind.Shape) {
                var which = (int)burst.Cone;
                if(which < 0 || which >= frame.Forms.Length || frame.Forms[which] is not { Length: > 0 and <= PlacesMost } form || burst.Places > form.Length) continue;
                var places = OnCard(form);
                c->VSSetConstantBuffers(2, 1, &places);
            }
            fixed(FireBurst* data = &burst) D3D.Write(c, burstValues, data, sizeof(FireBurst));
            if(glow) c->Draw(6, 0);
            else if(burst.Many >= 1f) c->DrawInstanced(SparkCorners, (uint)float.Min(burst.Many, 4000f), 0, 0);
        }
        // (let go of, before the game's targets come back)
        ID3D11ShaderResourceView* none = null;
        c->PSSetShaderResources(0, 1, &none);
    }

    /// <summary>The strongest of them. False: none.</summary>
    private bool WriteLights(ID3D11DeviceContext* c, ReadOnlySpan<FireGlare> all) {
        Span<int> best = stackalloc int[GlaresMost];
        var count = 0;
        static float Much(in FireGlare g) => (g.Colour.X + g.Colour.Y + g.Colour.Z) * g.Reach;
        for(var i = 0; i < all.Length; i++) {
            if(!(Much(all[i]) > 0.02f)) continue;
            var at = count < GlaresMost ? count++ : Much(all[i]) > Much(all[best[GlaresMost - 1]]) ? GlaresMost - 1 : -1;
            if(at < 0) continue;
            for(; at > 0 && Much(all[best[at - 1]]) < Much(all[i]); at--) best[at] = best[at - 1];
            best[at] = i;
        }
        if(count == 0) return false;
        LightValues values = default;
        for(var i = 0; i < GlaresMost; i++) {
            values.At[i * 4 + 3] = 1f;                         // (no light: nothing to it, but nothing divided by nothing either)
            if(i >= count) continue;
            ref readonly var g = ref all[best[i]];
            (values.At[i * 4], values.At[i * 4 + 1], values.At[i * 4 + 2], values.At[i * 4 + 3]) = (g.At.X, g.At.Y, g.At.Z, g.Reach);
            (values.Tint[i * 4], values.Tint[i * 4 + 1], values.Tint[i * 4 + 2]) = (g.Colour.X, g.Colour.Y, g.Colour.Z);
        }
        D3D.Write(c, lightValues, &values, sizeof(LightValues));
        return true;
    }

    /// <summary>A form's places on the card: sent once.</summary>
    private ID3D11Buffer* OnCard(Vector2[] form) {
        for(var i = 0; i < forms.Count; i++) if(ReferenceEquals(forms[i].Of, form)) return (ID3D11Buffer*)forms[i].Buffer;
        if(forms.Count >= FormsKept) {
            ((ID3D11Buffer*)forms[0].Buffer)->Release();
            forms.RemoveAt(0);
        }
        var places = stackalloc Vector2[PlacesMost];
        for(var i = 0; i < PlacesMost; i++) places[i] = i < form.Length ? form[i] : Vector2.Zero;
        var made = D3D.Immutable(device, places, PlacesMost * sizeof(Vector2), D3D11_BIND_CONSTANT_BUFFER);
        forms.Add((form, (nint)made));
        return made;
    }

    /// <summary>What's drawn is added to what's there - by itself, or as many times what's there. The screen's alpha stays.</summary>
    private static ID3D11BlendState* Blend(ID3D11Device* device, D3D11_BLEND by) {
        var desc = new D3D11_BLEND_DESC();
        desc.RenderTarget[0] = new D3D11_RENDER_TARGET_BLEND_DESC {
            BlendEnable = true, SrcBlend = by, DestBlend = D3D11_BLEND.D3D11_BLEND_ONE, BlendOp = D3D11_BLEND_OP.D3D11_BLEND_OP_ADD,
            SrcBlendAlpha = D3D11_BLEND.D3D11_BLEND_ZERO, DestBlendAlpha = D3D11_BLEND.D3D11_BLEND_ONE, BlendOpAlpha = D3D11_BLEND_OP.D3D11_BLEND_OP_ADD, RenderTargetWriteMask = 7,
        };
        ID3D11BlendState* state;
        D3D.Check(device->CreateBlendState(&desc, &state), "create the blend state");
        return state;
    }

    /// <summary>As <see cref="OverlayRenderer"/>'s: everything run once here, so the first real frame has nothing to compile.</summary>
    private void Rehearse() {
        ID3D11DeviceContext* context = null;
        ID3D11Texture2D* screen = null, depth = null;
        try {
            D3D.RehearsalStage(device, &context, &screen, &depth);
            var one = new FireBurst { Axis = Vector3.UnitY, Side = Vector3.UnitX, First = Vector3.One, Then = Vector3.One, Strength = 1f, Turns = 2f, Age = 0.5f, Speed = 1f, Drag = 1f, Lasts = 2f, Tail = 0.2f, Thick = 0.1f, Many = 4f, Halo = 2f, Until = 9f, Unlike = 0.1f };
            ReadOnlySpan<FireBurst> all = [one, one with { Kind = FireKind.Stream }, one with { Kind = FireKind.Comet }, one with { Kind = FireKind.Shape, Places = 2f }, one with { Kind = FireKind.Glow }];
            ReadOnlySpan<FireGlare> glares = [new FireGlare(Vector3.Zero, 5f, Vector3.One)];
            Vector2[][] some = [[Vector2.UnitX, Vector2.UnitY]];
            Draw(context, screen, depth, Vector2.Zero, new FireFrame {
                Bursts = all, Glares = glares, Forms = some, Anchor = Vector3.Zero, Time = 1f,
                ViewProjection = Matrix4x4.CreateLookAt(new Vector3(0, 0, 5), Vector3.Zero, Vector3.UnitY) * Matrix4x4.CreatePerspectiveFieldOfView(1f, 1f, 0.1f, 100f),
            });
        } finally {
            ReleaseTargets();
            game.ReleaseContext();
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
        foreach(var (_, buffer) in forms) ((ID3D11Buffer*)buffer)->Release();
        forms.Clear();
        D3D.Release(ref noDepth); D3D.Release(ref brighten); D3D.Release(ref add); D3D.Release(ref raster);
        D3D.Release(ref lightValues); D3D.Release(ref burstValues); D3D.Release(ref frameValues);
        D3D.Release(ref lightPs); D3D.Release(ref glowPs); D3D.Release(ref sparkPs);
        D3D.Release(ref lightVs); D3D.Release(ref glowVs); D3D.Release(ref sparkVs);
        D3D.Release(ref device);
    }

    /// <summary>The constant buffers it changes besides what <see cref="SavedState"/> covers. Only on the stack: it holds references until <see cref="Restore"/>.</summary>
    private struct SavedValues {
        private ID3D11Buffer* vs2, ps1, ps2, ps3;
        private uint vsFirst, vsCount, psFirst1, psFirst2, psFirst3, psCount1, psCount2, psCount3;

        public static SavedValues Take(ID3D11DeviceContext1* c) {
            var s = default(SavedValues);
            c->VSGetConstantBuffers1(2, 1, &s.vs2, &s.vsFirst, &s.vsCount);
            // (three fields in a row, as the call fills them)
            c->PSGetConstantBuffers1(1, 3, &s.ps1, &s.psFirst1, &s.psCount1);
            return s;
        }

        public void Restore(ID3D11DeviceContext1* c) {
            fixed(SavedValues* s = &this) {
                c->VSSetConstantBuffers1(2, 1, &s->vs2, &s->vsFirst, &s->vsCount);
                c->PSSetConstantBuffers1(1, 3, &s->ps1, &s->psFirst1, &s->psCount1);
            }
            D3D.Release(ref vs2); D3D.Release(ref ps1); D3D.Release(ref ps2); D3D.Release(ref ps3);
        }
    }
}
