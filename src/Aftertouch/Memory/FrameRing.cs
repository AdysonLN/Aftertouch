using System;

namespace Aftertouch.Memory;

/// <summary>
/// Hands out a few arrays in turn, so last frame's can still be read while this frame's is written, without allocating
/// each frame. An array stays untouched for the next <c>depth - 1</c> calls to <see cref="Next"/>; the call after that
/// writes over it. Arrays come back with their old contents. Not thread-safe.
/// </summary>
public sealed class FrameRing<T> {
    private readonly T[]?[] kept;
    private int at;

    /// <param name="depth">How many arrays are in rotation.</param>
    public FrameRing(int depth = 4) {
        ArgumentOutOfRangeException.ThrowIfLessThan(depth, 2);
        kept = new T[]?[depth];
    }

    /// <summary>The next array, exactly <paramref name="length"/> long. A new one is made only when the length differs
    /// from what this turn's array had.</summary>
    public T[] Next(int length) {
        at = (at + 1) % kept.Length;
        return kept[at] is { } had && had.Length == length ? had : kept[at] = new T[length];
    }
}
