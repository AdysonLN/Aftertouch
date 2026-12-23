using System;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.CompilerServices;
using Aftertouch.Memory;

namespace Aftertouch.Tests;

public class FrameRingTests {
    [Fact]
    public void Reuses_and_replaces_exactly_when_Slappy_does() {
        var random = new Random(3);
        var ring = new FrameRing<int>();
        var original = new SlappyOriginals.Turns<int>();
        var lengths = new[] { 0, 90, 90, 90, 90, 120 };
        var length = 90;
        for(var i = 1; i < 5000; i++) {
            if(random.Next(10) == 0) length = lengths[random.Next(lengths.Length)];
            var mine = ring.Next(length);
            var theirs = original.Next(length);
            Assert.Equal(theirs, mine);   // (same length, and the same old contents left in it)
            Array.Fill(mine, i);
            Array.Fill(theirs, i);
        }
    }

    [Fact]
    public void Leaves_recent_arrays_alone() {
        var ring = new FrameRing<int>(3);
        var first = ring.Next(4);
        Assert.NotSame(first, ring.Next(4));
        Assert.NotSame(first, ring.Next(4));
        Assert.Same(first, ring.Next(4));
    }

    [Fact]
    public void Allocates_nothing_once_warm() {
        var ring = new FrameRing<Matrix4x4>();
        for(var i = 0; i < 8; i++) ring.Next(200);
        Assert.Equal(0, Allocations.Of(() => ring.Next(200)));
    }
}

public class ScratchBufferTests {
    [Fact]
    public void Keeps_length_apart_from_capacity() {
        var buffer = new ScratchBuffer<int>();
        buffer.Take(100).Fill(7);
        Assert.Equal(10, buffer.Take(10).Length);
        Assert.Equal(10, buffer.Span.Length);
        Assert.True(buffer.Capacity >= 100);
        Assert.Equal(new int[50], buffer.TakeCleared(50).ToArray());
        Assert.Equal(0, buffer.Take(0).Length);
        Assert.Throws<ArgumentOutOfRangeException>(() => { buffer.Take(-1); });
    }

    [Fact]
    public void Trim_lets_a_large_scene_go() {
        var buffer = new ScratchBuffer<int>();
        buffer.Take(10_000);
        buffer.Trim(10_000);
        Assert.Equal(10_000, buffer.Capacity);
        buffer.Trim(500);
        Assert.Equal(0, buffer.Capacity);
        Assert.Equal(0, buffer.Length);
        Assert.Equal(20, buffer.Take(20).Length);
    }

    [Fact]
    public void Does_not_keep_objects_past_its_length_alive() {
        var buffer = new ScratchBuffer<object?>();
        var gone = Fill(buffer);
        buffer.Take(1);
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        Assert.False(gone.IsAlive);

        [MethodImpl(MethodImplOptions.NoInlining)]
        static WeakReference Fill(ScratchBuffer<object?> buffer) {
            var item = new object();
            buffer.Take(4)[3] = item;
            return new WeakReference(item);
        }
    }

    [Fact]
    public void Allocates_nothing_while_the_size_goes_up_and_down() {
        var buffer = new ScratchBuffer<Vector3>();
        buffer.Take(5000);
        var n = 0;
        Assert.Equal(0, Allocations.Of(() => buffer.TakeCleared(n++ % 2 == 0 ? 5000 : 100)));
    }
}

public class SparesTests {
    [Fact]
    public void Gives_back_emptied_ones_and_keeps_no_more_than_its_limit() {
        var made = 0;
        var spares = new Spares<HashSet<int>>(() => { made++; return []; }, set => set.Clear(), limit: 2);
        HashSet<int> a = spares.Take(), b = spares.Take(), c = spares.Take();
        a.Add(1);
        spares.Return(a);
        spares.Return(b);
        spares.Return(c);
        Assert.Same(b, spares.Take());
        Assert.Same(a, spares.Take());
        Assert.Empty(a);
        Assert.Equal(3, made);
        spares.Take();
        Assert.Equal(4, made);
    }
}

internal static class Allocations {
    /// <summary>Bytes this thread allocates over 1000 runs, after a first one to warm up. The least of a few tries: a
    /// garbage collection, set off by a test on another thread, now and then adds up to 8 KB that nobody allocated.</summary>
    public static long Of(Action action) {
        action();
        var least = long.MaxValue;
        for(var attempt = 0; attempt < 5 && least > 0; attempt++) {
            var before = GC.GetAllocatedBytesForCurrentThread();
            for(var i = 0; i < 1000; i++) action();
            least = Math.Min(least, GC.GetAllocatedBytesForCurrentThread() - before);
        }
        return least;
    }
}
