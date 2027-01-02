using System;
using System.Linq;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Aftertouch.Bench;
using Aftertouch.Render;
using TerraFX.Interop.DirectX;
using TerraFX.Interop.Windows;

namespace Aftertouch.Tests;

// On WARP, as the others'.
public sealed unsafe class ScreenRendererTests {
    private const int Width = 640, Height = 360;
    private static readonly Vector3 Orange = new(0.9f, 0.4f, 0.1f);

    private static World Make() => new(true, 2f, Width, Height);

    private static LiquidPiece[] Stream() => [LiquidPiece.Stream(new(0, 0.2f, 0), new(0, -0.2f, 0), 0.05f, 0.04f, 0.05f, 0.15f, 1f, Orange)];

    private static bool Draw(World world, ScreenRenderer renderer, params LiquidPiece[] pieces) => renderer.Draw(world.Context, world.Backbuffer, world.Depth, Vector2.Zero,
        new LiquidFrame { Pieces = pieces, Anchor = world.Anchor, ViewProjection = world.ViewProjection, Time = 1.3f });

    private static MoodFrame Mood(World world, float drunk, float high, float time = 5f, float eyelids = 0f, float calm = 0f) =>
        new() { Drunk = drunk, High = high, Time = time, Focus = 2f, Near = world.Anchor, ViewProjection = world.ViewProjection, Eyelids = eyelids, Calm = calm };

    private static bool Draw(World world, ScreenRenderer renderer, MoodFrame mood) => renderer.Draw(world.Context, world.Backbuffer, world.Depth, Vector2.Zero, mood);

    /// <summary>A scene to see it in: a bright square on a grey wall.</summary>
    private static void Scene(World world, float? wall = null, int from = 260, int to = 380) {
        world.GameBefore(wall is { } behind ? world.DepthAt(behind) : 0f);
        var pixels = new uint[(to - from) * 120];
        Array.Fill(pixels, 0xFFE0C080u);
        var box = new D3D11_BOX(from, 120, 0, to, 240, 1);
        fixed(uint* data = pixels) world.Context->UpdateSubresource((ID3D11Resource*)world.Backbuffer, 0, &box, data, (uint)(to - from) * 4, 0);
    }

    /// <summary>In a pool that stands round the camera, its water so far over the lens; or looked down into from over it.</summary>
    private static RoomFrame Pool(World world, float over, float looks = 0f, Vector3? eye = null) => new() {
        ViewProjection = world.ViewProjection, Eye = eye ?? world.Camera, At = world.Camera - Vector3.UnitY * (1.09f - over), Turn = Quaternion.CreateFromAxisAngle(Vector3.UnitX, -MathF.PI / 2), Scale = 1,
        Shape = new(3.03f, 1.73f, 1.7f, 0), Level = new(1.09f, .03f, .1f, looks), Colour = new(.20f, .55f, .75f, .55f), Time = 7,
    };
    private static void Kept(World world, string name) { if(Environment.GetEnvironmentVariable("AFTERTOUCH_PICTURES") is { Length: > 0 } folder) System.IO.File.WriteAllBytes(System.IO.Path.Combine(folder, name + ".rgba"), world.Pixels()); }

