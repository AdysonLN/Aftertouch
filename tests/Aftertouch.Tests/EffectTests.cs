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

// On WARP, as the overlay's.
public sealed unsafe class EffectRendererTests {
    private const int Side = 64;

    /// <summary>Sixteen soft blobs, at four sizes.</summary>
    private static byte[] Atlas() {
        var all = new System.Collections.Generic.List<byte>();
        for(var side = Side; side >= Side / 8; side /= 2) {
            var tile = side / 4;
            for(var y = 0; y < side; y++) for(var x = 0; x < side; x++) {
                var from = new Vector2((x % tile + 0.5f) / tile - 0.5f, (y % tile + 0.5f) / tile - 0.5f).Length() * 2;
                all.Add((byte)(255 * Math.Clamp(1.1f - from, 0f, 1f)));
            }
        }
        return all.ToArray();
    }

    private static EffectRenderer Make(World world, int capacity = 16) => new(world.Device, Atlas(), Side, capacity);

    private static EffectSprite Sprite(EffectKind kind, float size = 0.15f) => new() {
        Kind = kind, Size = size, Strength = 1, Stretch = 1, Light = 1, Turn = kind == EffectKind.Pour ? 0.3f : 0, Own = kind == EffectKind.Glow ? 0 : kind is EffectKind.Pour or EffectKind.Drop ? EffectSprite.Colour(new(0.9f, 0.4f, 0.1f)) : 3,
    };

    private static bool Draw(World world, EffectRenderer renderer, params EffectSprite[] sprites) => renderer.Draw(world.Context, world.Backbuffer, world.Depth, Vector2.Zero,
        new EffectFrame { Sprites = sprites, Anchor = world.Anchor, ViewProjection = world.ViewProjection, Time = 1.3f });

    /// <summary>How much it changed the screen: all pixels' green together, and the strongest.</summary>
    private static (long All, int Most) Seen(World world, EffectRenderer renderer, float? wallBehind, params EffectSprite[] sprites) {
        world.GameBefore(wallBehind is { } behind ? world.DepthAt(behind) : 0f);
        var was = world.Pixels();
        Assert.True(Draw(world, renderer, sprites));
        Assert.True(renderer.HasSceneDepth);
        var now = world.Pixels();
        long all = 0;
        var most = 0;
        for(var i = 1; i < now.Length; i += 4) {
            var d = Math.Abs(now[i] - was[i]);
            all += d;
            most = Math.Max(most, d);
        }
        return (all, most);
    }

    [Theory]
    [InlineData(EffectKind.Smoke, 1f)]
    [InlineData(EffectKind.Smoke, 10f)]
    [InlineData(EffectKind.Flame, 2f)]
    [InlineData(EffectKind.Glow, 2f)]
    [InlineData(EffectKind.Spark, 2f)]
    [InlineData(EffectKind.Pour, 2f)]
    [InlineData(EffectKind.Drop, 2f)]
    [InlineData(EffectKind.Jet, 2f)]
    [InlineData(EffectKind.Bubble, 2f)]
    public void Each_kind_is_seen_and_hidden_by_what_is_in_front(EffectKind kind, float distance) {
        using var world = new World(true, distance, 640, 360);
        using var renderer = Make(world);
        var sprite = Sprite(kind, 0.06f * distance);
        var open = Seen(world, renderer, null, sprite);
        Assert.True(open.Most > 12, $"{kind}: at most {open.Most}");
        Assert.InRange(Seen(world, renderer, 5f, sprite).All, open.All * 0.97, open.All * 1.03);   // (a wall far behind it)
        // (a flame leans and a pour hangs down, so not all of them is at the anchor's distance)
        Assert.Equal(0, Seen(world, renderer, -0.5f * distance, sprite).All);
    }

    [Fact]
    public void Smoke_fades_out_toward_a_wall() {
        using var world = new World(true, 2f, 640, 360);
        using var renderer = Make(world);
        var smoke = Sprite(EffectKind.Smoke);
        var at = new[] { 0.3f, 0.05f, 0f, -0.03f, -0.3f }.Select(wall => Seen(world, renderer, wall, smoke).All).ToArray();
        for(var i = 1; i < at.Length; i++) Assert.True(at[i] < at[i - 1], string.Join(' ', at));
        Assert.Equal(0, at[^1]);
    }

