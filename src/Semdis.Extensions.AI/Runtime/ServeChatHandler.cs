using Semdis.Abstractions.Results;
using Semdis.Extensions.AI.Constants;
using Semdis.Extensions.AI.Interfaces;
using Semdis.Extensions.AI.Options;
using Semdis.Extensions.AI.Verification;
using Semdis.Resilience;

namespace Semdis.Extensions.AI.Runtime;

/// <summary>
/// Mode Serve: an eligible request that hits the cache, and passes the optional hit verifier, is answered from the cache and the provider is not called.
/// Everything else (a miss, a timeout, an ineligible request, a rejected hit or any cache failure) takes the Observe path: the provider is called exactly once and its answer is admitted.
/// </summary>
/// <remarks>
/// It only adds the pre-provider step. The provider call, admission, stream capture and failure handling are inherited from <see cref="ObserveChatHandler"/>.
/// The probe wait and the verifier share the one <c>TotalPreProviderBudget</c>, so a cache problem never delays the caller by more than that budget.
/// </remarks>
/// <param name="rt">The runtime.</param>
public class ServeChatHandler(IChatRuntime rt) : ObserveChatHandler(rt)
{
    private readonly IChatRuntime _rt = rt;

    /// <inheritdoc/>
    protected override async ValueTask<ChatServedAnswer?> TryServeAsync(IObserveSession session, PreparedChatRequest prepared, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(prepared);
        if (prepared.Settings.Mode != SemdisChatMode.Serve || !session.Eligible)
        {
            return null;
        }

        ChatProbe? probe = await session.AwaitProbeAsync().ConfigureAwait(false);
        if (probe is not { Entry: { } entry, MatchKind: { } match } || probe.Failed || probe.CallerCanceled
            || probe.Kind is not (Observation.ChatOutcomeKind.WouldHitExact or Observation.ChatOutcomeKind.WouldHitSemantic))
        {
            return null;
        }

        float similarity = probe.Similarity ?? 0f;

        // A stricter bar for serving than for finding: a semantic hit below it is a decision not to serve, so it is checked before the verifier.
        // Written as "not at or above" so a NaN similarity from a broken store is never served.
        if (match == CacheMatchKind.Semantic && prepared.Settings.Options.ServeSimilarityThreshold is { } floor && !(similarity >= floor))
        {
            Reject(session, prepared, ChatConstants.Codes.Serve.BelowServeThreshold, null, null, TimeSpan.Zero);
            return null;
        }

        // An application can save a list of sources without an answer through the cache itself. It is never an answer to a chat.
        if (!entry.Response.HasAnswer)
        {
            Reject(session, prepared, ChatConstants.Codes.Serve.NoAnswer, null, null, TimeSpan.Zero);
            return null;
        }

        // The cache saved sources when it stored this answer, and saves none now.
        if (ChatProbe.LostSources(entry))
        {
            Reject(session, prepared, ChatConstants.Codes.Serve.SourcesMissing, null, null, TimeSpan.Zero);
            return null;
        }

        if (!prepared.Settings.Options.ServesAge(probe.EntryAge))
        {
            Reject(session, prepared, probe.EntryAge is null ? ChatConstants.Codes.Serve.AgeUnknown : ChatConstants.Codes.Serve.TooOld, null, null, TimeSpan.Zero);
            return null;
        }

        string text = entry.Response.Text;
        IChatHitVerifier? verifier = _rt.Dependencies.Verifier;
        if (verifier is not null && !await VerifyAsync(verifier, session, prepared, entry, match, similarity, cancellationToken).ConfigureAwait(false))
        {
            return null;
        }

        session.MarkServed();
        return new ChatServedAnswer(text, match, similarity) { Sources = entry.Response.Sources };
    }

    private async ValueTask<bool> VerifyAsync(IChatHitVerifier verifier, IObserveSession session, PreparedChatRequest prepared, CacheEntry entry, CacheMatchKind match, float similarity, CancellationToken cancellationToken)
    {
        TimeSpan remaining = session.RemainingPreProviderBudget();
        TimeSpan timeout = remaining < prepared.Settings.Options.Timeouts.Verifier ? remaining : prepared.Settings.Options.Timeouts.Verifier;
        if (timeout <= TimeSpan.Zero)
        {
            Reject(session, prepared, ChatConstants.Codes.Serve.BudgetExhausted, ChatConstants.Reasons.Timeout, null, TimeSpan.Zero);
            return false;
        }

        var candidate = new ChatHitCandidate(prepared.ResolverView ?? prepared.View, entry.Question, entry.Response.Text, match, similarity) { Sources = entry.Response.Sources };
        long started = _rt.TimeProvider.GetTimestamp();
        Deadline deadline = Deadline.Start(_rt.TimeProvider, timeout, cancellationToken);
        CancellationToken token = deadline.Token;
        CallDeadline announced = deadline.Announce(_rt.TimeProvider, timeout); // a verifier may use a store or embedder too

        // The token is only cooperative: run the verifier off the caller's stack and race it against the clock, so a verifier that blocks or ignores its token cannot hold the caller up.
        // However the race ends, the verifier's token is cancelled and released only once the verifier itself ended (ReleaseAfter in the finally block).
        Task<ChatHitVerdict> run = Task.Run(() => verifier.VerifyAsync(candidate, token).AsTask(), CancellationToken.None);
        try
        {
            // Counted from before the verifier started, so a wait that begins late still ends on time.
            TimeSpan left = timeout - _rt.TimeProvider.GetElapsedTime(started);
            ChatHitVerdict verdict = await run.WaitAsync(left > TimeSpan.Zero ? left : TimeSpan.Zero, _rt.TimeProvider, cancellationToken).ConfigureAwait(false);
            if (verdict.Accepted)
            {
                return true;
            }

            string code = string.IsNullOrWhiteSpace(verdict.Code) ? ChatConstants.Codes.Serve.VerifierRejected : verdict.Code;
            Reject(session, prepared, code.Length > ChatConstants.Limits.MaxRejectionCodeChars ? code[..ChatConstants.Limits.MaxRejectionCodeChars] : code, null, null, timeout);
            return false;
        }
        catch (TimeoutException)
        {
            announced.MarkPassed();
            Reject(session, prepared, ChatConstants.Codes.Serve.VerifierTimeout, ChatConstants.Reasons.Timeout, null, timeout);
            return false;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException ex)
        {
            Reject(session, prepared, ChatConstants.Codes.Serve.VerifierTimeout, ChatConstants.Reasons.Timeout, ex, timeout);
            return false;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Reject(session, prepared, ChatConstants.Codes.Serve.VerifierError, ChatConstants.Reasons.Error, ex, timeout);
            return false;
        }
        finally
        {
            deadline.ReleaseAfter(run);
        }
    }

    private void Reject(IObserveSession session, PreparedChatRequest prepared, string code, string? fallbackReason, Exception? exception, TimeSpan timeout)
    {
        session.MarkHitRejected(code, fallbackReason);
        if (fallbackReason is not null)
        {
            _rt.RecordFallback(prepared, ChatConstants.Stages.Verifier, fallbackReason, exception, timeout);
        }
    }
}
