using System;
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
