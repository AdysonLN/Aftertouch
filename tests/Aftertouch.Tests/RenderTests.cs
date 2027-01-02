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

namespace Aftertouch.Tests;

// On WARP, Windows' own software Direct3D: no graphics card or game needed.
public sealed unsafe class OverlayRendererTests {
    private static readonly Matrix4x4[] Still = [Matrix4x4.Identity];

    /// <summary>A flat square facing the camera, 20 cm wide for every metre away.</summary>
    private static SkinnedMesh Square(World world, float distance) {
        var facing = Matrix4x4.CreateWorld(Vector3.Zero, world.Anchor - world.Camera, Vector3.UnitY);
        var vertices = new SkinVertex[4];
        for(var i = 0; i < 4; i++) {
            vertices[i].RestA = Vector3.Transform(new Vector3((i & 1) - 0.5f, (i >> 1) - 0.5f, 0) * 0.2f * distance, facing);
            vertices[i].WeightsA[0] = 1;
            vertices[i].Opacity = 1;
        }
        return new SkinnedMesh(world.Device, vertices, [0, 1, 2, 1, 3, 2], 1);
    }

    private static OverlayFrame Frame(World world, SkinnedMesh mesh) => new() {
        Mesh = mesh, Bones = Still, Anchor = world.Anchor, Tint = world.Tint, ViewProjection = world.ViewProjection, Camera = world.Camera, Time = Stopwatch.GetTimestamp(),
    };

    private static int Drawn(World world, OverlayRenderer renderer, SkinnedMesh mesh, float? wallBehind) {
        world.GameBefore(wallBehind is { } behind ? world.DepthAt(behind) : 0f);
        var empty = world.Pixels();
        Assert.True(renderer.Draw(world.Context, world.Backbuffer, world.Depth, Vector2.Zero, Frame(world, mesh)));
        Assert.True(renderer.HasSceneDepth);
        var pixels = MemoryMarshal.Cast<byte, uint>(world.Pixels());
        var was = MemoryMarshal.Cast<byte, uint>(empty);
        var count = 0;
        for(var i = 0; i < pixels.Length; i++) if(pixels[i] != was[i]) count++;
        return count;
    }

    [Theory]
    [InlineData(1f)]
    [InlineData(3f)]
    [InlineData(10f)]
    [InlineData(25f)]
    public void Is_hidden_by_what_is_in_front_at_any_distance(float distance) {
        using var world = new World(true, distance, 640, 360);
        using var renderer = new OverlayRenderer(world.Device);
        using var mesh = Square(world, distance);
        var open = Drawn(world, renderer, mesh, null);
        Assert.InRange(open, 1000, 640 * 360 / 2);
        Assert.InRange(Drawn(world, renderer, mesh, 0.02f), open * 0.98, open * 1.02);    // (behind it)
        Assert.InRange(Drawn(world, renderer, mesh, 0f), open * 0.95, open * 1.02);       // (touching it)
        Assert.Equal(0, Drawn(world, renderer, mesh, -0.02f));                            // (2 cm in front of it)
    }

    /// <summary>How bright each pixel is, 0 to 1 of the tint's green over the empty screen's.</summary>
    private static float[] Lit(World world) {
        var pixels = world.Pixels();
        var empty = pixels[1] / 255f;
        var all = world.Tint.Y * world.Tint.W + empty * (1 - world.Tint.W) - empty;
        return Enumerable.Range(0, world.Width * world.Height).Select(i => (pixels[i * 4 + 1] / 255f - empty) / all).ToArray();
    }

    [Fact]
    public void Is_as_sharp_when_it_covers_the_screen() {
        using var world = new World(true, 2f, 1280, 720);
        using var renderer = new OverlayRenderer(world.Device);
        // (a fence over most of the screen: three pixels of it, three of nothing)
        var facing = Matrix4x4.CreateWorld(Vector3.Zero, world.Anchor - world.Camera, Vector3.UnitY);
        var pixel = 2 * 2f * MathF.Tan(0.4f) / world.Height;
        const int bars = 190;
        var vertices = new SkinVertex[bars * 4];
        var indices = new List<int>();
        for(var i = 0; i < vertices.Length; i++) {
            vertices[i].RestA = Vector3.Transform(new Vector3((i / 4 - bars / 2) * 6 + (i & 1) * 3, ((i >> 1 & 1) - 0.5f) * 600, 0) * pixel, facing);
            vertices[i].WeightsA[0] = 1;
            vertices[i].Opacity = 1;
            if((i & 3) == 0) indices.AddRange([i, i + 1, i + 2, i + 1, i + 3, i + 2]);
        }
        using var fence = new SkinnedMesh(world.Device, vertices, indices.ToArray(), 1);
        world.GameBefore();
        Assert.True(renderer.Draw(world.Context, world.Backbuffer, world.Depth, Vector2.Zero, Frame(world, fence)));
        var row = Lit(world).AsSpan(360 * 1280, 1280);
        for(var bar = 0; bar < bars - 1; bar++) {
            var at = 640 + (bar - bars / 2) * 6 + 1;   // (the middle one of the three)
            Assert.InRange(row[at], 0.95f, 1.05f);
            Assert.InRange(row[at + 3], -0.05f, 0.05f);
        }
    }