    /// <summary>Straight down, or slanting, into a pool a metre deep: its surface is there, it moves, and what stands before it isn't touched.</summary>
    [Fact]
    public void Water_is_seen_from_above() {
        using var world = Make();
        using var renderer = new ScreenRenderer(world.Device, 4);
        var at = new Vector3(100, 5, -50); var projection = Matrix4x4.CreatePerspectiveFieldOfView(0.8f, Width / (float)Height, 0.1f, 1000f); (projection.M33, projection.M43) = (0.1f / 999.9f, 100f / 999.9f);
        byte[] Seen(string name, Vector3 eye, float floor, float time) {
            world.GameBefore(projection.M43 / floor - projection.M33); var tiles = new uint[Width * Height];
            for(var i = 0; i < tiles.Length; i++) { int x = i % Width, y = i / Width; tiles[i] = x % 64 < 3 || y % 64 < 3 ? 0xFF6A5030u : 0xFF8A6A40u; }
            var box = new D3D11_BOX(0, 0, 0, Width, Height, 1); fixed(uint* data = tiles) world.Context->UpdateSubresource((ID3D11Resource*)world.Backbuffer, 0, &box, data, Width * 4, 0);
            renderer.Draw(world.Context, world.Backbuffer, world.Depth, Vector2.Zero, new RoomFrame { ViewProjection = Matrix4x4.CreateLookAt(eye, at + new Vector3(0, 1.09f, 0), Vector3.UnitZ) * projection, Eye = eye, At = at, Turn = Quaternion.CreateFromAxisAngle(Vector3.UnitX, -MathF.PI / 2), Scale = 1,
                Shape = new(3.03f, 1.73f, 1.7f, 0), Level = new(1.09f, .03f, .1f, 0), Colour = new(.18f, .62f, .82f, .55f), Time = time });
            Kept(world, name); return world.Pixels();
        }
        var down = at + new Vector3(0, 4.1f, .01f); var one = Seen("above_a", down, 4.07f, 7); var two = Seen("above_b", down, 4.07f, 8.5f); Assert.True(Different(one, two) > .3f * Width * Height, "it doesn't move");
        var slant = at + new Vector3(0, 3.0f, -3.4f); Seen("above_c", slant, 4.6f, 7);
        // (all of it nearer than the water: nothing's done)
        world.GameBefore(projection.M43 / 1.5f - projection.M33); var before = world.Pixels(); renderer.Draw(world.Context, world.Backbuffer, world.Depth, Vector2.Zero, new RoomFrame { ViewProjection = Matrix4x4.CreateLookAt(down, at, Vector3.UnitZ) * projection, Eye = down, At = at, Turn = Quaternion.CreateFromAxisAngle(Vector3.UnitX, -MathF.PI / 2), Scale = 1, Shape = new(3.03f, 1.73f, 1.7f, 0), Level = new(1.09f, .03f, .1f, 0), Colour = new(.18f, .62f, .82f, .55f), Time = 7 });
        Assert.Equal(0, Different(before, world.Pixels()));
    }

    /// <summary>From below its surface isn't a lid: what's over it is seen through it, looked at flat as well.</summary>
    [Fact]
    public void The_room_is_seen_from_under_water() {
        using var world = Make();
        using var renderer = new ScreenRenderer(world.Device, 4);
        var at = new Vector3(100, 5, -50); var projection = Matrix4x4.CreatePerspectiveFieldOfView(0.8f, Width / (float)Height, 0.1f, 1000f); (projection.M33, projection.M43) = (0.1f / 999.9f, 100f / 999.9f);
        foreach(var (name, rise) in new[] { ("up_flat", .9f), ("up_steep", 2.6f) }) {
            // (the left half dark, the right half light)
            world.GameBefore(projection.M43 / 9f - projection.M33); var halves = new uint[Width * Height]; for(var i = 0; i < halves.Length; i++) halves[i] = i % Width < Width / 2 ? 0xFF202020u : 0xFFC0C0C0u;
            var box = new D3D11_BOX(0, 0, 0, Width, Height, 1); fixed(uint* data = halves) world.Context->UpdateSubresource((ID3D11Resource*)world.Backbuffer, 0, &box, data, Width * 4, 0);
            var eye = at + new Vector3(0, .5f, -1.2f); renderer.Draw(world.Context, world.Backbuffer, world.Depth, Vector2.Zero, new RoomFrame { ViewProjection = Matrix4x4.CreateLookAt(eye, eye + new Vector3(0, rise, 2), Vector3.UnitY) * projection, Eye = eye, At = at, Turn = Quaternion.CreateFromAxisAngle(Vector3.UnitX, -MathF.PI / 2), Scale = 1,
                Shape = new(3.03f, 1.73f, 1.7f, 0), Level = new(1.09f, .03f, .1f, 0), Colour = new(.18f, .62f, .82f, .55f), Time = 7 });
            Kept(world, name); var seen = world.Pixels(); float Light(int from) { var sum = 0f; for(var y = 10; y < Height / 3; y++) for(var x = from; x < from + Width / 4; x++) { var i = (y * Width + x) * 4; sum += seen[i] + seen[i + 1] + seen[i + 2]; } return sum / (3 * (Height / 3 - 10) * (Width / 4)); }
            float dark = Light(Width / 8), light = Light(Width * 5 / 8); Assert.True(light - dark > 40, $"{name}: a lid, {dark} {light}");
        }
    }

