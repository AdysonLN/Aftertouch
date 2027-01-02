using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Numerics;
using System.Runtime.InteropServices;
using Aftertouch.Bench;
using Aftertouch.Render;
using TerraFX.Interop.DirectX;
using TerraFX.Interop.Windows;
using Xunit.Abstractions;

namespace Aftertouch.Tests;

/// <summary>By themselves, after all the others: what runs beside them would be in their times.</summary>
[CollectionDefinition(nameof(PerformanceTests), DisableParallelization = true)]
public sealed class Alone;

// What each renderer may cost. Not in milliseconds, which would only hold for one computer: next to a shader of our own that always
// does the same work, on the same device and in the same moment. WARP draws on the processor, so a shader that does twice as much
// takes twice as long here too. What it costs on a real card, bench\Run.ps1 tells.
[Collection(nameof(PerformanceTests))]
public sealed unsafe class PerformanceTests(ITestOutputHelper output) {
    private static readonly Vector3 Orange = new(0.9f, 0.4f, 0.1f);

    /// <summary>Everything that's drawn, each by its name.</summary>
    private sealed class Stage : IDisposable {
        public readonly World World;
        private readonly OverlayRenderer overlay;
        private readonly EffectRenderer effects;
        private readonly ScreenRenderer screen;
        private readonly FireRenderer fire;
        private readonly DepthProbe probe;
        private readonly SkinnedMesh mesh;
        private readonly Matrix4x4[] bones = [Matrix4x4.Identity];
        private readonly EffectSprite[] smoke = Sprites(EffectKind.Smoke, 0.3f), sparks = Sprites(EffectKind.Spark, 0.02f), bubbles = Sprites(EffectKind.Bubble, 0.15f);
        private readonly LiquidPiece[] stream = [LiquidPiece.Stream(new(0, 0.2f, 0), new(0, -0.2f, 0), 0.05f, 0.04f, 0.05f, 0.15f, 1f, Orange)];
        private readonly FireBurst[] bursts = [.. Enumerable.Range(0, 4).Select(i => new FireBurst {
            Axis = Vector3.UnitY, Own = i, First = Orange, Then = Vector3.One, Turns = 2f, Strength = 1f, Age = 0.5f, Lasts = 2f, Tail = 0.1f, Thick = 0.01f, Halo = 2f, Speed = 0.5f, Drag = 1f, Many = 500f, Until = 9f,
        })];
        private readonly FireGlare[] glares = [.. Enumerable.Range(0, FireRenderer.GlaresMost).Select(i => new FireGlare(new(0.1f * i, 0, 0), 2f, Vector3.One))];
        private float time = 1f;

        public Stage(int width, int height) {
            World = new World(true, 2f, width, height);
            overlay = new OverlayRenderer(World.Device);
            effects = new EffectRenderer(World.Device, Enumerable.Repeat((byte)200, 64 * 64).ToArray(), 64, 16);
            screen = new ScreenRenderer(World.Device, 4);
            fire = new FireRenderer(World.Device);
            probe = new DepthProbe(World.Device);
            var vertices = new SkinVertex[4];
            for(var i = 0; i < 4; i++) {
                vertices[i].RestA = new Vector3((i & 1) - 0.5f, (i >> 1) - 0.5f, 0) * 0.5f;
                vertices[i].WeightsA[0] = 1;
                vertices[i].Opacity = 1;
            }
            mesh = new SkinnedMesh(World.Device, vertices, [0, 1, 2, 1, 3, 2], 1);
        }

        private static EffectSprite[] Sprites(EffectKind kind, float size) =>
            [.. Enumerable.Range(0, 8).Select(i => new EffectSprite { Kind = kind, At = new(0.05f * i - 0.2f, 0, 0), Size = size, Strength = 1, Stretch = 1, Light = 1, Own = i })];

        public void Scene() => World.GameBefore(World.DepthAt(1f));

