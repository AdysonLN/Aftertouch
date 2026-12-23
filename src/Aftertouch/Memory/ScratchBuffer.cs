using System;
using System.Runtime.CompilerServices;

namespace Aftertouch.Memory;

/// <summary>
/// Working storage that is filled again on every use. It grows when needed and is otherwise reused. The length asked for
/// is kept apart from the capacity, so a small mesh after a large one never sees the large one's tail. Not thread-safe:
/// give each worker its own.
/// </summary>
public sealed class ScratchBuffer<T> {
    private T[] items = [];

    /// <summary>The length last asked for.</summary>
    public int Length { get; private set; }

    /// <summary>How many elements are held on to.</summary>
    public int Capacity => items.Length;

    /// <summary>The part in use: <see cref="Length"/> elements.</summary>
    public Span<T> Span => items.AsSpan(0, Length);

    /// <summary>Room for <paramref name="length"/> elements, contents unspecified. Spans taken earlier are no longer
    /// valid.</summary>
    public Span<T> Take(int length) {
        ArgumentOutOfRangeException.ThrowIfNegative(length);
        if(length > items.Length) {
            items = new T[(int)Math.Max(length, Math.Min(items.Length * 2L, Array.MaxLength))];
        } else if(length < Length && RuntimeHelpers.IsReferenceOrContainsReferences<T>()) {
            // what's past the end can't be reached any more: don't keep its objects alive
            Array.Clear(items, length, Length - length);
        }
        Length = length;
        return Span;
    }

    /// <summary>As <see cref="Take"/>, with every element set to its default.</summary>
    public Span<T> TakeCleared(int length) {
        var span = Take(length);
        span.Clear();
        return span;
    }

    /// <summary>Lets the storage go if it holds more than <paramref name="maxCapacity"/> elements, such as after leaving
    /// a crowded scene. The contents are lost then.</summary>
    public void Trim(int maxCapacity) {
        ArgumentOutOfRangeException.ThrowIfNegative(maxCapacity);
        if(items.Length <= maxCapacity) return;
        items = [];
        Length = 0;
    }
}