    [Fact]
    public void A_camera_under_water_sees_it() {
        using var world = Make();
        using var renderer = new ScreenRenderer(world.Device, 4);
        int Seen(string name, RoomFrame frame) {
            Scene(world, 1.2f);
            var was = world.Pixels();
            renderer.Draw(world.Context, world.Backbuffer, world.Depth, Vector2.Zero, frame);
            Kept(world, name);
            return Different(was, world.Pixels());
        }
        var all = Width * Height;
        Assert.True(Seen("under", Pool(world, .45f)) > .95f * all);
        Assert.True(Seen("half", Pool(world, 0f)) is var half && half > .2f * all, $"{half}");
        // (told no place for the camera: nothing, it was so whenever that stood still)
        Assert.Equal(0, Seen("nowhere", Pool(world, .45f, eye: Vector3.Zero)));
    }

    private static int Different(byte[] a, byte[] b) {
        ReadOnlySpan<uint> x = MemoryMarshal.Cast<byte, uint>(a), y = MemoryMarshal.Cast<byte, uint>(b);
        var n = 0;
        for(var i = 0; i < x.Length; i++) if(x[i] != y[i]) n++;
        return n;
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void Liquid_is_seen_and_hidden_by_what_is_in_front(int kind) {
        using var world = Make();
        using var renderer = new ScreenRenderer(world.Device, 4);
        var piece = kind switch { 0 => Stream()[0], 1 => LiquidPiece.Drop(Vector3.Zero, 0.1f, Orange), _ => LiquidPiece.Landing(new(0, -0.05f, 0), 0.4f, 1f, 1f, Orange) };
        int Seen(float? wall) {
            Scene(world, wall);
            var was = world.Pixels();
            Assert.True(Draw(world, renderer, piece));
            Assert.True(renderer.HasSceneDepth);
            return Different(was, world.Pixels());
        }
        var open = Seen(null);
        Assert.True(open > 300, $"{open}");
        Assert.Equal(open, Seen(5f));
        Assert.Equal(0, Seen(-1.5f));
    }

    [Fact]
    public void Liquid_is_see_through_in_its_colour() {
        using var world = Make();
        using var renderer = new ScreenRenderer(world.Device, 4);
        // (a thin drop lets through more than a thick one, and what it lets through is its colour)
        (int R, int B) Middle(float radius) {
            Scene(world);
            Assert.True(Draw(world, renderer, LiquidPiece.Drop(Vector3.Zero, radius, Orange)));
            var middle = world.Pixels().AsSpan((190 * Width + 325) * 4, 4);
            return (middle[0], middle[2]);
        }
        var (thinRed, thinBlue) = Middle(0.02f);
        var (thickRed, thickBlue) = Middle(0.12f);
        Assert.True(thickRed > thickBlue + 40, $"{thickRed} {thickBlue}");
        Assert.True(thinBlue > thickBlue + 20, $"{thinBlue} {thickBlue}");
        Assert.True(thinRed > 60 && thickRed > 60, $"{thinRed} {thickRed}");
    }

    [Fact]
    public void A_stream_in_two_lengths_is_the_same_stream() {
        using var world = Make();
        using var renderer = new ScreenRenderer(world.Device, 4);
        // (what falls has its own ripples: they go by when a bit of it left the lip, not by which piece it's in)
        Vector3 top = new(0, 0.2f, 0), low = new(0, -0.2f, 0);
        byte[] Shot(params LiquidPiece[] pieces) {
            Scene(world);
            Assert.True(Draw(world, renderer, pieces));
            return world.Pixels();
        }
        var whole = Shot(LiquidPiece.Stream(top, low, 0.05f, 0.05f, 0.1f, 0.2f, 1f, Orange));
        var halves = Shot(LiquidPiece.Stream(top, Vector3.Zero, 0.05f, 0.05f, 0.1f, 0.15f, 1f, Orange), LiquidPiece.Stream(Vector3.Zero, low, 0.05f, 0.05f, 0.15f, 0.2f, 0.95f, Orange));
        Scene(world);
        var all = Different(world.Pixels(), whole);
        // (each length reaches a little over the one above it)
        var far = 0;
        for(var i = 0; i < whole.Length; i++) if(Math.Abs(whole[i] - halves[i]) > 24) far++;
        Assert.True(far < all * 4 / 10, $"{far} of {all}");
    }

    [Theory]
    [InlineData(0.8f, 0f)]
    [InlineData(0f, 0.8f)]
    public void The_stronger_the_further_from_how_it_was(float drunk, float high) {
        using var world = Make();
        using var renderer = new ScreenRenderer(world.Device, 1);
        long Off(float share) {
            Scene(world, 3f);
            var was = world.Pixels();
            Assert.True(Draw(world, renderer, Mood(world, drunk * share, high * share)));
            return was.Zip(world.Pixels(), (a, b) => (long)Math.Abs(a - b)).Sum();
        }
        long little = Off(0.25f), half = Off(0.5f), all = Off(1f);
        Assert.True(little < half && half < all, $"{little} {half} {all}");
    }

    // Red was once taken from the one of the two pictures and blue from the other, from a certain way out: a ring round the middle.
    [Theory]
    [InlineData(0.5f)]
    [InlineData(0.95f)]
    public void No_ring_is_seen_round_the_middle(float drunk) {
        using var world = Make();
        using var renderer = new ScreenRenderer(world.Device, 1);
        world.GameBefore(world.DepthAt(12f));
        var waves = new uint[Width * Height];
        for(var i = 0; i < waves.Length; i++) {
            var grey = (uint)(110 + 70 * MathF.Sin(i % Width * MathF.Tau / 60f));
            waves[i] = 0xFF000000u | grey << 16 | grey << 8 | grey;
        }
        fixed(uint* data = waves) world.Context->UpdateSubresource((ID3D11Resource*)world.Backbuffer, 0, null, data, Width * 4, 0);
        Assert.True(Draw(world, renderer, Mood(world, drunk, 0f)));
        var pixels = world.Pixels();
        var worst = 0;
        for(var y = 0; y < Height; y++)
            for(var x = 1; x < Width; x++) {
                int here = (y * Width + x) * 4, before = here - 4;
                worst = Math.Max(worst, Math.Abs(pixels[here + 2] - pixels[here] - (pixels[before + 2] - pixels[before])));
            }
        Assert.True(worst <= 8, $"red and blue come apart by {worst} from one pixel to the next");
    }

    [Fact]
    public void Nothing_wrong_with_them_draws_nothing() {
        using var world = Make();
        using var renderer = new ScreenRenderer(world.Device, 1);
        Scene(world);
        var was = world.Pixels();
        Assert.False(Draw(world, renderer, Mood(world, 0f, 0f)));
        Assert.False(Draw(world, renderer, Array.Empty<LiquidPiece>()));
        Assert.Equal(was, world.Pixels());
        Assert.True(Draw(world, renderer, Mood(world, 0f, 0f, eyelids: 1f)));   // (the lids alone)
        Assert.True(world.Pixels()[(10 * Width + 320) * 4] < was[(10 * Width + 320) * 4]);
    }

    [Theory]
    [InlineData("Blur")]
    [InlineData("Dark")]
    [InlineData("Sharp")]
    [InlineData("Dart")]
    [InlineData("Thump")]
    [InlineData("Rays")]
    [InlineData("Scrawl")]
    [InlineData("Twitch")]
    [InlineData("Quake")]
    public void Each_look_is_seen_by_itself(string look) {
        using var world = Make();
        using var renderer = new ScreenRenderer(world.Device, 1);
        var none = Mood(world, 0f, 0f) with { Eyes = new(0.2f, 0.5f), Ring = 0.3f };
        var frame = look switch {
            "Blur" => none with { Blur = 0.8f }, "Dark" => none with { Dark = 0.8f }, "Sharp" => none with { Sharp = 0.8f }, "Dart" => none with { Dart = 0.8f },
            "Thump" => none with { Thump = 0.8f }, "Rays" => none with { Rays = 0.8f }, "Scrawl" => none with { Scrawl = 0.8f }, "Twitch" => none with { Twitch = 0.8f },
            _ => none with { Quake = new(0.01f, 0f) },
        };
        Scene(world, 3f);
        var was = world.Pixels();
        Assert.False(Draw(world, renderer, none));
        Assert.True(Draw(world, renderer, frame));
        Assert.True(Different(was, world.Pixels()) > 200, $"{look}: {Different(was, world.Pixels())}");
    }

    [Fact]
    public void Leaves_a_trail_only_while_it_goes_on() {
        using var world = Make();
        using var renderer = new ScreenRenderer(world.Device, 1);
        using var fresh = new ScreenRenderer(world.Device, 1);
        byte[] Moved(ScreenRenderer by, float time, float calm = 0f) {
            Scene(world, 3f);
            Assert.True(Draw(world, by, Mood(world, 0f, 0.9f, time, calm: calm)));
            return world.Pixels();
        }
        // (the square was at the left a moment ago)
        void Before(float time, float calm = 0f) {
            Scene(world, 3f, 60, 180);
            Assert.True(Draw(world, renderer, Mood(world, 0f, 0.9f, time, calm: calm)));
        }
        var none = Moved(fresh, 5.1f);
        fresh.ReleaseTargets();
        Before(5.09f);
        var trail = Moved(renderer, 5.1f);
        Assert.True(Different(none, trail) > 2000, $"{Different(none, trail)}");
        // (too long ago, or begun again: none)
        Before(3f);
        Assert.Equal(none, Moved(renderer, 5.1f));
        Before(60f);
        Assert.Equal(none, Moved(renderer, 5.1f));
        // (calm: never one)
        var still = Moved(fresh, 9f, 1f);
        Before(8.99f, 1f);
        Assert.Equal(still, Moved(renderer, 9f, 1f));
    }

    [Theory]
    [InlineData(0.9f, 0f, 0f, 0f)]
    [InlineData(0f, 0.9f, 0f, 0f)]
    [InlineData(0.7f, 0.7f, 0f, 0f)]
    [InlineData(0.7f, 0.7f, 1f, 0f)]
    [InlineData(0.7f, 0f, 0f, 0.02f)]
    public void The_mouse_finds_what_is_seen(float drunk, float high, float calm, float quake) {
        using var world = Make();
        using var renderer = new ScreenRenderer(world.Device, 1);
        foreach(var time in new[] { 1f, 7.3f, 40f }) {
            // (a small light in the dark: where it's seen now, the mouse is to be sent back to where it was)
            var frame = Mood(world, drunk, high, time, calm: calm) with { Focus = 5f, Quake = new(quake, -quake) };
            var was = new Vector2(0.62f, 0.4f);
            world.GameBefore(world.DepthAt(3f));
            var pixels = new uint[64];
            Array.Fill(pixels, 0xFFFFFFFFu);
            var (x, y) = ((int)(was.X * Width), (int)(was.Y * Height));
            var box = new D3D11_BOX(x - 4, y - 4, 0, x + 4, y + 4, 1);
            fixed(uint* data = pixels) world.Context->UpdateSubresource((ID3D11Resource*)world.Backbuffer, 0, &box, data, 32, 0);
            Assert.True(Draw(world, renderer, frame));
            var seen = world.Pixels();
            double sum = 0, across = 0, down = 0;
            for(var py = 0; py < Height; py++) for(var px = 0; px < Width; px++) {
                double light = Math.Max(0, seen[(py * Width + px) * 4 + 1] - 90);
                light *= light;
                sum += light; across += light * (px + 0.5); down += light * (py + 0.5);
            }
            var now = new Vector2((float)(across / sum) / Width, (float)(down / sum) / Height);
            var back = frame.Source(now, Width / (float)Height);
            var off = (back - was) * new Vector2(Width, Height);
            Assert.True(off.Length() < 2.5f, $"{time}: {off.Length():0.0} pixels off, moved by {((now - was) * new Vector2(Width, Height)).Length():0.0}");
        }
    }

    [Fact]
    public void Leaves_the_context_as_it_was() {
        using var world = Make();
        using var renderer = new ScreenRenderer(world.Device, 4);
        world.GameBefore();
        using var game = new GameState(world);
        game.Set();
        var before = game.Read();
        var references = game.References();
        for(var i = 0; i < 3; i++) {
            Assert.True(Draw(world, renderer, Stream()));
            Assert.True(Draw(world, renderer, Mood(world, 0.6f, 0.6f, 1f + i * 0.02f)));
            Assert.True(renderer.Draw(world.Context, world.Backbuffer, world.Depth, Vector2.Zero, Pool(world, .45f)));
        }
        Assert.Equal(before, game.Read());
        Assert.Equal(references, game.References());
        world.Context->ClearState();
    }

    [Fact]
    public void Lets_go_of_everything_when_disposed() {
        using var world = Make();
        uint Held() {
            world.Context->ClearState();
            world.Context->Flush();
            return GameState.Count((ID3D11Buffer*)world.Device);
        }
        void Once() {
            using var renderer = new ScreenRenderer(world.Device, 4);
            world.GameBefore();
            Assert.True(Draw(world, renderer, Stream()));
            Assert.True(Draw(world, renderer, Mood(world, 0.6f, 0.6f)));
            Assert.True(renderer.Draw(world.Context, world.Backbuffer, world.Depth, Vector2.Zero, Pool(world, .45f)));
        }
        Once();
        var before = Held();
        for(var i = 0; i < 3; i++) Once();
        Assert.Equal(before, Held());
    }

    [Fact]
    public void Draws_the_same_after_the_screen_changed_size() {
        using var world = Make();
        using var smaller = new ScreenRenderer(world.Device, 4);
        using var fresh = new ScreenRenderer(world.Device, 4);
        var desc = new D3D11_TEXTURE2D_DESC {
            Width = 200, Height = 120, MipLevels = 1, ArraySize = 1, Format = DXGI_FORMAT.DXGI_FORMAT_R8G8B8A8_UNORM, SampleDesc = new DXGI_SAMPLE_DESC(1, 0),
            BindFlags = (uint)D3D11_BIND_FLAG.D3D11_BIND_RENDER_TARGET,
        };
        ID3D11Texture2D* before;
        Marshal.ThrowExceptionForHR(world.Device->CreateTexture2D(&desc, null, &before));
        Assert.True(smaller.Draw(world.Context, before, null, Vector2.Zero, Mood(world, 0.5f, 0.5f, 4.99f)));
        smaller.ReleaseTargets();
        before->Release();
        byte[] Shot(ScreenRenderer by) {
            Scene(world);
            Assert.True(Draw(world, by, Stream()));
            Assert.True(Draw(world, by, Mood(world, 0.5f, 0.5f)));   // (nor is the old size's picture its trail)
            return world.Pixels();
        }
        Assert.Equal(Shot(fresh), Shot(smaller));
    }

    [Fact]
    public void Says_when_there_is_too_much() {
        using var world = Make();
        using var renderer = new ScreenRenderer(world.Device, 1);
        Assert.Throws<ArgumentException>(() => Draw(world, renderer, Stream()[0], Stream()[0]));
        Assert.Throws<ArgumentOutOfRangeException>(() => new ScreenRenderer(world.Device, 0));
        Assert.Equal(48, Unsafe.SizeOf<LiquidPiece>());
        renderer.Dispose();
        Assert.Throws<ObjectDisposedException>(() => Draw(world, renderer, Stream()));
    }
}