    [Theory]
    [InlineData(30f)]
    [InlineData(60f)]
    [InlineData(75f)]   // (steeper, with so few pixels, half a texel is more than what hides it may be off)
    public void Is_one_even_layer_on_a_slanted_face(float degrees) {
        using var world = new World(true, 2f, 640, 360);
        using var renderer = new OverlayRenderer(world.Device);
        var away = Vector3.Normalize(world.Anchor - world.Camera);
        var turned = Matrix4x4.CreateWorld(Vector3.Zero, away, Vector3.UnitY) * Matrix4x4.CreateFromAxisAngle(Vector3.UnitY, degrees * MathF.PI / 180);
        var vertices = new SkinVertex[4];
        for(var i = 0; i < 4; i++) {
            vertices[i].RestA = Vector3.Transform(new Vector3((i & 1) - 0.5f, (i >> 1) - 0.5f, 0), turned);
            vertices[i].WeightsA[0] = 1;
            vertices[i].Opacity = 1;
        }
        using var face = new SkinnedMesh(world.Device, vertices, [0, 1, 2, 1, 3, 2], 1);
        var normal = Vector3.TransformNormal(Vector3.UnitZ, turned);
        Assert.True(Matrix4x4.Invert(world.ViewProjection, out var back));
        // (that face is what the scene shows there, at half the screen's resolution, and up to half a texel off)
        foreach(var off in new Vector2[] { default, new(0.5f, 0), new(-0.5f, 0), new(0.3f, -0.4f) }) {
            var depth = BothRenderersTests.DepthOf(world, (x, y) => {
                if(x >= 320 || y >= 180) return 1f;
                var through = Vector4.Transform(new Vector4((x + 0.5f + off.X) / 160 - 1, 1 - (y + 0.5f + off.Y) / 90, 0.5f, 1), back);
                var way = new Vector3(through.X, through.Y, through.Z) / through.W - world.Camera;
                var clip = Vector4.Transform(new Vector4(world.Camera + way * (Vector3.Dot(world.Anchor - world.Camera, normal) / Vector3.Dot(way, normal)), 1), world.ViewProjection);
                return clip.W > 0 ? clip.Z / clip.W : 0f;
            });
            world.GameBefore();
            Assert.True(renderer.Draw(world.Context, world.Backbuffer, depth, new Vector2(320, 180), Frame(world, face)));
            depth->Release();
            var lit = Lit(world);
            var wide = (int)(0.3f * MathF.Cos(degrees * MathF.PI / 180) * 360 / (2 * 2f * MathF.Tan(0.4f)));   // (well inside its edges)
            for(var y = 140; y < 220; y++) for(var x = 320 - wide; x <= 320 + wide; x++) Assert.InRange(lit[y * 640 + x], 0.95f, 1.05f);
        }
    }

    /// <summary>That camera's picture moved by so many pixels.</summary>
    private static Matrix4x4 Moved(World world, float x, float y) =>
        world.ViewProjection * new Matrix4x4(1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, x * 2 / world.Width, -y * 2 / world.Height, 0, 1);

    [Fact]
    public void Stands_still_while_the_camera_shakes() {
        using var world = new World(true, 2f, 640, 360);
        using var renderer = new OverlayRenderer(world.Device);
        using var mesh = Square(world, 2f);
        byte[] With(Matrix4x4 camera) {
            world.GameBefore();
            Assert.True(renderer.Draw(world.Context, world.Backbuffer, world.Depth, Vector2.Zero, Frame(world, mesh) with { ViewProjection = camera }));
            return world.Pixels();
        }
        var still = With(world.ViewProjection);
        // (up to half a pixel of a scene drawn at a third of the screen's size)
        foreach(var (x, y) in new[] { (0.3f, -0.2f), (-0.45f, 0.5f), (1.5f, 1.5f), (-1.4f, 0.7f) }) {
            var now = With(Moved(world, x, y));
            for(var i = 0; i < now.Length; i++) Assert.InRange(now[i] - still[i], -2, 2);
        }
        // (and one that looks past its middle on purpose is left as it is)
        var aside = With(Moved(world, 40, 0));
        var row = 180 * 640 * 4;
        for(var x = 0; x < 600; x++) Assert.InRange(aside[row + (x + 40) * 4 + 1] - still[row + x * 4 + 1], -2, 2);
    }