    [Fact]
    public void Smoke_is_as_light_as_the_picture_round_it() {
        using var world = new World(true, 2f, 640, 360);
        using var renderer = Make(world);
        ID3D11RenderTargetView* made;
        Assert.True(world.Device->CreateRenderTargetView((ID3D11Resource*)world.Backbuffer, null, &made).SUCCEEDED);
        var screen = made;
        int Middle(float light) {
            world.GameBefore();
            var clear = stackalloc float[] { light, light, light, 1f };
            world.Context->ClearRenderTargetView(screen, clear);
            Assert.True(Draw(world, renderer, Sprite(EffectKind.Smoke) with { Strength = 4 }));
            return world.Pixels()[(180 * 640 + 320) * 4 + 1];
        }
        int night = Middle(0.02f), day = Middle(0.6f);
        screen->Release();
        Assert.InRange(night, 20, 90);
        Assert.InRange(day, night + 80, 255);
    }

    [Theory]
    [InlineData(EffectKind.Smoke, true)]
    [InlineData(EffectKind.Pour, true)]
    [InlineData(EffectKind.Drop, true)]
    [InlineData(EffectKind.Bubble, true)]
    [InlineData(EffectKind.Flame, false)]
    [InlineData(EffectKind.Jet, false)]
    [InlineData(EffectKind.Glow, false)]
    [InlineData(EffectKind.Spark, false)]
    public void Copies_the_screen_only_for_what_is_lit_by_it(EffectKind kind, bool copies) {
        using var world = new World(true, 2f, 640, 360);
        using var renderer = Make(world);
        // (nothing to see, but lit: the copy is made for it)
        var unseen = Sprite(EffectKind.Smoke) with { Strength = 0 };
        byte[] Drawn(params EffectSprite[] sprites) {
            world.GameBefore();
            Assert.True(Draw(world, renderer, sprites));
            return world.Pixels();
        }
        var nothing = Drawn(unseen);
        var with = Drawn(unseen, Sprite(kind));
        Assert.NotEqual(nothing, with);
        Assert.True(renderer.CopiedPicture);
        var alone = Drawn(Sprite(kind));
        Assert.Equal(copies, renderer.CopiedPicture);
        Assert.Equal(with, alone);   // (and it looks just the same)
    }

    [Fact]
    public void A_jet_goes_the_way_it_is_aimed() {
        using var world = new World(true, 2f, 640, 360);
        using var renderer = Make(world);
        // (which half of the screen it's in: to the right, to the left, up, down)
        (long Left, long Right, long Up, long Down) Where(Vector3 way) {
            var (turn, picture) = EffectSprite.Aim(way);
            world.GameBefore(world.DepthAt(5f));
            var was = world.Pixels();
            Assert.True(Draw(world, renderer, Sprite(EffectKind.Jet, 0.08f) with { Stretch = 0.5f, Turn = turn, Picture = picture }));
            var now = world.Pixels();
            long left = 0, right = 0, up = 0, down = 0;
            for(var y = 0; y < 360; y++) for(var x = 0; x < 640; x++) {
                var d = Math.Abs(now[(y * 640 + x) * 4 + 2] - was[(y * 640 + x) * 4 + 2]);
                if(x < 320) left += d; else right += d;
                if(y < 180) up += d; else down += d;
            }
            return (left, right, up, down);
        }
        var (one, other) = (Where(Vector3.UnitX), Where(-Vector3.UnitX));
        Assert.True(Math.Max(one.Left, one.Right) > 10 * Math.Min(one.Left, one.Right), one.ToString());
        Assert.True(one.Left > one.Right != other.Left > other.Right, $"{one} {other}");
        var high = Where(Vector3.UnitY);
        Assert.True(high.Up > 10 * high.Down, high.ToString());
    }

    [Fact]
    public void Pours_in_the_colour_given() {
        Assert.Equal((255 << 16) + (128 << 8), EffectSprite.Colour(new(1, 0.5f, -1)));
        using var world = new World(true, 2f, 640, 360);
        using var renderer = Make(world);
        world.GameBefore();
        Assert.True(Draw(world, renderer, Sprite(EffectKind.Drop)));
        var middle = world.Pixels().AsSpan((180 * 640 + 320) * 4, 4);
        Assert.True(middle[0] > middle[1] + 30 && middle[1] > middle[2] + 10, $"{middle[0]} {middle[1]} {middle[2]}");
    }

