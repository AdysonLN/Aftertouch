using System;
using System.Diagnostics;

namespace Aftertouch.Scheduler;

/// <summary>
/// Spaces out expensive work by what it has been costing: the longer it takes, the longer the wait until the next, within
/// limits. A cost factor of 12 keeps it to about a twelfth of the thread's time. Not thread-safe.
/// </summary>
public sealed class CostPacer {
    private readonly double min, max, smoothing, frequency;
    private long startedAt;
    private bool started;

    /// <param name="min">The shortest wait, however cheap the work is.</param>
    /// <param name="max">The longest wait, however expensive it is.</param>
    /// <param name="smoothing">How much of each new cost goes into the average, above 0 up to 1.</param>
    /// <param name="frequency">Ticks a second of the clock passed in. 0: <see cref="Stopwatch"/>'s.</param>
    public CostPacer(TimeSpan min, TimeSpan max, double smoothing, long frequency = 0) {
        ArgumentOutOfRangeException.ThrowIfLessThan(min, TimeSpan.Zero);
        ArgumentOutOfRangeException.ThrowIfLessThan(max, min);
        ArgumentOutOfRangeException.ThrowIfNegative(frequency);
        if(!(smoothing > 0 && smoothing <= 1)) throw new ArgumentOutOfRangeException(nameof(smoothing), smoothing, "Has to be above 0, up to 1.");
        this.min = min.TotalMilliseconds;
        this.max = max.TotalMilliseconds;
        this.smoothing = smoothing;
        this.frequency = frequency == 0 ? Stopwatch.Frequency : frequency;
    }

    /// <summary>The smoothed cost, in milliseconds.</summary>
    public double AverageMilliseconds { get; private set; }

    /// <summary>Whether enough time has passed since the last <see cref="Start"/>. Asking changes nothing, so other
    /// checks can still turn the work down afterwards.</summary>
    /// <param name="now">The clock's time.</param>
    /// <param name="costFactor">The wait, as a multiple of the average cost.</param>
    public bool Ready(long now, double costFactor) =>
        !started || (now - startedAt) * 1000.0 / frequency >= Math.Clamp(AverageMilliseconds * costFactor, min, max);

    /// <summary>The work starts: the next wait counts from here, even if it then gives up early.</summary>
    public void Start(long now) {
        startedAt = now;
        started = true;
    }

    /// <summary>The work ran to its end and took this long. Leave it out for work that gave up early, so its small cost
    /// doesn't shorten the wait.</summary>
    public void Finish(TimeSpan cost) => AverageMilliseconds += (cost.TotalMilliseconds - AverageMilliseconds) * smoothing;
}
