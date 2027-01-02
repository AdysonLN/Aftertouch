using System;
using System.Diagnostics;
using System.Linq;
using System.Numerics;
using System.Runtime.InteropServices;
using Aftertouch.Bench;
using Aftertouch.Memory;
using Aftertouch.Render;
using TerraFX.Interop.DirectX;
using TerraFX.Interop.Windows;

namespace Aftertouch.Tests;

// What both renderers promise alike, and what they do in one frame. On WARP too.
public sealed unsafe class BothRenderersTests {
    private const int Width = 640, Height = 360;
    private static readonly Matrix4x4[] Still = [Matrix4x4.Identity];

    /// <summary>One of the renderers with something to draw in the middle of the screen: a square, or a puff of smoke.</summary>
    private sealed class Drawer : IDisposable {
        private readonly OverlayRenderer? overlay;
        private readonly EffectRenderer? effects;
        private readonly SkinnedMesh? mesh;
        private readonly EffectSprite[] smoke = [new() { Kind = EffectKind.Smoke, Size = 0.3f, Strength = 2, Stretch = 1, Light = 1.5f }];

        private readonly Matrix4x4 viewProjection;

        public Drawer(World world, bool effect, Matrix4x4? viewProjection = null) {
            this.viewProjection = viewProjection ?? world.ViewProjection;
            if(effect) {
                effects = new EffectRenderer(world.Device, Enumerable.Repeat((byte)200, 64 * 64).ToArray(), 64, 4);
                return;
            }
            var facing = Matrix4x4.CreateWorld(Vector3.Zero, world.Anchor - world.Camera, Vector3.UnitY);
            var vertices = new SkinVertex[4];
            for(var i = 0; i < 4; i++) {
                vertices[i].RestA = Vector3.Transform(new Vector3((i & 1) - 0.5f, (i >> 1) - 0.5f, 0) * 0.5f, facing);
                vertices[i].WeightsA[0] = 1;
                vertices[i].Opacity = 1;
            }
            overlay = new OverlayRenderer(world.Device);
            mesh = new SkinnedMesh(world.Device, vertices, [0, 1, 2, 1, 3, 2], 1);
        }

        public bool HasSceneDepth => overlay?.HasSceneDepth ?? effects!.HasSceneDepth;

        public bool Draw(World world, ID3D11Texture2D* screen, ID3D11Texture2D* depth, Vector2 sceneSize = default) => Draw(world, screen, depth, sceneSize, Still, Stopwatch.GetTimestamp(), false);

        public bool Draw(World world, ID3D11Texture2D* screen, ID3D11Texture2D* depth, Vector2 sceneSize, Matrix4x4[] bones, long time, bool atOnce) => overlay != null
            ? overlay.Draw(world.Context, screen, depth, sceneSize, new OverlayFrame {
                Mesh = mesh!, Bones = bones, Anchor = world.Anchor, Tint = world.Tint, ViewProjection = viewProjection, Camera = world.Camera, Time = time, AtOnce = atOnce,
            })
            : effects!.Draw(world.Context, screen, depth, sceneSize, new EffectFrame { Sprites = smoke, Anchor = world.Anchor, ViewProjection = viewProjection, Time = 1 });

        public void ReleaseTargets() { overlay?.ReleaseTargets(); effects?.ReleaseTargets(); }
        public void Dispose() { overlay?.Dispose(); effects?.Dispose(); mesh?.Dispose(); }
    }

    /// <summary>How many pixels aren't as the empty screen, left and right of the middle.</summary>
    private static (int Left, int Right) Changed(World world) {
        var pixels = MemoryMarshal.Cast<byte, uint>(world.Pixels());
        int left = 0, right = 0;
        for(var i = 0; i < pixels.Length; i++) if(pixels[i] != pixels[0]) { if(i % Width < Width / 2) left++; else right++; }
        return (left, right);
    }

