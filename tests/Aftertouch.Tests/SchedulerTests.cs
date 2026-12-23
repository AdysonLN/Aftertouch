using System;
using System.Collections.Generic;
using System.Threading;
using Aftertouch.Scheduler;

namespace Aftertouch.Tests;

public class CadenceTests {
    private const long Clock = 10_000_000;
    private const long Start = 123_456_789;

    [Theory]
    [InlineData(30, 30)]
    [InlineData(59, 59)]
    [InlineData(60, 60)]
    [InlineData(75, 60)]
    [InlineData(80, 60)]
    [InlineData(83, 60)]
    [InlineData(120, 60)]
    [InlineData(144, 60)]
    [InlineData(240, 60)]
    public void Keeps_its_rate_at_any_frame_rate(int fps, int expected) {
        var cadence = new Cadence(60, Clock);
        var ran = 0;
        for(var frame = 0; frame < fps * 10; frame++)
            if(cadence.Due(Start + frame * Clock / fps)) ran++;
        Assert.InRange(ran, expected * 10 - 1, expected * 10 + 1);
    }

    [Fact]
    public void Decides_every_frame_as_Slappy_does() {
        var random = new Random(1);
        foreach(var fps in new[] { 30, 59, 60, 75, 80, 83, 120, 144, 240 }) {
            var cadence = new Cadence(60, Clock);
            long deadline = 0, now = Start;
            for(var frame = 0; frame < 20_000; frame++) {
                // uneven frames, some long pauses and restarts, and now and then a full stop
                now += (long)(Clock / fps * (0.5 + random.NextDouble()));
                if(random.Next(500) == 0) now += Clock * random.Next(1, 30);
                if(random.Next(700) == 0) { cadence.Reset(); deadline = 0; }
                var restart = random.Next(100) == 0;
                Assert.Equal(SlappyOriginals.SlidePickDue(ref deadline, now, restart, Clock), cadence.Due(now, restart));
            }
        }
    }

    [Fact]
    public void Skips_what_a_pause_missed() {
        var cadence = new Cadence(60, Clock);
        Assert.True(cadence.Due(Start));
        var after = Start + 5 * Clock + 1;
        Assert.True(cadence.Due(after));
        Assert.False(cadence.Due(after));
        Assert.False(cadence.Due(after + 1));
    }

    [Fact]
    public void Restart_is_due_at_once() {
        var cadence = new Cadence(60, Clock);
        Assert.True(cadence.Due(Start));
        Assert.False(cadence.Due(Start + 1));
        Assert.True(cadence.Due(Start + 2, restart: true));
        Assert.False(cadence.Due(Start + 2 + Clock / 60 - 10));
        Assert.True(cadence.Due(Start + 2 + Clock / 60));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(2000)]   // (more than a clock of 1000 can tell apart)
    public void Refuses_a_rate_it_cannot_keep(double hz) =>
        Assert.Throws<ArgumentOutOfRangeException>(() => new Cadence(hz, 1000));
}

public class CostPacerTests {
    private static CostPacer Pacer() => new(TimeSpan.FromMilliseconds(90), TimeSpan.FromMilliseconds(230), 0.35, frequency: 1000);

    [Fact]
    public void Decides_every_frame_as_Slappy_does() {
        var random = new Random(2);
        var pacer = Pacer();
        var original = new SlappyOriginals.SolvePacing();
        long now = 1_000_000;
        var solved = 0;
        for(var frame = 0; frame < 50_000; frame++) {
            now += random.Next(1, 35);
            var partner = random.Next(2) == 0;
            var ready = pacer.Ready(now, partner ? 30 : 12);
            Assert.Equal(!original.TooSoon(now, partner), ready);
            if(!ready || random.Next(20) == 0) continue;   // (turned down by a later check)
            pacer.Start(now);
            original.Started(now);
            if(random.Next(10) == 0) continue;             // (gave up early: no cost noted)
            var cost = TimeSpan.FromMilliseconds(random.NextDouble() * 25);
            pacer.Finish(cost);
            original.Took(cost.TotalMilliseconds);
            solved++;
        }
        Assert.True(solved > 1000);
    }