        public bool Draw(string what) {
            time += 1 / 60f;
            var seen = World.ViewProjection;
            return what switch {
                "overlay" => overlay.Draw(World.Context, World.Backbuffer, World.Depth, Vector2.Zero, new OverlayFrame {
                    Mesh = mesh, Bones = bones, Anchor = World.Anchor, Tint = World.Tint, ViewProjection = seen, Camera = World.Camera, Time = (long)(time * Stopwatch.Frequency),
                }),
                "line" => overlay.Draw(World.Context, World.Backbuffer, World.Depth, Vector2.Zero, new OverlayFrame {
                    Mesh = mesh, Bones = bones, Anchor = World.Anchor, Tint = World.Tint, Line = 4, ViewProjection = seen, Camera = World.Camera, Time = (long)(time * Stopwatch.Frequency),
                }),
                "smoke" => Effects(smoke),
                "sparks" => Effects(sparks),
                "bubbles" => Effects(bubbles),
                "liquid" => screen.Draw(World.Context, World.Backbuffer, World.Depth, Vector2.Zero, new LiquidFrame { Pieces = stream, Anchor = World.Anchor, ViewProjection = seen, Time = time }),
                "drunk" => Mood(new() { Drunk = 0.8f, Time = time, Focus = 2f, Near = World.Anchor, ViewProjection = seen }),
                "high" => Mood(new() { High = 0.8f, Time = time, Focus = 2f, Near = World.Anchor, ViewProjection = seen }),
                "coffee" => Mood(new() { Sharp = 0.8f, Dart = 0.8f, Smear = 0.5f, Thump = 0.8f, Ring = 0.3f, Rays = 0.8f, Scrawl = 0.8f, Twitch = 0.8f, Time = time, Focus = 2f, Near = World.Anchor, ViewProjection = seen }),
                "fainting" => Mood(new() { Blur = 0.8f, Dark = 0.5f, Time = time, Focus = 2f, Near = World.Anchor, ViewProjection = seen }),
                "under water" => Room(new() {
                    ViewProjection = seen, Eye = World.Camera, At = World.Camera - Vector3.UnitY * 0.64f, Turn = Quaternion.CreateFromAxisAngle(Vector3.UnitX, -MathF.PI / 2), Scale = 1,
                    Shape = new(3.03f, 1.73f, 1.7f, 0), Level = new(1.09f, 0.03f, 0.1f, 0), Colour = new(0.2f, 0.55f, 0.75f, 0.55f), Time = time,
                }),
                "steam" => Room(new() {
                    ViewProjection = seen, Eye = World.Camera, At = World.Camera - Vector3.UnitY, Turn = Quaternion.CreateFromAxisAngle(Vector3.UnitX, -MathF.PI / 2), Scale = 1, Steams = true,
                    Shape = new(2f, 3f, 1f, 0), Level = new(1f, 0.5f, 0, 0), Colour = new(0.8f, 0.8f, 0.8f, 0.6f), Drops = 0.5f, Time = time,
                }),
                "fireworks" => Fire(default),
                "fireworks' light" => Fire(glares),
                "probe" => probe.Ask(World.Context, World.Depth, Vector2.Zero, new(World.Width, World.Height), new(World.Width / 2, World.Height / 2), 20f, World.Anchor, seen) | probe.Read(World.Context) is { },
                _ => throw new ArgumentException(what),
            };
        }

        private bool Effects(EffectSprite[] sprites) => effects.Draw(World.Context, World.Backbuffer, World.Depth, Vector2.Zero, new EffectFrame { Sprites = sprites, Anchor = World.Anchor, ViewProjection = World.ViewProjection, Time = time });
        private bool Mood(in MoodFrame frame) => screen.Draw(World.Context, World.Backbuffer, World.Depth, Vector2.Zero, frame);
        private bool Room(in RoomFrame frame) => screen.Draw(World.Context, World.Backbuffer, World.Depth, Vector2.Zero, frame);
        private bool Fire(ReadOnlySpan<FireGlare> light) => fire.Draw(World.Context, World.Backbuffer, World.Depth, Vector2.Zero, new FireFrame { Bursts = bursts, Glares = light, Anchor = World.Anchor, ViewProjection = World.ViewProjection, Time = time });

        public void Dispose() {
            World.Context->ClearState();
            mesh.Dispose(); probe.Dispose(); fire.Dispose(); screen.Dispose(); effects.Dispose(); overlay.Dispose(); World.Dispose();
        }
    }

    /// <summary>What they're measured by: a screen full of sums that never change.</summary>
    private sealed class Yardstick : IDisposable {
        private const string Code = """
            float4 VS(uint id : SV_VertexID) : SV_Position { return float4(id == 2 ? 3 : -1, id == 1 ? 3 : -1, 0, 1); }
            float4 PS(float4 at : SV_Position) : SV_Target { float a = at.x * .01; [loop] for(int i = 0; i < 64; i++) a = frac(sin(a + at.y * .01) * 1.7 + a * .3); return a; }
            """;
        private readonly World world;
        private readonly ID3D11VertexShader* vs;
        private readonly ID3D11PixelShader* ps;
        private readonly ID3D11RenderTargetView* target;