    /// <summary>A line round a square that faces the camera: how bright each pixel is, with the square's own place beside it.</summary>
    private static (float[] Lit, int From, int To) LineOf(World world, OverlayRenderer renderer, float wide, ID3D11Texture2D* depth, Matrix4x4? camera = null, float distance = 2f) {
        using var mesh = Square(world, distance);
        float[] With(float line) {
            world.GameBefore();
            Assert.True(renderer.Draw(world.Context, world.Backbuffer, depth, Vector2.Zero, Frame(world, mesh) with { Line = line, ViewProjection = camera ?? world.ViewProjection }));
            return Lit(world);
        }
        var all = With(0).AsSpan(180 * 640, 640);
        return (With(wide), all.IndexOfAnyInRange(0.5f, 2f), all.LastIndexOfAnyInRange(0.5f, 2f));
    }

    [Theory]
    [InlineData(1f, 2f)]
    [InlineData(3f, 2f)]
    [InlineData(8f, 2f)]
    [InlineData(8f, 60f)]
    public void Draws_a_line_that_wide_along_the_inside_of_its_edge(float wide, float distance) {
        using var world = new World(true, distance, 640, 360);
        using var renderer = new OverlayRenderer(world.Device);
        var (lit, from, to) = LineOf(world, renderer, wide, world.Depth, distance: distance);
        var row = lit.AsSpan(180 * 640, 640);
        Assert.InRange(to - from, 60, 120);
        for(var x = 0; x < 640; x++) {
            var deep = Math.Min(x - from, to - x);   // (how far in)
            if(deep < -1 || deep > wide + 1) Assert.InRange(row[x], -0.05f, 0.05f);
            if(deep > 0 && deep < wide - 1) Assert.InRange(row[x], 0.9f, 1.05f);
        }
        Assert.InRange(row[from..(from + to >> 1)].ToArray().Sum(), wide - 0.8f, wide + 0.8f);
    }

    [Fact]
    public void Draws_no_line_where_something_stands_in_front_or_the_screen_ends() {
        using var world = new World(true, 2f, 640, 360);
        using var renderer = new OverlayRenderer(world.Device);
        // (something nearer over its left half)
        var depth = BothRenderersTests.DepthOf(world, (x, _) => x < 320 ? world.DepthAt(-0.5f) : 0f);
        var (lit, _, to) = LineOf(world, renderer, 4, depth);
        depth->Release();
        for(var y = 0; y < 360; y++) for(var x = 0; x < 319; x++) Assert.InRange(lit[y * 640 + x], -0.05f, 0.05f);   // (the last one: smoothed a little over the edge)
        var row = lit.AsSpan(180 * 640, 640);
        for(var x = 322; x < to - 6; x++) Assert.InRange(row[x], -0.05f, 0.05f);
        Assert.InRange(row[to - 2], 0.9f, 1.05f);
        // (its middle in the screen's bottom right corner)
        var half = (to - 320) + 1;
        var (cut, _, _) = LineOf(world, renderer, 4, world.Depth, Moved(world, 320, 180));
        row = cut.AsSpan(350 * 640, 640);
        Assert.InRange(row[640 - half + 2], 0.9f, 1.05f);
        for(var y = 360 - half + 7; y < 360; y++) for(var x = 640 - half + 7; x < 640; x++) Assert.InRange(cut[y * 640 + x], -0.05f, 0.05f);
    }

    [Fact]
    public void Leaves_the_context_as_it_was() {
        using var world = new World(true, 2f, 640, 360);
        using var renderer = new OverlayRenderer(world.Device);
        using var mesh = Square(world, 2f);
        world.GameBefore();
        using var game = new GameState(world);
        game.Set();
        var before = game.Read();
        var references = game.References();
        for(var i = 0; i < 3; i++) Assert.True(renderer.Draw(world.Context, world.Backbuffer, world.Depth, Vector2.Zero, Frame(world, mesh)));
        Assert.Equal(before, game.Read());
        Assert.Equal(references, game.References());
        // (and none of that kept it from being seen)
        world.Context->ClearState();
        var tint = MemoryMarshal.Cast<byte, uint>(world.Pixels());
        Assert.NotEqual(tint[0], tint[180 * 640 + 320]);
    }

