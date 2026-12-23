using System;
using System.Numerics;

namespace Aftertouch.Tests;

// What the library has to match: Slappy & Grabby's own code (GPL-3.0) as of 4734dc9. Don't tidy it up.
internal static class SlappyOriginals {
    // Interaction.cs, with Stopwatch.Frequency passed in
    public static bool SlidePickDue(ref long deadline, long now, bool restart, long frequency) {
        var period = frequency / 60;
        if(restart || deadline == 0) deadline = now;
        if(now < deadline) return false;
        deadline += ((now - deadline) / period + 1) * period;
        return true;
    }

    // HandPreview.cs, SolveHandPreview: the wait between solves and the average it's based on
    public sealed class SolvePacing {
        private double handPreviewSolveMs;
        private long handPreviewSolvedAt;
        public bool TooSoon(long now, bool partner) {
            var interval = Math.Clamp(handPreviewSolveMs * (!partner ? 12.0 : 30.0), 90.0, 230.0);
            return now - handPreviewSolvedAt < interval;
        }
        public void Started(long now) => handPreviewSolvedAt = now;
        public void Took(double elapsed) => handPreviewSolveMs += (elapsed - handPreviewSolveMs) * 0.35;
    }

    // LessGarbage.cs
    public sealed class Turns<T> {
        private readonly T[]?[] kept = new T[]?[4];
        private int at;
        public T[] Next(int length) {
            at = (at + 1) % kept.Length;
            return kept[at] is { } had && had.Length == length ? had : kept[at] = new T[length];
        }
    }

    // HandPreviewGpu.cs, BlendAt and PoseSkin: the bones as drawn (time in ms)
    public sealed class PoseSkin {
        private Matrix4x4[] bonesFrom = [];
        private Matrix4x4[]? shown;
        private int shownGeneration;
        private long morphStart;
        public Matrix4x4[] BonesNow = [];
        public void Advance(Matrix4x4[] goal, int generation, long now) {
            var x = Math.Clamp((now - morphStart) / 105f, 0f, 1f);
            var t = x * x * (3 - 2 * x);
            if(!ReferenceEquals(goal, shown)) {
                var goesOn = shown != null && generation == shownGeneration;
                if(bonesFrom.Length != goal.Length) { bonesFrom = new Matrix4x4[goal.Length]; BonesNow = new Matrix4x4[goal.Length]; goesOn = false; }
                for(var b = 0; b < goal.Length; b++) bonesFrom[b] = goesOn ? Matrix4x4.Lerp(bonesFrom[b], shown![b], t) : goal[b];
                shown = goal;
                shownGeneration = generation;
                morphStart = now;
                t = 0f;
            }
            for(var b = 0; b < goal.Length; b++) BonesNow[b] = Matrix4x4.Lerp(bonesFrom[b], goal[b], t);
        }
    }

    // HandPreviewNative.cs, OnTargets: which call draws. What's bound is told by name here: 's'cene depth, 'b'ackbuffer, 'o'ther, or none
    public sealed class Passes {
        private bool drew, sawScene, inBackbuffer;
        public bool Next(uint count, char target, char depth) {
            var candidate = count == 1 && depth == ' ' && target != ' ';
            if(drew || !(inBackbuffer || (sawScene ? candidate : depth != ' '))) return false;
            var backbufferPass = candidate && target == 'b';
            var scenePass = depth == 's';
            if(scenePass) { sawScene = true; inBackbuffer = false; }
            else if(inBackbuffer && !backbufferPass) { inBackbuffer = false; return true; }
            else if(sawScene && backbufferPass) inBackbuffer = true;
            return false;
        }
        public void Drew() => drew = true;
        public void Present() => sawScene = inBackbuffer = drew = false;
    }
}
