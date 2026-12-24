using Semdis.Abstractions.Results;
using Semdis.Constants;

namespace Semdis.Resilience;

/// <summary>
/// Counts the failures in a row of one dependency. At the threshold it opens and refuses calls. After the break it lets one call through
/// as a probe: a success closes it, anything else leaves it refusing for another break.
/// </summary>
internal sealed class CircuitBreaker
{
    private readonly Lock _gate = new();
    private readonly TimeProvider _timeProvider;
    private readonly string _openMessage;
    private readonly int _threshold;
    private readonly TimeSpan _breakDuration;
    private readonly TimeSpan _minCancelledCallDuration;
    private int _failures; // at the threshold the circuit is open
    private long _breakStart;

    internal CircuitBreaker(SemdisCircuitBreakerOptions options, TimeProvider? timeProvider, string openMessage)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (options.FailureThreshold < 1 || options.BreakDuration <= TimeSpan.Zero || options.MinCancelledCallDuration < TimeSpan.Zero)
        {
            throw new ArgumentException(SemdisConstants.Messages.CircuitBreakerOptionsOutOfRange, nameof(options)); // no container has validated them
        }

        _threshold = options.FailureThreshold;
        _breakDuration = options.BreakDuration;
        _minCancelledCallDuration = options.MinCancelledCallDuration;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _openMessage = openMessage;
    }

    /// <summary>Makes the call and learns from how it ends, or throws <see cref="CircuitOpenException"/> without making it.</summary>
    internal async ValueTask<T> CallAsync<TState, T>(Func<TState, CancellationToken, ValueTask<T>> call, TState state, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested(); // before TryEnter, so that a request already given up does not use up the probe
        if (!TryEnter())
        {
            throw new CircuitOpenException(_openMessage);
        }

        long start = _timeProvider.GetTimestamp();
        CallDeadline? deadline = CallDeadline.Current;
        bool watched = false;
        CancellationTokenRegistration watch = default;
        T result;
        try
        {
            ValueTask<T> pending = call(state, cancellationToken);
            if (!pending.IsCompleted && cancellationToken.CanBeCanceled)
            {
                // A deadline reaches us as a cancelled token. Judge it when it happens: the call may ignore the token and never end.
                watched = true;
                watch = cancellationToken.UnsafeRegister(
                    static state =>
                    {
                        (CircuitBreaker self, long start, CallDeadline? deadline) = ((CircuitBreaker, long, CallDeadline?))state!;
                        self.RecordCancelled(start, deadline);
                    },
                    (this, start, deadline));
            }

            result = await pending.ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            // Unregister returns false when the token was cancelled first. That was judged then, and how the call ends changes nothing.
            if (!watched || watch.Unregister())
            {
                if (ex is OperationCanceledException && cancellationToken.IsCancellationRequested)
                {
                    RecordCancelled(start, deadline);
                }
                else if (ex is not (ArgumentException or CacheEntryTooLargeException or CacheEntryRefusedException)) // these say that the caller passed something wrong
                {
                    RecordFailure();
                }
            }

            throw;
        }

        if (!watched || watch.Unregister())
        {
            if (result is StoreResult { Status: StoreStatus.RejectedTooLarge or StoreStatus.RejectedByPolicy })
            {
                return result; // refused before the database was asked, so it says nothing about the database, however long it took
            }

            // A call that held its thread was not watched, so its deadline may have passed unseen.
            if (cancellationToken.IsCancellationRequested || deadline is { HasPassed: true })
            {
                RecordCancelled(start, deadline);
            }
            else
            {
                RecordSuccess();
            }
        }

        return result;
    }

    // The dependency was too slow if a known deadline passed, or if the call had already run for long. Otherwise the caller gave up, which says
    // nothing about the dependency: neither a failure nor an answer.
    private void RecordCancelled(long start, CallDeadline? deadline)
    {
        if (deadline is { HasPassed: true } || _timeProvider.GetElapsedTime(start) >= _minCancelledCallDuration)
        {
            RecordFailure();
        }
    }

    private bool TryEnter()
    {
        if (Volatile.Read(ref _failures) < _threshold)
        {
            return true;
        }

        lock (_gate)
        {
            if (_failures < _threshold)
            {
                return true;
            }

            if (_timeProvider.GetElapsedTime(_breakStart) < _breakDuration)
            {
                return false;
            }

            // The next break starts with the probe, not with its end, so a probe that never returns cannot keep the circuit open for good.
            _breakStart = _timeProvider.GetTimestamp();
            return true;
        }
    }

    private void RecordSuccess()
    {
        if (Volatile.Read(ref _failures) == 0)
        {
            return;
        }

        lock (_gate)
        {
            _failures = 0;
        }
    }

    private void RecordFailure()
    {
        lock (_gate)
        {
            // Calls that began before the circuit opened may still fail. They must not make the break longer.
            if (_failures < _threshold && ++_failures == _threshold)
            {
                _breakStart = _timeProvider.GetTimestamp();
            }
        }
    }
}