    [Fact]
    public void Lets_go_of_the_games_textures_for_a_resize() {
        using var world = new World(true, 2f, 640, 360);
        using var renderer = new OverlayRenderer(world.Device);
        using var mesh = Square(world, 2f);
        var screen = world.Texture(DXGI_FORMAT.DXGI_FORMAT_R8G8B8A8_UNORM, D3D11_BIND_FLAG.D3D11_BIND_RENDER_TARGET);
        var depth = world.Texture(DXGI_FORMAT.DXGI_FORMAT_R24G8_TYPELESS, D3D11_BIND_FLAG.D3D11_BIND_DEPTH_STENCIL | D3D11_BIND_FLAG.D3D11_BIND_SHADER_RESOURCE);
        // A view keeps its texture alive without it showing in the texture's count. So each texture is given something to
        // hold that is let go only when the texture is really gone.
        using var held = Square(world, 2f);
        ID3D11Buffer* byScreen = held.Vertices, byDepth = held.Indices;
        var key = Guid.NewGuid();
        Assert.True(screen->SetPrivateDataInterface(&key, (IUnknown*)byScreen).SUCCEEDED);
        Assert.True(depth->SetPrivateDataInterface(&key, (IUnknown*)byDepth).SUCCEEDED);
        Assert.True(renderer.Draw(world.Context, screen, depth, Vector2.Zero, Frame(world, mesh)));
        screen->Release();
        depth->Release();
        world.Context->ClearState();
        world.Context->Flush();
        Assert.Equal((2u, 2u), (GameState.Count(byScreen), GameState.Count(byDepth)));   // (kept, by the renderer's views)
        renderer.ReleaseTargets();
        world.Context->Flush();
        Assert.Equal((1u, 1u), (GameState.Count(byScreen), GameState.Count(byDepth)));
        Assert.True(Drawn(world, renderer, mesh, null) > 0);   // (and goes on after)
    }

    [Fact]
    public void Allocates_nothing_for_each_frame() {
        using var world = new World(true, 2f, 640, 360);
        using var renderer = new OverlayRenderer(world.Device);
        using var mesh = Square(world, 2f);
        world.GameBefore();
        Assert.Equal(0, Allocations.Of(() => renderer.Draw(world.Context, world.Backbuffer, world.Depth, Vector2.Zero, Frame(world, mesh))));
    }

    /// <summary>How bright it is, down the middle of the screen (0 to 1 of the tint's green over the empty screen's).</summary>
    private static float[] DownTheMiddle(World world) {
        var pixels = world.Pixels();
        var empty = pixels[1] / 255f;
        var all = world.Tint.Y * world.Tint.W + empty * (1 - world.Tint.W) - empty;
        return Enumerable.Range(0, world.Height).Select(y => (pixels[(y * world.Width + world.Width / 2) * 4 + 1] / 255f - empty) / all).ToArray();
    }

    [Fact]
    public void Fades_a_band_smoothly_toward_both_ends() {
        using var world = new World(true, 2f, 640, 360);
        using var renderer = new OverlayRenderer(world.Device);
        // (two triangles for all of it: a fade from vertex to vertex would never be opaque in the middle)
        var facing = Matrix4x4.CreateWorld(Vector3.Zero, world.Anchor - world.Camera, Vector3.UnitY);
        var vertices = new SkinVertex[4];
        for(var i = 0; i < 4; i++) {
            vertices[i].RestA = Vector3.Transform(new Vector3(((i & 1) - 0.5f) * 0.1f, (i >> 1) - 0.5f, 0), facing);
            vertices[i].WeightsA[0] = 1;
            vertices[i].Opacity = (i >> 1) * 2 - 1;
        }
        using var band = new SkinnedMesh(world.Device, vertices, [0, 1, 2, 1, 3, 2], 1) { EndFade = 2f };
        world.GameBefore();
        Assert.True(renderer.Draw(world.Context, world.Backbuffer, world.Depth, Vector2.Zero, Frame(world, band)));
        var lit = DownTheMiddle(world);
        var seen = Enumerable.Range(0, lit.Length).Where(y => lit[y] > 0.02f).ToArray();
        Assert.InRange(lit[180], 0.97f, 1.03f);
        Assert.True(seen.Length > 150);
        Assert.InRange(lit[seen[0]], 0.02f, 0.1f);     // (nothing at the ends, and no edge there)
        Assert.InRange(lit[seen[^1]], 0.02f, 0.1f);
        for(var y = seen[0]; y < seen[^1]; y++) Assert.InRange(MathF.Abs(lit[y + 1] - lit[y]), 0f, 0.06f);
    }

