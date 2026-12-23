using System;
using System.Threading.Tasks;

namespace Aftertouch.Scheduler;

/// <summary>
/// One background job at a time, for a loop that only wants the newest result: start one, look in each frame, and start
/// the next from whatever is current by then. Nothing queues up. All members are for the one thread that owns this; only
/// the work itself runs elsewhere. Give the work copies of what it needs, never game pointers.
/// </summary>
/// <param name="discard">Called with a result nobody will get, as <see cref="TryTake"/> or <see cref="Drain"/> drops it:
/// for one that has to be disposed. Leave it out where the work may return something still in use.</param>
public sealed class LatestJob<T>(Action<T>? discard = null) {
    private Task<T>? job;
    private int generation, jobGeneration;

    /// <summary>A job is running, or its result hasn't been taken yet.</summary>
    public bool Busy => job != null;

    /// <summary>Starts <paramref name="work"/> on the thread pool. False, and not started, while <see cref="Busy"/>.</summary>
    public bool TryStart(Func<T> work) {
        ArgumentNullException.ThrowIfNull(work);
        if(job != null) return false;
        jobGeneration = generation;
        job = Task.Run(work);
        return true;
    }

    /// <summary>Takes a finished job's result, without waiting. False while it runs, when there is none, or when it was
    /// started before the last <see cref="Invalidate"/>. Rethrows what the work threw, unless it was invalidated. Either
    /// way, once the job has ended the next can start.</summary>
    public bool TryTake(out T? result) {
        result = default;
        if(job is not { IsCompleted: true } done) return false;
        if(jobGeneration != generation) {
            Drop(done);
            return false;
        }
        job = null;
        result = done.GetAwaiter().GetResult();
        return true;
    }

    /// <summary>What the running job makes is no longer wanted (another actor, a redraw). It still runs to its end.</summary>
    public void Invalidate() => generation++;

    /// <summary>Waits for a running job and drops its result, before freeing what it reads or unloading the plugin.
    /// False: still running after <paramref name="timeout"/>.</summary>
    public bool Drain(TimeSpan timeout) {
        if(job == null) return true;
        if(Task.WaitAny([job], timeout) < 0) return false;
        Drop(job);
        return true;
    }

    private void Drop(Task<T> done) {
        job = null;
        if(done.IsCompletedSuccessfully) discard?.Invoke(done.Result);
        else _ = done.Exception;   // (seen: not reported later as unobserved)
    }
}