    [Fact]
    public void Is_ready_the_first_time_whatever_the_clock_says() => Assert.True(Pacer().Ready(0, 12));
}

public class LatestJobTests {
    private static readonly TimeSpan Long = TimeSpan.FromSeconds(10);

    private static bool TakeWithin<T>(LatestJob<T> job, out T? result) {
        T? taken = default;
        var got = SpinWait.SpinUntil(() => job.TryTake(out taken), Long);
        result = taken;
        return got;
    }

    [Fact]
    public void Runs_one_at_a_time() {
        using var go = new ManualResetEventSlim();
        var job = new LatestJob<int>();
        Assert.False(job.TryTake(out _));
        Assert.True(job.TryStart(() => { go.Wait(Long); return 1; }));
        Assert.False(job.TryStart(() => 2));
        Assert.False(job.TryTake(out _));
        go.Set();
        Assert.True(TakeWithin(job, out var result));
        Assert.Equal(1, result);
        Assert.False(job.Busy);
        Assert.False(job.TryTake(out _));
    }

    [Fact]
    public void Drops_a_result_from_before_Invalidate() {
        using var go = new ManualResetEventSlim();
        var job = new LatestJob<int>();
        job.TryStart(() => { go.Wait(Long); return 1; });
        job.Invalidate();
        go.Set();
        Assert.True(SpinWait.SpinUntil(() => { Assert.False(job.TryTake(out _)); return !job.Busy; }, Long));
        Assert.True(job.TryStart(() => 2));
        Assert.True(TakeWithin(job, out var result));
        Assert.Equal(2, result);
    }

    [Fact]
    public void Rethrows_and_can_go_on() {
        var job = new LatestJob<int>();
        job.TryStart(() => throw new InvalidOperationException("broken"));
        var thrown = Assert.Throws<InvalidOperationException>(() => TakeWithin(job, out _));
        Assert.Equal("broken", thrown.Message);
        Assert.True(job.TryStart(() => 2));
        Assert.True(TakeWithin(job, out _));
    }

    [Fact]
    public void Drain_waits_for_the_work_to_end() {
        using var go = new ManualResetEventSlim();
        var ended = false;
        var job = new LatestJob<int>();
        Assert.True(job.Drain(TimeSpan.Zero));
        job.TryStart(() => { go.Wait(Long); Volatile.Write(ref ended, true); throw new InvalidOperationException(); });
        Assert.False(job.Drain(TimeSpan.FromMilliseconds(20)));
        Assert.True(job.Busy);
        go.Set();
        Assert.True(job.Drain(Long));   // (what it threw is dropped with it)
        Assert.True(Volatile.Read(ref ended));
        Assert.False(job.Busy);
    }

    [Fact]
    public void Drops_an_error_from_before_Invalidate() {
        var job = new LatestJob<int>();
        job.TryStart(() => throw new InvalidOperationException("no longer wanted"));
        job.Invalidate();
        Assert.True(SpinWait.SpinUntil(() => { Assert.False(job.TryTake(out _)); return !job.Busy; }, Long));
        Assert.True(job.TryStart(() => 2));
        Assert.True(TakeWithin(job, out var result));
        Assert.Equal(2, result);
    }

    [Fact]
    public void Discards_only_what_nobody_gets() {
        var discarded = new List<int>();
        var job = new LatestJob<int>(discarded.Add);
        job.TryStart(() => 1);
        Assert.True(TakeWithin(job, out _));
        Assert.True(job.Drain(Long));
        Assert.Empty(discarded);

        job.TryStart(() => 2);
        job.Invalidate();
        Assert.True(SpinWait.SpinUntil(() => { Assert.False(job.TryTake(out _)); return !job.Busy; }, Long));
        Assert.Equal([2], discarded);

        job.TryStart(() => 3);
        Assert.True(job.Drain(Long));
        Assert.True(job.Drain(Long));
        Assert.Equal([2, 3], discarded);

        job.TryStart(() => throw new InvalidOperationException());
        Assert.True(job.Drain(Long));   // (nothing was made)
        Assert.Equal([2, 3], discarded);
    }
}
