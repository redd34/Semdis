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
/// With <c>MaxCandidates</c> above 1 the next best match is tried when the one before it is refused. Every match passes the same checks, and all of them share the time.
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

        SemdisChatOptions options = prepared.Settings.Options;
        IChatHitVerifier? verifier = _rt.Dependencies.Verifier;
        DateTimeOffset now = _rt.TimeProvider.GetUtcNow();
        Refusal? first = null;
        long? verifying = null;
        foreach (Candidate candidate in Candidates(probe, entry, match, now))
        {
            Refusal? refusal = Unservable(candidate, options);
            if (refusal is null && verifier is not null)
            {
                // One deadline for all of them, counted from the first check, so that more matches never make a caller wait longer.
                TimeSpan share = options.Timeouts.Verifier - (verifying is { } since ? _rt.TimeProvider.GetElapsedTime(since) : TimeSpan.Zero);
                TimeSpan remaining = session.RemainingPreProviderBudget();
                TimeSpan timeout = remaining < share ? remaining : share;
                if (timeout <= TimeSpan.Zero && first is not null)
                {
                    break; // no time to try another one: what was decided about the best match stands
                }

                verifying ??= _rt.TimeProvider.GetTimestamp();
                refusal = await VerifyAsync(verifier, prepared, candidate, timeout, cancellationToken).ConfigureAwait(false);
            }

            if (refusal is null)
            {
                if (!ReferenceEquals(candidate.Entry, entry))
                {
                    probe.UseMatch(CacheLookupResult.SemanticHit(candidate.Entry, candidate.Similarity), now); // the outcome reports what was served
                }

                session.MarkServed();
                return new ChatServedAnswer(candidate.Entry.Response.Text, candidate.Match, candidate.Similarity) { Sources = candidate.Entry.Response.Sources };
            }

            first ??= refusal;
            if (refusal.Value.FallbackReason is not null)
            {
                break; // a slow or broken verifier is not asked again
            }
        }

        // Only now: the outcome counts a request with a rejection as rejected, even when another match was served.
        if (first is { } rejected)
        {
            session.MarkHitRejected(rejected.Code, rejected.FallbackReason);
        }

        return null;
    }

    private static IEnumerable<Candidate> Candidates(ChatProbe probe, CacheEntry best, CacheMatchKind match, DateTimeOffset now)
    {
        yield return new Candidate(best, match, probe.Similarity ?? 0f, probe.EntryAge);
        foreach (CacheLookupResult next in probe.RunnersUp)
        {
            if (next.Entry is { } entry)
            {
                yield return new Candidate(entry, CacheMatchKind.Semantic, next.Similarity, ChatProbe.AgeOf(entry, now));
            }
        }
    }

    // The checks that need no verifier, or null when the match passes them all.
    private static Refusal? Unservable(Candidate candidate, SemdisChatOptions options)
    {
        // A stricter bar for serving than for finding. Written as "not at or above" so a NaN similarity from a broken store is never served.
        if (candidate.Match == CacheMatchKind.Semantic && options.ServeSimilarityThreshold is { } floor && !(candidate.Similarity >= floor))
        {
            return new Refusal(ChatConstants.Codes.Serve.BelowServeThreshold);
        }

        // An application can save a list of sources without an answer through the cache itself. It is never an answer to a chat.
        if (!candidate.Entry.Response.HasAnswer)
        {
            return new Refusal(ChatConstants.Codes.Serve.NoAnswer);
        }

        // The cache saved sources when it stored this answer, and saves none now.
        if (ChatProbe.LostSources(candidate.Entry))
        {
            return new Refusal(ChatConstants.Codes.Serve.SourcesMissing);
        }

        if (!options.ServesAge(candidate.Age))
        {
            return new Refusal(candidate.Age is null ? ChatConstants.Codes.Serve.AgeUnknown : ChatConstants.Codes.Serve.TooOld);
        }

        return null;
    }

    // Null means accepted. A refusal with a fallback reason means that the verifier could not decide.
    private async ValueTask<Refusal?> VerifyAsync(IChatHitVerifier verifier, PreparedChatRequest prepared, Candidate candidate, TimeSpan timeout, CancellationToken cancellationToken)
    {
        if (timeout <= TimeSpan.Zero)
        {
            return Undecided(prepared, ChatConstants.Codes.Serve.BudgetExhausted, ChatConstants.Reasons.Timeout, null, TimeSpan.Zero);
        }

        CacheEntry entry = candidate.Entry;
        var hit = new ChatHitCandidate(prepared.ResolverView ?? prepared.View, entry.Question, entry.Response.Text, candidate.Match, candidate.Similarity) { Sources = entry.Response.Sources };
        long started = _rt.TimeProvider.GetTimestamp();
        Deadline deadline = Deadline.Start(_rt.TimeProvider, timeout, cancellationToken);
        CancellationToken token = deadline.Token;
        CallDeadline announced = deadline.Announce(_rt.TimeProvider, timeout); // a verifier may use a store or embedder too

        // The token is only cooperative: run the verifier off the caller's stack and race it against the clock, so a verifier that blocks or ignores its token cannot hold the caller up.
        // However the race ends, the verifier's token is cancelled and released only once the verifier itself ended (ReleaseAfter in the finally block).
        Task<ChatHitVerdict> run = Task.Run(() => verifier.VerifyAsync(hit, token).AsTask(), CancellationToken.None);
        try
        {
            // Counted from before the verifier started, so a wait that begins late still ends on time.
            TimeSpan left = timeout - _rt.TimeProvider.GetElapsedTime(started);
            ChatHitVerdict verdict = await run.WaitAsync(left > TimeSpan.Zero ? left : TimeSpan.Zero, _rt.TimeProvider, cancellationToken).ConfigureAwait(false);
            if (verdict.Accepted)
            {
                return null;
            }

            string code = string.IsNullOrWhiteSpace(verdict.Code) ? ChatConstants.Codes.Serve.VerifierRejected : verdict.Code;
            return new Refusal(code.Length > ChatConstants.Limits.MaxRejectionCodeChars ? code[..ChatConstants.Limits.MaxRejectionCodeChars] : code);
        }
        catch (TimeoutException)
        {
            announced.MarkPassed();
            return Undecided(prepared, ChatConstants.Codes.Serve.VerifierTimeout, ChatConstants.Reasons.Timeout, null, timeout);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException ex)
        {
            return Undecided(prepared, ChatConstants.Codes.Serve.VerifierTimeout, ChatConstants.Reasons.Timeout, ex, timeout);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return Undecided(prepared, ChatConstants.Codes.Serve.VerifierError, ChatConstants.Reasons.Error, ex, timeout);
        }
        finally
        {
            deadline.ReleaseAfter(run);
        }
    }

    private Refusal Undecided(PreparedChatRequest prepared, string code, string fallbackReason, Exception? exception, TimeSpan timeout)
    {
        _rt.RecordFallback(prepared, ChatConstants.Stages.Verifier, fallbackReason, exception, timeout);
        return new Refusal(code, fallbackReason);
    }

    private readonly record struct Candidate(CacheEntry Entry, CacheMatchKind Match, float Similarity, TimeSpan? Age);

    private readonly record struct Refusal(string Code, string? FallbackReason = null);
}