    [Fact]
    public void Follows_at_once_when_told_to() {
        using var world = new World(true, 2f, 640, 360);
        using var renderer = new OverlayRenderer(world.Device);
        using var other = new OverlayRenderer(world.Device);
        using var mesh = Square(world, 2f);
        Matrix4x4[] moved = [Matrix4x4.CreateTranslation(0, 0.1f, 0)];
        byte[] Drawn(OverlayRenderer by, Matrix4x4[] bones, long time, bool atOnce) {
            world.GameBefore();
            Assert.True(by.Draw(world.Context, world.Backbuffer, world.Depth, Vector2.Zero, Frame(world, mesh) with { Bones = bones, Time = time, AtOnce = atOnce }));
            return world.Pixels();
        }
        var there = Drawn(other, moved, 1, false);              // (its first pose: there already)
        Drawn(renderer, Still, 1, false);
        Assert.NotEqual(there, Drawn(renderer, moved, 2, false));   // (eased: barely on its way)
        Assert.Equal(there, Drawn(renderer, moved, 3, true));       // (told while under way)
        Drawn(renderer, Still, 4, true);
        Assert.Equal(there, Drawn(renderer, moved, 5, true));       // (a new pose)
        Assert.Equal(there, Drawn(renderer, Still, 6, false));      // (eased again: sets off from where it was)
        Assert.NotEqual(there, Drawn(renderer, Still, 6 + Stopwatch.Frequency, false));
    }

    [Fact]
    public void Turns_down_what_it_cannot_draw() {
        using var world = new World(true, 2f, 640, 360);
        using var renderer = new OverlayRenderer(world.Device);
        var mesh = Square(world, 2f);
        var frame = Frame(world, mesh);
        bool Draw(OverlayFrame f) => renderer.Draw(world.Context, world.Backbuffer, world.Depth, Vector2.Zero, f);
        Assert.Throws<ArgumentException>(() => Draw(frame with { Bones = new Matrix4x4[2] }));
        Assert.False(Draw(frame with { Anchor = world.Camera + (world.Camera - world.Anchor) }));   // (behind the camera)
        mesh.Dispose();
        Assert.False(Draw(frame));
        Assert.Throws<ArgumentException>(() => { new SkinnedMesh(world.Device, new SkinVertex[3], [0, 1, 3], 1); });
        var beyond = new SkinVertex[3];
        beyond[2].BonesA[0] = 1;
        beyond[2].WeightsA[0] = 1;
        Assert.Throws<ArgumentException>(() => { new SkinnedMesh(world.Device, beyond, [0, 1, 2], 1); });
    }
}

public sealed unsafe class ScenePassesTests {
    [Fact]
    public void Draws_at_the_same_call_as_Slappy() {
        using var world = new World(true, 2f, 64, 64);
        var otherColour = world.Texture(DXGI_FORMAT.DXGI_FORMAT_R8G8B8A8_UNORM, D3D11_BIND_FLAG.D3D11_BIND_RENDER_TARGET);
        var otherDepth = world.Texture(DXGI_FORMAT.DXGI_FORMAT_D24_UNORM_S8_UINT, D3D11_BIND_FLAG.D3D11_BIND_DEPTH_STENCIL);
        ID3D11RenderTargetView* toScreen, toOther;
        ID3D11DepthStencilView* sceneView, otherView;
        var asDepth = new D3D11_DEPTH_STENCIL_VIEW_DESC { Format = DXGI_FORMAT.DXGI_FORMAT_D24_UNORM_S8_UINT, ViewDimension = D3D11_DSV_DIMENSION.D3D11_DSV_DIMENSION_TEXTURE2D };
        Assert.True(world.Device->CreateRenderTargetView((ID3D11Resource*)world.Backbuffer, null, &toScreen).SUCCEEDED);
        Assert.True(world.Device->CreateRenderTargetView((ID3D11Resource*)otherColour, null, &toOther).SUCCEEDED);
        Assert.True(world.Device->CreateDepthStencilView((ID3D11Resource*)world.Depth, &asDepth, &sceneView).SUCCEEDED);
        Assert.True(world.Device->CreateDepthStencilView((ID3D11Resource*)otherDepth, null, &otherView).SUCCEEDED);

        var random = new Random(4);
        var passes = new ScenePasses();
        var original = new SlappyOriginals.Passes();
        var draws = 0;
        var targets = stackalloc ID3D11RenderTargetView*[] { null, null };
        for(var call = 0; call < 200_000; call++) {
            if(random.Next(40) == 0) { passes.EndFrame(); original.Present(); }
            var count = (uint)random.Next(0, 3);
            char target = " bbo"[random.Next(4)], depth = "   so"[random.Next(5)];
            targets[0] = target == 'b' ? toScreen : target == 'o' ? toOther : null;
            var drawn = passes.Next(count, target == ' ' ? null : targets, depth == 's' ? sceneView : depth == 'o' ? otherView : null, world.Depth, world.Backbuffer);
            Assert.Equal(original.Next(count, target, depth), drawn);
            if(!drawn || random.Next(4) == 0) continue;   // (couldn't draw: tried again later in the frame)
            passes.Done();
            original.Drew();
            draws++;
        }
        Assert.True(draws > 500);
        toScreen->Release(); toOther->Release(); sceneView->Release(); otherView->Release(); otherColour->Release(); otherDepth->Release();
    }

