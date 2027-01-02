using System;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Aftertouch.Bench;
using Aftertouch.Render;
using TerraFX.Interop.DirectX;
using TerraFX.Interop.Windows;

namespace Aftertouch.Tests;

// On WARP, as the others'.
public sealed unsafe class FireRendererTests {
    private const int Width = 640, Height = 360;
    /// <summary>All of it to the right of the middle.</summary>
    private static readonly Vector2[][] Forms = [[new(1f, 0f), new(0.9f, 0.1f), new(0.9f, -0.1f)]];

    private static World Make() => new(true, 2f, Width, Height);

    private static FireBurst Burst(FireKind kind) => new() {
        Kind = kind, Axis = kind == FireKind.Shape ? Vector3.UnitZ : Vector3.UnitY, Side = kind == FireKind.Shape ? Vector3.UnitX : Vector3.Zero, Own = 3f,
        First = new(1f, 0.6f, 0.2f), Then = Vector3.One, Turns = 2f, Strength = 1f, Age = 0.5f, Lasts = 2f, Tail = 0.1f, Thick = kind == FireKind.Glow ? 0.2f : 0.01f, Halo = 2f,
        Speed = 0.5f, Drag = 1f, Unlike = kind == FireKind.Comet ? 0.3f : 0.05f, Many = 60f, Cone = kind == FireKind.Shape ? 0f : 0.8f, Until = 9f, Places = 3f,
    };

    private static bool Draw(World world, FireRenderer renderer, FireBurst[] bursts, FireGlare[]? glares = null) => renderer.Draw(world.Context, world.Backbuffer, world.Depth, Vector2.Zero,
        new FireFrame { Bursts = bursts, Glares = glares, Forms = Forms, Anchor = world.Anchor, ViewProjection = world.ViewProjection, Time = 1.3f });

    /// <summary>How much lighter it made the screen, left and right of the middle. Light on light: nothing gets darker.</summary>
    private static (long Left, long Right) Seen(World world, FireRenderer renderer, float? wall, FireBurst[] bursts, FireGlare[]? glares = null) {
        world.GameBefore(wall is { } behind ? world.DepthAt(behind) : 0f);
        var was = world.Pixels();
        Assert.True(Draw(world, renderer, bursts, glares));
        Assert.True(renderer.HasSceneDepth);
        var now = world.Pixels();
        long left = 0, right = 0;
        for(var i = 0; i < now.Length; i++) {
            Assert.True(now[i] >= was[i]);
            if(i / 4 % Width < Width / 2) left += now[i] - was[i]; else right += now[i] - was[i];
        }
        return (left, right);
    }

    [Theory]
    [InlineData(FireKind.Burst)]
    [InlineData(FireKind.Stream)]
    [InlineData(FireKind.Comet)]
    [InlineData(FireKind.Shape)]
    [InlineData(FireKind.Glow)]
    public void Each_kind_is_seen_and_hidden_by_what_is_in_front(FireKind kind) {
        using var world = Make();
        using var renderer = new FireRenderer(world.Device);
        FireBurst[] one = [Burst(kind)];
        var open = Seen(world, renderer, null, one);
        Assert.True(open.Left + open.Right > 2000, $"{kind}: {open}");
        Assert.Equal(open, Seen(world, renderer, 5f, one));
        Assert.Equal((0, 0), Seen(world, renderer, -1.5f, one));
    }

    [Fact]
    public void A_shape_goes_to_the_places_of_its_form() {
        using var world = Make();
        using var renderer = new FireRenderer(world.Device);
        var shape = Burst(FireKind.Shape) with { Unlike = 0f };
        var seen = Seen(world, renderer, null, [shape]);
        Assert.True(seen.Right > 20 * seen.Left, $"{seen}");
        // (a form there isn't, or with fewer places than it's said to have: left out)
        Assert.Equal((0, 0), Seen(world, renderer, null, [shape with { Cone = 1f }, shape with { Cone = -1f }, shape with { Places = 4f }]));
    }

