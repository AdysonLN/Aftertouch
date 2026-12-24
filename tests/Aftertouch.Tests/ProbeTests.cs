using System;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Threading;
using Aftertouch.Bench;
using Aftertouch.Render;
using TerraFX.Interop.DirectX;

namespace Aftertouch.Tests;

public sealed unsafe class DepthProbeTests {
    private const int Width = 640, Height = 360;

    private static bool Ask(World world, DepthProbe probe, Vector2 centre, float radius = 40f, ID3D11Texture2D* depth = null, Vector2 used = default) =>
        probe.Ask(world.Context, depth != null ? depth : world.Depth, used, new Vector2(Width, Height), centre, radius, world.Anchor + new Vector3(1, -1, 2), world.ViewProjection);

    private static DepthPatch Answer(World world, DepthProbe probe) {
        world.Context->Flush();
        for(var i = 0; i < 2000; i++) {
            if(probe.Read(world.Context) is { } patch) return patch;
            Thread.Sleep(1);
        }
        throw new TimeoutException();
    }

    [Theory]
    [InlineData(2f)]
    [InlineData(12f)]
    public void Finds_where_a_wall_is(float distance) {
        using var world = new World(true, distance, Width, Height);
        using var probe = new DepthProbe(world.Device);
        world.GameBefore(world.DepthAt(0.5f));
        Assert.Null(probe.Read(world.Context));
        Assert.True(Ask(world, probe, new(Width / 2, Height / 2)));
        var patch = Answer(world, probe);
        Assert.Equal(new Vector2(0.5f), patch.Centre);
        // (the wall faces the camera half a metre behind the anchor)
        var ahead = Vector3.Normalize(world.Anchor - world.Camera);
        for(var y = 0; y < DepthProbe.Side; y++) for(var x = 0; x < DepthProbe.Side; x++) {
            var at = patch[x, y] ?? throw new InvalidOperationException($"nothing at {x} {y}");
            Assert.InRange(Vector3.Dot(at - world.Anchor, ahead), 0.5f - 0.0005f * distance, 0.5f + 0.0005f * distance);
            // (and it's seen there: back on the screen it's where it was asked)
            var clip = Vector4.Transform(new Vector4(at, 1), world.ViewProjection);
            var pixel = new Vector2((clip.X / clip.W + 1) / 2 * Width, (1 - clip.Y / clip.W) / 2 * Height);
            var asked = new Vector2(Width / 2, Height / 2) + (new Vector2(x + 0.5f, y + 0.5f) / DepthProbe.Side * 2 - Vector2.One) * 40f;
            Assert.True(Vector2.Distance(pixel, asked) < 0.8f, $"{pixel} for {asked}");
        }
    }

    [Fact]
    public void Says_nothing_of_the_sky_or_off_the_screen() {
        using var world = new World(true, 2f, Width, Height);
        using var probe = new DepthProbe(world.Device);
        world.GameBefore();
        Assert.True(Ask(world, probe, new(Width / 2, Height / 2)));
        Assert.Null(Answer(world, probe)[16, 16]);
        world.GameBefore(world.DepthAt(1f));
        Assert.True(Ask(world, probe, new(0, Height / 2)));
        var edge = Answer(world, probe);
        Assert.Null(edge[8, 16]);
        Assert.NotNull(edge[24, 16]);
        Assert.False(probe.Ask(world.Context, null, Vector2.Zero, new(Width, Height), Vector2.Zero, 10, world.Anchor, world.ViewProjection));
        Assert.False(probe.Ask(world.Context, world.Depth, Vector2.Zero, new(Width, Height), Vector2.Zero, 10, world.Anchor, default));
    }

