using System;
using System.Collections.Generic;
using System.Diagnostics;

namespace Aftertouch.Memory;

/// <summary>
/// Keeps emptied collections to use again, for work that nests or runs several times a frame. One that is never handed
/// back (an exception on the way) is simply garbage. Not thread-safe.
/// </summary>
/// <param name="create">Makes one when none is spare.</param>
/// <param name="reset">Empties one as it is handed back.</param>
/// <param name="limit">How many to keep. More than this are dropped.</param>
public sealed class Spares<T>(Func<T> create, Action<T> reset, int limit = 16) where T : class {
    private readonly Stack<T> spare = new();

    /// <summary>A spare one, or a new one.</summary>
    public T Take() => spare.TryPop(out var item) ? item : create();

    /// <summary>Gives one back. Don't use it afterwards, and don't give it back twice.</summary>
    public void Return(T item) {
        Debug.Assert(!spare.Contains(item), "Handed back twice: two users would share it.");
        reset(item);
        if(spare.Count < limit) spare.Push(item);
    }
}