    [Fact]
    public void Lights_up_what_stands_near_it() {
        using var world = Make();
        using var renderer = new FireRenderer(world.Device);
        FireBurst[] unseen = [Burst(FireKind.Glow) with { Strength = 0f }];
        (long Left, long Right) Lit(float? wall, params FireGlare[] glares) => Seen(world, renderer, wall, unseen, glares);
        var near = new FireGlare(Vector3.Zero, 2f, Vector3.One);
        Assert.Equal((0, 0), Lit(0.5f));
        Assert.True(Lit(0.5f, near).Left > 10000, $"{Lit(0.5f, near)}");
        Assert.Equal((0, 0), Lit(8f, near));                   // (out of its reach)
        Assert.Equal((0, 0), Lit(null, near));                 // (the sky)
        // (too many: the weakest is left out, wherever it stands in the row)
        var all = new FireGlare[FireRenderer.GlaresMost + 1];
        for(var i = 0; i < all.Length; i++) all[i] = near with { Colour = new Vector3(0.05f + 0.01f * i) };
        Assert.Equal(Lit(0.5f, all[1..]), Lit(0.5f, all));
    }

    [Fact]
    public void Leaves_the_context_as_it_was() {
        using var world = Make();
        using var renderer = new FireRenderer(world.Device);
        world.GameBefore(world.DepthAt(0.5f));
        using var game = new GameState(world);
        game.Set();
        var before = game.Read();
        var references = game.References();
        for(var i = 0; i < 3; i++) Assert.True(Draw(world, renderer, [Burst(FireKind.Burst), Burst(FireKind.Shape), Burst(FireKind.Glow)], [new(Vector3.Zero, 2f, Vector3.One)]));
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
            using var renderer = new FireRenderer(world.Device);
            world.GameBefore();
            Assert.True(Draw(world, renderer, [Burst(FireKind.Burst), Burst(FireKind.Shape)]));
        }
        Once();
        var before = Held();
        for(var i = 0; i < 3; i++) Once();
        Assert.Equal(before, Held());
    }

    [Fact]
    public void Draws_the_same_after_the_screen_changed_size() {
        using var world = Make();
        using var smaller = new FireRenderer(world.Device);
        using var fresh = new FireRenderer(world.Device);
        var desc = new D3D11_TEXTURE2D_DESC {
            Width = 200, Height = 120, MipLevels = 1, ArraySize = 1, Format = DXGI_FORMAT.DXGI_FORMAT_R8G8B8A8_UNORM, SampleDesc = new DXGI_SAMPLE_DESC(1, 0),
            BindFlags = (uint)D3D11_BIND_FLAG.D3D11_BIND_RENDER_TARGET,
        };
        ID3D11Texture2D* before;
        Marshal.ThrowExceptionForHR(world.Device->CreateTexture2D(&desc, null, &before));
        FireBurst[] bursts = [Burst(FireKind.Burst)];
        Assert.True(smaller.Draw(world.Context, before, null, Vector2.Zero, new FireFrame { Bursts = bursts, Anchor = world.Anchor, ViewProjection = world.ViewProjection, Time = 1f }));
        Assert.False(smaller.HasSceneDepth);
        smaller.ReleaseTargets();
        world.Context->ClearState();
        world.Context->Flush();
        Assert.Equal(0u, before->Release());                   // (nothing else holds it)
        Assert.Equal(Seen(world, fresh, null, bursts), Seen(world, smaller, null, bursts));
    }

    [Fact]
    public void Turns_down_what_it_cannot_draw() {
        using var world = Make();
        var renderer = new FireRenderer(world.Device);
        Assert.False(Draw(world, renderer, []));
        Assert.Equal(144, Unsafe.SizeOf<FireBurst>());         // (as the shader reads it)
        renderer.Dispose();
        Assert.Throws<ObjectDisposedException>(() => Draw(world, renderer, [Burst(FireKind.Burst)]));
    }
}