    [Fact]
    public void Leaves_the_context_as_it_was() {
        using var world = new World(true, 2f, 640, 360);
        using var renderer = Make(world);
        world.GameBefore();
        using var game = new GameState(world);
        game.Set();
        var before = game.Read();
        var references = game.References();
        for(var i = 0; i < 3; i++) Assert.True(Draw(world, renderer, Sprite(EffectKind.Smoke), Sprite(EffectKind.Flame)));
        Assert.Equal(before, game.Read());
        Assert.Equal(references, game.References());
        world.Context->ClearState();
        var pixels = MemoryMarshal.Cast<byte, uint>(world.Pixels());
        Assert.NotEqual(pixels[0], pixels[180 * 640 + 320]);
    }

    [Fact]
    public void Lets_go_of_the_games_textures_for_a_resize() {
        using var world = new World(true, 2f, 640, 360);
        using var renderer = Make(world);
        using var held = new SkinnedMesh(world.Device, new SkinVertex[3], [0, 1, 2], 1);
        ID3D11Buffer* byScreen = held.Vertices, byDepth = held.Indices;
        var screen = world.Texture(DXGI_FORMAT.DXGI_FORMAT_R8G8B8A8_UNORM, D3D11_BIND_FLAG.D3D11_BIND_RENDER_TARGET);
        var depth = world.Texture(DXGI_FORMAT.DXGI_FORMAT_R24G8_TYPELESS, D3D11_BIND_FLAG.D3D11_BIND_DEPTH_STENCIL | D3D11_BIND_FLAG.D3D11_BIND_SHADER_RESOURCE);
        var key = Guid.NewGuid();
        Assert.True(screen->SetPrivateDataInterface(&key, (IUnknown*)byScreen).SUCCEEDED);
        Assert.True(depth->SetPrivateDataInterface(&key, (IUnknown*)byDepth).SUCCEEDED);
        EffectSprite[] one = [Sprite(EffectKind.Smoke)];
        Assert.True(renderer.Draw(world.Context, screen, depth, Vector2.Zero, new EffectFrame { Sprites = one, Anchor = world.Anchor, ViewProjection = world.ViewProjection, Time = 0 }));
        screen->Release();
        depth->Release();
        world.Context->ClearState();
        world.Context->Flush();
        Assert.Equal((2u, 2u), (GameState.Count(byScreen), GameState.Count(byDepth)));   // (kept, by the renderer's views)
        renderer.ReleaseTargets();
        world.Context->Flush();
        Assert.Equal((1u, 1u), (GameState.Count(byScreen), GameState.Count(byDepth)));
        Assert.True(Seen(world, renderer, null, one).Most > 0);   // (and goes on after)
    }

    [Fact]
    public void Allocates_nothing_for_each_frame() {
        using var world = new World(true, 2f, 640, 360);
        using var renderer = Make(world);
        world.GameBefore();
        EffectSprite[] sprites = [Sprite(EffectKind.Smoke), Sprite(EffectKind.Flame)];
        Assert.Equal(0, Allocations.Of(() => Draw(world, renderer, sprites)));
    }

    [Fact]
    public void Turns_down_what_it_cannot_draw() {
        using var world = new World(true, 2f, 640, 360);
        using var renderer = Make(world, 2);
        Assert.False(Draw(world, renderer));
        Assert.Throws<ArgumentException>(() => Draw(world, renderer, new EffectSprite[3]));
        Assert.Throws<ArgumentException>(() => { new EffectRenderer(world.Device, Atlas().AsSpan(1), Side, 2); });
        Assert.Throws<ArgumentException>(() => { new EffectRenderer(world.Device, Atlas(), 60, 2); });
        Assert.Throws<ArgumentException>(() => { new EffectRenderer(world.Device, [], Side, 2); });
        Assert.Equal(48, Unsafe.SizeOf<EffectSprite>());   // (as the shader reads it)
    }
}