    [Fact]
    public void Reads_only_the_part_of_the_depth_the_scene_was_drawn_to() {
        using var world = new World(true, 2f, Width, Height);
        using var probe = new DepthProbe(world.Device);
        // (at half the resolution: a near wall in the left half, a further one in the right. The rest is left from before)
        var values = new float[Width * Height];
        for(var i = 0; i < values.Length; i++) {
            int x = i % Width, y = i / Width;
            values[i] = x < Width / 2 && y < Height / 2 ? world.DepthAt(x < Width / 4 ? 0f : 1f) : 0.9f;
        }
        var desc = new D3D11_TEXTURE2D_DESC {
            Width = Width, Height = Height, MipLevels = 1, ArraySize = 1, Format = DXGI_FORMAT.DXGI_FORMAT_R32_TYPELESS, SampleDesc = new DXGI_SAMPLE_DESC(1, 0),
            BindFlags = (uint)D3D11_BIND_FLAG.D3D11_BIND_SHADER_RESOURCE,
        };
        ID3D11Texture2D* depth;
        fixed(float* data = values) {
            var from = new D3D11_SUBRESOURCE_DATA { pSysMem = data, SysMemPitch = Width * sizeof(float) };
            Marshal.ThrowExceptionForHR(world.Device->CreateTexture2D(&desc, &from, &depth));
        }
        Assert.True(Ask(world, probe, new(Width / 2, Height / 2), 40f, depth, new(Width / 2, Height / 2)));
        var patch = Answer(world, probe);
        probe.ReleaseTargets();
        depth->Release();
        var ahead = Vector3.Normalize(world.Anchor - world.Camera);
        for(var y = 0; y < DepthProbe.Side; y++) {
            Assert.InRange(Vector3.Dot(patch[4, y]!.Value - world.Anchor, ahead), -0.002f, 0.002f);
            Assert.InRange(Vector3.Dot(patch[27, y]!.Value - world.Anchor, ahead), 0.998f, 1.002f);
        }
    }

    [Fact]
    public void Gives_the_newest_and_never_asks_for_more_than_it_has_room_for() {
        using var world = new World(true, 2f, Width, Height);
        using var probe = new DepthProbe(world.Device);
        world.GameBefore(world.DepthAt(0f));
        var asked = 0;
        while(asked < 20 && Ask(world, probe, new(100 + asked, 100))) asked++;
        Assert.InRange(asked, 2, 10);
        DepthPatch? last = null;
        world.Context->Flush();
        for(var i = 0; i < 2000 && (last == null || last.Centre.X * Width < 100 + asked - 1.5f); i++) {
            last = probe.Read(world.Context) ?? last;
            Thread.Sleep(1);
        }
        Assert.Equal(100 + asked - 1, last!.Centre.X * Width, 0.01f);
        Assert.True(Ask(world, probe, new(300, 100)));
        Assert.Equal(300, Answer(world, probe).Centre.X * Width, 0.01f);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Never_answers_what_was_asked_before_a_pause(bool readFirst) {
        using var world = new World(true, 2f, Width, Height);
        using var probe = new DepthProbe(world.Device);
        world.GameBefore(world.DepthAt(0f));
        // (all the room there is, from the start: nothing's left of the rehearsal)
        int Fill(float x) {
            var n = 0;
            while(n < 20 && Ask(world, probe, new(x, 100))) n++;
            return n;
        }
        var room = Fill(100);
        Assert.Equal(4, room);
        world.GameAfter();                                   // (they've all come by now, only not been read)
        Thread.Sleep(700);
        if(readFirst) Assert.Null(probe.Read(world.Context));
        Assert.Equal(room, Fill(300));
        Assert.Equal(300, Answer(world, probe).Centre.X * Width, 0.01f);
    }

    [Fact]
    public void Still_answers_at_a_few_frames_a_second() {
        using var world = new World(true, 2f, Width, Height);
        using var probe = new DepthProbe(world.Device);
        world.GameBefore(world.DepthAt(0f));
        // (slow frames, with the answers come only after a few: the first question's older than the pause that's too long, but
        // there was no pause that long)
        for(var frame = 0; frame < 4; frame++) {
            if(frame > 0) Thread.Sleep(200);
            Assert.True(Ask(world, probe, new(100 + frame, 100)));
        }
        Assert.False(Ask(world, probe, new(200, 100)));      // (no room: none of them was dropped)
        world.GameAfter();                                   // (all of them come by now)
        Assert.Equal(103, Answer(world, probe).Centre.X * Width, 0.01f);
    }

    [Fact]
    public void Leaves_the_context_as_it_was_and_lets_go_of_everything() {
        using var world = new World(true, 2f, Width, Height);
        uint Held() {
            world.Context->ClearState();
            world.Context->Flush();
            return GameState.Count((ID3D11Buffer*)world.Device);
        }
        void Once() {
            using var probe = new DepthProbe(world.Device);
            world.GameBefore(world.DepthAt(0f));
            using var game = new GameState(world);
            game.Set();
            var before = game.Read();
            var references = game.References();
            for(var i = 0; i < 3; i++) Assert.True(Ask(world, probe, new(200, 200)));
            Assert.Equal(before, game.Read());
            Assert.Equal(references, game.References());
            Answer(world, probe);
            world.Context->ClearState();
        }
        Once();
        var held = Held();
        for(var i = 0; i < 3; i++) Once();
        Assert.Equal(held, Held());
    }
}
