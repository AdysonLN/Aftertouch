using System;
using System.Diagnostics;

namespace Aftertouch.Scheduler;

/// <summary>
/// Runs work at a steady rate from a loop with a different one. Deadlines are carried forward instead of being counted
/// from when the work last ran: at 80 FPS, a 60 Hz cadence is due on 3 frames of every 4, where a "16.7 ms since last
/// time" check would drop to 40 Hz. After a pause the missed periods are skipped, never caught up in a burst.
/// Not thread-safe.
/// </summary>
public sealed class Cadence {
    private readonly long period;
    private long deadline;
    private bool running;

    /// <param name="hz">Times a second.</param>
    /// <param name="frequency">Ticks a second of the clock passed to <see cref="Due"/>. 0: <see cref="Stopwatch"/>'s.</param>
    public Cadence(double hz, long frequency = 0) {
        ArgumentOutOfRangeException.ThrowIfNegative(frequency);
        if(!(hz > 0)) throw new ArgumentOutOfRangeException(nameof(hz), hz, "The rate has to be above 0.");
        period = (long)((frequency == 0 ? Stopwatch.Frequency : frequency) / hz);
        if(period < 1) throw new ArgumentOutOfRangeException(nameof(hz), hz, "The rate is higher than the clock can tell apart.");
    }

    /// <summary>Whether it's time. True uses up this period, so do the work then.</summary>
    /// <param name="now">The clock's time, such as <see cref="Stopwatch.GetTimestamp"/>.</param>
    /// <param name="restart">Due at once, with later periods counted from now: the last result no longer applies (a new
    /// press, another actor, a camera jump).</param>
    public bool Due(long now, bool restart = false) {
        if(restart || !running) {
            deadline = now;
            running = true;
        }
        if(now < deadline) return false;
        deadline += ((now - deadline) / period + 1) * period;
        return true;
    }

    /// <summary>Stops. The next <see cref="Due"/> is true and starts afresh.</summary>
    public void Reset() => running = false;
}