    // (a frame as the game's: noted from it. s: the scene's depth, u: the UI's, m: another of the scene's as large as the screen, h: a shadow's;
    // l: the scene's light, p: the picture, b: the backbuffer, q: a small picture)
    private const string WithUi = "-h -h ls ls ls pm -m lm ls l- ls l- q- p- p- p- -u p- pu l- pu -h p- q- p- b- --";

    [Theory]
    [InlineData(WithUi, 'p', 16)]                                          // under all of the UI, not at the end
    [InlineData("-h ls ls l- p- p- b- --", 'b', 7)]                        // no UI at all: over the finished picture
    [InlineData("-h ls ls l- b- -u b- bu q- b- --", 'b', 5)]               // the scene right onto the backbuffer
    [InlineData("-h ls ls l- p- -s p- -u pu b- --", 'p', 7)]               // more of the scene in between
    [InlineData("-h ls ls l- pu -u b- --", 'b', 7)]                        // nothing finished before it
    [InlineData("-h -u p- -u b- --", ' ', -1)]                             // no scene: none
    public void Draws_under_the_ui(string frame, char onto, int at) {
        using var world = new World(true, 2f, 64, 64);
        using var game = new Frame(world);
        var calls = frame.Split(' ');
        foreach(var ready in new[] { true, false, true }) {
            // (not ready: not drawn at all this frame, rather than over the UI)
            var passes = new ScenePasses();
            for(var again = 0; again < 3; again++) {
                var drawn = new List<(char, int)>();
                for(var i = 0; i < calls.Length; i++) game.Call(calls[i], (count, targets, depth) => {
                    var t = (ID3D11RenderTargetView**)targets; var d = (ID3D11DepthStencilView*)depth;
                    if(!passes.Wants(count, t, d)) return;
                    ID3D11Texture2D* on = null;
                    if(!passes.BeforeUi(world.Context, count, t, d, world.Depth, world.Backbuffer, out on) && passes.Next(count, t, d, world.Depth, world.Backbuffer)) on = world.Backbuffer;
                    if(on == null) return;
                    drawn.Add((game.Name((nint)on), i));
                    if(ready) passes.Done();
                });
                passes.EndFrame();
                if(at < 0) Assert.Empty(drawn); else if(ready || onto == 'p') Assert.Equal([(onto, at)], drawn); else Assert.Equal((onto, at), drawn[0]);
            }
        }
    }

