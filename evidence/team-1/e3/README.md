# Defect: the chat middleware throws away a paid answer if the caller's token fires while the answer is being cached

Run `./run.sh`.

The provider has answered. The token fires during admission (or the wait for a concurrent probe after the provider).
The caller gets `OperationCanceledException`, the answer is not cached, and a retry pays again. Without Semdis the same call returns the answer.

- `ObserveSession.StoreAsync`: `catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }` and `WaitAsync(..., cancellationToken)`.
- `ObserveChatHandler.GetResponseAsync` awaits `AfterProviderAsync` and `AdmitAsync` with the response in hand.
- Contradicts: ADR 0004 line 14 (response returned as is in Observe) and the facade's promise in `ISemdisScopedCache.GetOrCreateAsync` ("its answer is always returned").

Stated fairly: this is deliberate today.
`tests/Semdis.Extensions.AI.Tests/StoreDeadlineTests.cs` (`Caller_cancelling_during_an_admission_write_that_never_returns_cancels_the_write`)
asserts the exception, and the chat docs say "Only your own cancellation token still cancels the request". This entry asks to change that decision.

## Proposal

After `ProviderSucceeded`, a caller cancellation ends the waiting, not the call: stop waiting for the probe or the write, record the
admission as `TimedOut`, and return the response. The write keeps its own 100 ms deadline. Same rule as `GetOrCreateAsync`.
No public API change.

Not tested: streaming (all updates are already delivered there, but the enumeration still ends with the exception, by reading the code).
