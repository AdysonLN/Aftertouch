using System;
using System.Diagnostics;
using System.Numerics;

namespace Aftertouch.Render;

/// <summary>Eases from one pose to the next. A pose that comes in part way is taken up from wherever the last one had
/// got to. Costs nothing once it has arrived.</summary>
internal sealed class PoseBlend {
    private static readonly double Duration = Stopwatch.Frequency * 0.105;
    private Matrix4x4[] from = [], now = [];
    private Matrix4x4[]? goal;
    private object? subject;
    private int generation;
    private long start;
    private bool arrived;
    private Vector3 min, max;

    public ReadOnlySpan<Matrix4x4> Bones => now;
    public Vector3 Min => min;
    public Vector3 Max => max;

    /// <summary>Moves on to <paramref name="at"/> (<see cref="Stopwatch"/> ticks). True: <see cref="Bones"/> changed.</summary>
    public bool Advance(object subject, BoneBounds bounds, Matrix4x4[] goal, int generation, long at, bool atOnce = false) {
        var fresh = !ReferenceEquals(this.goal, goal) || !ReferenceEquals(this.subject, subject) || this.generation != generation;
        if(!fresh && arrived) return false;
        var t = atOnce ? 1f : Eased(at);
        if(fresh) {
            if(!atOnce && this.goal is { } had && ReferenceEquals(this.subject, subject) && this.generation == generation && had.Length == goal.Length) {
                for(var b = 0; b < goal.Length; b++) from[b] = Matrix4x4.Lerp(from[b], had[b], t);
                start = at;
                t = 0f;
            } else {   // (nothing to go on from, or not to be eased: there at once)
                if(from.Length != goal.Length) { from = new Matrix4x4[goal.Length]; now = new Matrix4x4[goal.Length]; }
                goal.CopyTo(from, 0);
                start = at - (long)Duration - 1;
                t = 1f;
            }
            this.goal = goal;
            this.subject = subject;
            this.generation = generation;
        }
        arrived = t >= 1f;
        if(arrived) goal.CopyTo(now, 0);
        else for(var b = 0; b < goal.Length; b++) now[b] = Matrix4x4.Lerp(from[b], goal[b], t);
        bounds.Box(now, out min, out max);
        return true;
    }

    private float Eased(long at) {
        var t = (float)Math.Clamp((at - start) / Duration, 0, 1);
        return t * t * (3f - 2f * t);
    }
}