    // over the nameplates (pu, right after the depth's copied), under the rest: known from the frame before
    [Theory]
    [InlineData(WithUi, 16, 19)]
    [InlineData("-h ls l- p- -u p- p- b- --", 4, 4)]                       // no nameplates: as without
    [InlineData("-h ls l- p- -u pu pu q- p- b- --", 4, 7)]
    public void Draws_over_the_nameplates(string frame, int first, int then) {
        using var world = new World(true, 2f, 64, 64);
        using var game = new Frame(world);
        var passes = new ScenePasses();
        int[] Drawn(string calls, bool ready) {
            var drawn = new List<int>();
            var all = calls.Split(' ');
            for(var i = 0; i < all.Length; i++) {
                game.Call(all[i], (count, targets, depth) => {
                    var t = (ID3D11RenderTargetView**)targets; var d = (ID3D11DepthStencilView*)depth;
                    if(!passes.Wants(count, t, d)) return;
                    ID3D11Texture2D* on = null;
                    if(!passes.BeforeUi(world.Context, count, t, d, world.Depth, world.Backbuffer, out on, overNames: true) && passes.Next(count, t, d, world.Depth, world.Backbuffer)) on = world.Backbuffer;
                    if(on == null) return;
                    Assert.Equal('p', game.Name((nint)on));
                    drawn.Add(i);
                    if(ready) passes.Done();
                });
            }
            passes.EndFrame();
            return [.. drawn];
        }
        Assert.Equal([first], Drawn(frame, true));
        for(var i = 0; i < 4; i++) Assert.Equal([then], Drawn(frame, i != 2));
        if(then != first) {
            // (gone from one frame to the next: that one's left out, never over the rest of the UI)
            Assert.Empty(Drawn("-h ls l- p- -u p- p- b- --", true));
            Assert.Equal([4], Drawn("-h ls l- p- -u p- p- b- --", true));
            Assert.Equal([first], Drawn(frame, true));
            Assert.Equal([then], Drawn(frame, true));
        }
    }

    /// <summary>What a frame's made of, by letters (WithUi).</summary>
    private sealed class Frame : IDisposable {
        public delegate void Calls(uint count, nint targets, nint depth);
        private readonly World world;
        private readonly Dictionary<char, nint> textures, views = new() { ['-'] = 0 };
        public Frame(World world) {
            this.world = world;
            textures = new() {
                ['p'] = (nint)Made(world, DXGI_FORMAT.DXGI_FORMAT_B8G8R8A8_UNORM, D3D11_BIND_FLAG.D3D11_BIND_RENDER_TARGET, 64), ['l'] = (nint)Made(world, DXGI_FORMAT.DXGI_FORMAT_R16G16B16A16_FLOAT, D3D11_BIND_FLAG.D3D11_BIND_RENDER_TARGET, 64),
                ['q'] = (nint)Made(world, DXGI_FORMAT.DXGI_FORMAT_B8G8R8A8_UNORM, D3D11_BIND_FLAG.D3D11_BIND_RENDER_TARGET, 32), ['b'] = (nint)world.Backbuffer, ['s'] = (nint)world.Depth,
                ['u'] = (nint)Made(world, DXGI_FORMAT.DXGI_FORMAT_D24_UNORM_S8_UINT, D3D11_BIND_FLAG.D3D11_BIND_DEPTH_STENCIL, 64), ['m'] = (nint)Made(world, DXGI_FORMAT.DXGI_FORMAT_D24_UNORM_S8_UINT, D3D11_BIND_FLAG.D3D11_BIND_DEPTH_STENCIL, 64),
                ['h'] = (nint)Made(world, DXGI_FORMAT.DXGI_FORMAT_D24_UNORM_S8_UINT, D3D11_BIND_FLAG.D3D11_BIND_DEPTH_STENCIL, 32),
            };
            foreach(var (name, texture) in textures) {
                if("plqb".Contains(name)) {
                    ID3D11RenderTargetView* v;
                    Assert.True(world.Device->CreateRenderTargetView((ID3D11Resource*)texture, null, &v).SUCCEEDED);
                    views[name] = (nint)v;
                } else {
                    ID3D11DepthStencilView* v;
                    var asDepth = new D3D11_DEPTH_STENCIL_VIEW_DESC { Format = DXGI_FORMAT.DXGI_FORMAT_D24_UNORM_S8_UINT, ViewDimension = D3D11_DSV_DIMENSION.D3D11_DSV_DIMENSION_TEXTURE2D };
                    Assert.True(world.Device->CreateDepthStencilView((ID3D11Resource*)texture, &asDepth, &v).SUCCEEDED);
                    views[name] = (nint)v;
                }
            }
        }
        public char Name(nint texture) => textures.First(t => t.Value == texture).Key;
        public void Call(string call, Calls before) {
            var target = (ID3D11RenderTargetView*)views[call[0]];
            var depth = (ID3D11DepthStencilView*)views[call[1]];
            var count = target == null ? 0u : 1u;
            before(count, (nint)(&target), (nint)depth);
            world.Context->OMSetRenderTargets(count, &target, depth);
        }
        public void Dispose() {
            world.Context->OMSetRenderTargets(0, null, null);
            foreach(var view in views.Values) if(view != 0) ((IUnknown*)view)->Release();
            foreach(var (name, texture) in textures) if(name is not ('b' or 's')) ((IUnknown*)texture)->Release();
        }
    }

