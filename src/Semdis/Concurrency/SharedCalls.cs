using System.Diagnostics.CodeAnalysis;
using Semdis.Abstractions.Interfaces;
using Semdis.Abstractions.Results;
using Semdis.Abstractions.Scoping;

namespace Semdis.Concurrency;

/// <summary>
/// The misses of one cache that are being answered right now, so that identical ones share a call. A call is in the table only while it runs
/// and none of its callers has given up on it.
/// </summary>
/// <param name="normalizer">Decides which questions are identical, as the exact lookup does.</param>
internal sealed class SharedCalls(IQuestionNormalizer normalizer)
{
    private readonly Lock _gate = new();
    private readonly Dictionary<(CacheScope Scope, string Question, long Version), Call> _running = [];

    /// <summary>Joins the running call for this question, or starts it.</summary>
    /// <param name="scope">The scope.</param>
    /// <param name="question">The question.</param>
    /// <param name="version">The scope version the caller read. It is part of the key, so a caller that comes after an invalidation never gets an answer from before it.</param>
    /// <param name="start">Computes and stores the answer. Used only when no such call is running.</param>
    /// <param name="cancellationToken">Lets this caller leave. Nobody joins the call after that, and it is cancelled when its last caller leaves.</param>
    /// <returns>The answer.</returns>
    internal async Task<CachedResponse> JoinAsync(CacheScope scope, string question, long version, Func<Call, Task<CachedResponse>> start, CancellationToken cancellationToken)
    {
        (CacheScope, string, long) key = (scope, normalizer.GetStorageKey(question), version);
        Call? call;
        lock (_gate)
        {
            if (!_running.TryGetValue(key, out call))
            {
                call = new Call();
                _running.Add(key, call);

                // On the thread pool, so that a factory that blocks holds up neither the lock nor the first caller's cancellation.
                Call started = call;
                call.Answer = Task.Run(() => RunAsync(key, started, start), CancellationToken.None);
            }

            call.Callers++;
        }

        try
        {
            return await call.Answer.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested && call.IsPaid)
        {
            return await call.Answer.ConfigureAwait(false); // only the write is left; see ISemdisScopedCache.GetOrCreateAsync
        }
        finally
        {
            Leave(key, call, gaveUp: cancellationToken.IsCancellationRequested);
        }
    }

    private async Task<CachedResponse> RunAsync((CacheScope, string, long) key, Call call, Func<Call, Task<CachedResponse>> start)
    {
        try
        {
            return await start(call).ConfigureAwait(false);
        }
        finally
        {
            // Before the task ends, so whoever sees a failure can try again at once.
            lock (_gate)
            {
                Forget(key, call);
            }
        }
    }

    private void Leave((CacheScope, string, long) key, Call call, bool gaveUp)
    {
        lock (_gate)
        {
            // A caller that gave up may have reached its deadline because the call hangs. The next caller must not wait for it too. Forgotten
            // under the same lock that counts the callers, so nobody can join a call that is about to be cancelled.
            if (gaveUp)
            {
                Forget(key, call);
            }

            if (--call.Callers > 0 || call.Answer.IsCompleted)
            {
                return;
            }
        }

        call.Abandon();
    }

    // An abandoned call can end after a new one took its place, which must stay.
    private void Forget((CacheScope, string, long) key, Call call)
    {
        if (_running.TryGetValue(key, out Call? current) && ReferenceEquals(current, call))
        {
            _running.Remove(key);
        }
    }

    /// <summary>One shared call.</summary>
    [SuppressMessage("Design", "CA1001:Types that own disposable fields should be disposable", Justification = "It has no timer and no wait handle to release, and an abandoned factory may still use its token.")]
    internal sealed class Call
    {
        [SuppressMessage("Major Code Smell", "S2930:\"IDisposables\" should be disposed", Justification = "It has no timer and no wait handle to release, and an abandoned factory may still use its token.")]
        private readonly CancellationTokenSource _abandoned = new();
        private volatile bool _isPaid;

        /// <summary>Gets the token that is cancelled when every caller has left.</summary>
        internal CancellationToken Token => _abandoned.Token;

        /// <summary>Gets or sets a value indicating whether the factory has returned, so that the answer must reach the callers.</summary>
        internal bool IsPaid
        {
            get => _isPaid;
            set => _isPaid = value;
        }

        /// <summary>Gets or sets the number of callers waiting. Guarded by the table's lock.</summary>
        internal int Callers { get; set; }

        /// <summary>Gets or sets the answer. Set before anyone else can see the call.</summary>
        internal Task<CachedResponse> Answer { get; set; } = null!;

        /// <summary>Cancels the call. Nobody is left to see how it ends, so a failure is marked as seen.</summary>
        internal void Abandon()
        {
            _ = Answer.ContinueWith(static answer => _ = answer.Exception, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            _ = _abandoned.CancelAsync(); // its callbacks run on the thread pool, not in the caller that leaves
        }
    }
}