    /// <summary>A scene depth with exactly this in it.</summary>
    internal static ID3D11Texture2D* DepthOf(World world, Func<int, int, float> at) {
        var values = new float[Width * Height];
        for(var i = 0; i < values.Length; i++) values[i] = at(i % Width, i / Width);
        var desc = new D3D11_TEXTURE2D_DESC {
            Width = Width, Height = Height, MipLevels = 1, ArraySize = 1, Format = DXGI_FORMAT.DXGI_FORMAT_R32_TYPELESS, SampleDesc = new DXGI_SAMPLE_DESC(1, 0),
            BindFlags = (uint)D3D11_BIND_FLAG.D3D11_BIND_SHADER_RESOURCE,
        };
        ID3D11Texture2D* texture;
        fixed(float* data = values) {
            var first = new D3D11_SUBRESOURCE_DATA { pSysMem = data, SysMemPitch = Width * sizeof(float) };
            Marshal.ThrowExceptionForHR(world.Device->CreateTexture2D(&desc, &first, &texture));
        }
        return texture;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Reads_only_the_part_of_the_depth_the_scene_was_drawn_to(bool effect) {
        using var world = new World(true, 2f, Width, Height);
        using var drawer = new Drawer(world, effect);
        // (the game at half the screen's resolution: a wall in front of the left half. The rest is left from before, and
        // would hide all of it)
        var wall = world.DepthAt(-1f);
        var depth = DepthOf(world, (x, y) => x < Width / 2 && y < Height / 2 && x >= Width / 4 ? 0f : wall);
        world.GameBefore();
        Assert.True(drawer.Draw(world, world.Backbuffer, depth, new Vector2(Width / 2, Height / 2)));
        Assert.True(drawer.HasSceneDepth);
        var (left, right) = Changed(world);
        Assert.InRange(left, 0, right / 50);   // (the overlay is smoothed a little over the edge)
        Assert.True(right > 1000, $"{left} {right}");
        world.Context->ClearState();
        depth->Release();
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void Is_hidden_only_by_a_scene_depth_whichever_way_it_runs(bool effect, bool forward) {
        using var world = new World(true, 2f, Width, Height);
        // (forward: 0 at the camera and 1 far off. The game's runs the other way)
        var view = Matrix4x4.CreateLookAt(world.Camera, world.Anchor, Vector3.UnitY);
        var seen = forward ? view * Matrix4x4.CreatePerspectiveFieldOfView(0.8f, Width / (float)Height, 0.1f, 1000f) : world.ViewProjection;
        using var drawer = new Drawer(world, effect, seen);
        (int Left, int Right) Behind(float? wall) {
            world.GameBefore();
            ID3D11Texture2D* depth = null;
            if(wall is { } metres) {
                var clip = Vector4.Transform(new Vector4(world.Anchor + Vector3.Normalize(world.Anchor - world.Camera) * metres, 1), seen);
                depth = DepthOf(world, (_, _) => clip.Z / clip.W);
            }
            Assert.True(drawer.Draw(world, world.Backbuffer, depth));
            Assert.Equal(depth != null, drawer.HasSceneDepth);
            var changed = Changed(world);
            drawer.ReleaseTargets();
            if(depth != null) depth->Release();
            return changed;
        }
        var open = Behind(null);
        Assert.True(open.Left > 1000 && open.Right > 1000, $"{open}");
        Assert.Equal(open, Behind(5f));
        Assert.Equal((0, 0), Behind(-1f));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Draws_the_same_after_the_screen_changed_size(bool effect) {
        using var world = new World(true, 2f, Width, Height);
        using var smaller = new Drawer(world, effect);
        using var fresh = new Drawer(world, effect);
        var desc = new D3D11_TEXTURE2D_DESC {
            Width = 200, Height = 120, MipLevels = 1, ArraySize = 1, Format = DXGI_FORMAT.DXGI_FORMAT_R8G8B8A8_UNORM, SampleDesc = new DXGI_SAMPLE_DESC(1, 0),
            BindFlags = (uint)D3D11_BIND_FLAG.D3D11_BIND_RENDER_TARGET,
        };
        ID3D11Texture2D* before;
        Marshal.ThrowExceptionForHR(world.Device->CreateTexture2D(&desc, null, &before));
        Assert.True(smaller.Draw(world, before, null));
        smaller.ReleaseTargets();
        before->Release();
        byte[] Shot(Drawer by) {
            world.GameBefore();
            Assert.True(by.Draw(world, world.Backbuffer, world.Depth));
            return world.Pixels();
        }
        Assert.Equal(Shot(fresh), Shot(smaller));
        Assert.True(Changed(world).Left > 1000);
    }

    [Fact]
    public void Both_draw_in_one_frame_and_leave_the_context_as_it_was() {
        using var world = new World(true, 2f, Width, Height);
        using var overlay = new Drawer(world, false);
        using var effects = new Drawer(world, true);
        world.GameBefore();
        Assert.True(overlay.Draw(world, world.Backbuffer, world.Depth));
        var one = world.Pixels();
        Assert.True(effects.Draw(world, world.Backbuffer, world.Depth));
        var both = world.Pixels();
        Assert.NotEqual(one, both);

        world.GameBefore();
        using var game = new GameState(world);
        game.Set();
        var before = game.Read();
        var references = game.References();
        Assert.True(overlay.Draw(world, world.Backbuffer, world.Depth));
        Assert.True(effects.Draw(world, world.Backbuffer, world.Depth));
        Assert.Equal(before, game.Read());
        Assert.Equal(references, game.References());
        world.Context->ClearState();
        Assert.Equal(both, world.Pixels());   // (nor did what the game had set change what they draw)
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Lets_go_of_everything_when_disposed(bool effect) {
        using var world = new World(true, 2f, Width, Height);
        // (all that a device makes holds on to it)
        uint Held() {
            world.Context->ClearState();
            world.Context->Flush();
            return GameState.Count((ID3D11Buffer*)world.Device);
        }
        void Once() {
            using var drawer = new Drawer(world, effect);
            world.GameBefore();
            Assert.True(drawer.Draw(world, world.Backbuffer, world.Depth));
        }
        Once();
        var before = Held();
        for(var i = 0; i < 3; i++) Once();
        Assert.Equal(before, Held());
    }

    [Fact]
    public void Follows_poses_from_a_FrameRing_without_allocating() {
        using var world = new World(true, 2f, Width, Height);
        using var ringed = new Drawer(world, false);
        var ring = new FrameRing<Matrix4x4>();
        var frame = 0;
        Matrix4x4 Pose(int n) => Matrix4x4.CreateTranslation(0, 0.1f * MathF.Sin(n), 0);
        void Next() {
            var bones = ring.Next(1);
            bones[0] = Pose(++frame);
            ringed.Draw(world, world.Backbuffer, world.Depth, default, bones, frame, true);
        }
        for(var i = 0; i < 10; i++) {   // (round the ring more than twice)
            world.GameBefore();
            Next();
            var pixels = world.Pixels();
            world.GameBefore();
            using var fresh = new Drawer(world, false);   // (its first pose: there already, with nothing to ease from)
            Assert.True(fresh.Draw(world, world.Backbuffer, world.Depth, default, [Pose(frame)], frame, false));
            Assert.Equal(world.Pixels(), pixels);
        }
        world.GameBefore();
        Assert.Equal(0, Allocations.Of(Next));
    }
}