    private static ID3D11Texture2D* Made(World world, DXGI_FORMAT format, D3D11_BIND_FLAG bind, uint size) {
        var desc = new D3D11_TEXTURE2D_DESC { Width = size, Height = size, MipLevels = 1, ArraySize = 1, Format = format, SampleDesc = new DXGI_SAMPLE_DESC(1, 0), BindFlags = (uint)bind };
        ID3D11Texture2D* made;
        Assert.True(world.Device->CreateTexture2D(&desc, null, &made).SUCCEEDED);
        return made;
    }
}

public class PoseTests {
    private static Matrix4x4[] Pose(Random random, int bones) => Enumerable.Range(0, bones).Select(_ =>
        Matrix4x4.CreateScale(0.8f + random.NextSingle() * 0.4f) * Matrix4x4.CreateFromYawPitchRoll(random.NextSingle() * 6, random.NextSingle() * 6, random.NextSingle() * 6) *
        Matrix4x4.CreateTranslation(random.NextSingle(), random.NextSingle(), random.NextSingle())).ToArray();

    private static unsafe SkinVertex[] Points(Random random, int count, int bones) {
        var vertices = new SkinVertex[count];
        foreach(ref var v in vertices.AsSpan()) {
            v.RestA = new Vector3(random.NextSingle(), random.NextSingle(), random.NextSingle());
            v.RestB = new Vector3(random.NextSingle(), random.NextSingle(), random.NextSingle());
            v.Cut = random.Next(3) == 0 ? random.NextSingle() : 0;
            float a = random.NextSingle(), b = random.NextSingle();
            (v.BonesA[0], v.BonesA[1], v.WeightsA[0], v.WeightsA[1]) = ((byte)random.Next(bones), (byte)random.Next(bones), a, 1 - a);
            (v.BonesB[0], v.BonesB[1], v.WeightsB[0], v.WeightsB[1]) = ((byte)random.Next(bones), (byte)random.Next(bones), b, 1 - b);
        }
        return vertices;
    }

    [Fact]
    public void Eases_between_poses_as_Slappy_does() {
        var random = new Random(5);
        var bounds = new BoneBounds(Points(random, 100, 6), 6);
        var blend = new PoseBlend();
        var original = new SlappyOriginals.PoseSkin();
        var mesh = new object();
        var pose = Pose(random, 6);
        long now = 1000;
        int generation = 1, unchanged = 0;
        for(var frame = 0; frame < 5000; frame++) {
            now += random.Next(1, 30);
            if(random.Next(8) == 0) pose = Pose(random, 6);
            if(random.Next(60) == 0) { generation++; pose = Pose(random, 6); }
            if(!blend.Advance(mesh, bounds, pose, generation, now * Stopwatch.Frequency / 1000)) unchanged++;
            original.Advance(pose, generation, now);
            for(var b = 0; b < 6; b++) {
                var (mine, theirs) = (blend.Bones[b], original.BonesNow[b]);
                Assert.True(Vector3.Distance(mine.Translation, theirs.Translation) < 1e-4f && MathF.Abs(mine.M11 - theirs.M11) < 1e-4f && MathF.Abs(mine.M23 - theirs.M23) < 1e-4f, $"frame {frame}, bone {b}");
            }
        }
        Assert.True(unchanged > 100);
    }

    [Fact]
    public unsafe void The_box_holds_every_posed_vertex() {
        var random = new Random(6);
        for(var round = 0; round < 50; round++) {
            var points = Points(random, 60, 5);
            var pose = Pose(random, 5);
            new BoneBounds(points, 5).Box(pose, out var min, out var max);
            foreach(var v in points) {
                var a = Vector3.Transform(v.RestA, pose[v.BonesA[0]]) * v.WeightsA[0] + Vector3.Transform(v.RestA, pose[v.BonesA[1]]) * v.WeightsA[1];
                var b = Vector3.Transform(v.RestB, pose[v.BonesB[0]]) * v.WeightsB[0] + Vector3.Transform(v.RestB, pose[v.BonesB[1]]) * v.WeightsB[1];
                var at = Vector3.Lerp(a, b, v.Cut);
                Assert.True(Vector3.Min(at, min - new Vector3(1e-4f)) == min - new Vector3(1e-4f) && Vector3.Max(at, max + new Vector3(1e-4f)) == max + new Vector3(1e-4f));
            }
        }
    }
}