        public Yardstick(World world) {
            this.world = world;
            byte[] vertex = GameState.Compile("VS", "vs_5_0", Code), pixel = GameState.Compile("PS", "ps_5_0", Code);
            fixed(byte* code = vertex) fixed(ID3D11VertexShader** made = &vs) Marshal.ThrowExceptionForHR(world.Device->CreateVertexShader(code, (nuint)vertex.Length, null, made));
            fixed(byte* code = pixel) fixed(ID3D11PixelShader** made = &ps) Marshal.ThrowExceptionForHR(world.Device->CreatePixelShader(code, (nuint)pixel.Length, null, made));
            fixed(ID3D11RenderTargetView** made = &target) Marshal.ThrowExceptionForHR(world.Device->CreateRenderTargetView((ID3D11Resource*)world.Backbuffer, null, made));
        }

        public void Draw() {
            var c = world.Context;
            var on = target;
            var viewport = new D3D11_VIEWPORT(0, 0, world.Width, world.Height, 0, 1);
            c->ClearState();
            c->OMSetRenderTargets(1, &on, null);
            c->RSSetViewports(1, &viewport);
            c->IASetPrimitiveTopology(D3D_PRIMITIVE_TOPOLOGY.D3D_PRIMITIVE_TOPOLOGY_TRIANGLELIST);
            c->VSSetShader(vs, null, 0);
            c->PSSetShader(ps, null, 0);
            c->Draw(3, 0);
        }

        public void Dispose() { world.Context->ClearState(); target->Release(); ps->Release(); vs->Release(); }
    }

    /// <summary>Each with the most it may cost, in yardsticks: about 1.4 times the most it did on 2027-01-02, so that twice the work never fits. Something that's
    /// meant to cost more gets a new number here, in the same commit, where it's seen.</summary>
    private static readonly (string What, double Most)[] Limits = [
        ("overlay", 0.07), ("line", 0.12), ("smoke", 0.6), ("sparks", 0.04), ("bubbles", 0.6), ("liquid", 0.16), ("drunk", 0.75), ("high", 1.25), ("coffee", 2.1), ("fainting", 1.5),
        ("under water", 1.7), ("steam", 2), ("fireworks", 1.2), ("fireworks' light", 1.45), ("probe", 0.04),
    ];
    /// <summary>The most any of them may keep the game's thread, in microseconds. They take 20 to 110: far more is a wait for the card, or something made anew each frame.</summary>
    private const double ThreadMost = 400;

    public static IEnumerable<object[]> Timed => Limits.Select(one => new object[] { one.What, one.Most });
    /// <summary>(Not the probe: each of its answers is a new one, to keep.)</summary>
    public static IEnumerable<object[]> Drawn => Limits.Where(one => one.What != "probe").Select(one => new object[] { one.What });

    [Theory]
    [MemberData(nameof(Timed))]
    [Trait("Category", "Speed")]
    public void Costs_no_more_than_it_did(string what, double most) {
        using var stage = new Stage(640, 360);
        using var yardstick = new Yardstick(stage.World);
        // (until the card is done with it)
        double Took(Action draw) {
            stage.Scene();
            stage.World.GameAfter();
            var start = Stopwatch.GetTimestamp();
            draw();
            stage.World.GameAfter();
            return Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        }
        // (the least of many: whatever else the computer does only ever adds to it. And again, if it was busy all along)
        double share = 0, thread = 0;
        for(var attempt = 0; attempt < 3; attempt++) {
            double ours = double.MaxValue, measure = double.MaxValue;
            thread = double.MaxValue;
            for(var i = 0; i < 30; i++) {
                measure = Math.Min(measure, Took(yardstick.Draw));
                stage.World.Context->ClearState();
                ours = Math.Min(ours, Took(() => {
                    var start = Stopwatch.GetTimestamp();
                    stage.Draw(what);
                    thread = Math.Min(thread, Stopwatch.GetElapsedTime(start).TotalMicroseconds);
                }));
            }
            share = ours / measure;
            output.WriteLine(FormattableString.Invariant($"{what}: {ours:0.000} ms, {share:0.000} of the yardstick's {measure:0.000} (at most {most}); the game's thread {thread:0} us"));
            if(share <= most && thread <= ThreadMost) return;
        }
        Assert.Fail(FormattableString.Invariant($"{what} costs {share:0.000} yardsticks, at most {most} allowed, and keeps the game's thread {thread:0} us, at most {ThreadMost} allowed."));
    }

    [Theory]
    [MemberData(nameof(Drawn))]
    public void Allocates_nothing_for_each_frame(string what) {
        using var stage = new Stage(64, 36);
        stage.Scene();
        Assert.True(stage.Draw(what));
        Assert.Equal(0, Allocations.Of(() => stage.Draw(what)));
    }
}
