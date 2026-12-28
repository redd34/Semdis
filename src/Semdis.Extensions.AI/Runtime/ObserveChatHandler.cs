using System.Runtime.CompilerServices;
using Microsoft.Extensions.AI;
using Semdis.Abstractions.Results;
using Semdis.Extensions.AI.Admission;
using Semdis.Extensions.AI.Constants;
using Semdis.Extensions.AI.Interfaces;

namespace Semdis.Extensions.AI.Runtime;

/// <summary>
/// Mode Observe: measures what the cache would have done and never changes what the caller gets. The inner client is called exactly once on every path,
/// with the caller's own token, and its response and exceptions are never altered.
/// </summary>
/// <param name="rt">The runtime.</param>
public class ObserveChatHandler(IChatRuntime rt) : IChatModeHandler
{
    // Read once, so a cache whose property throws fails when the client is built and never during a request. A cache that does not tell, because it
    // hides its engine, counts as one that saves none: then no citation is lost.
    private readonly bool _keepsSources = rt.Engine is { KeepsSources: true };

    /// <inheritdoc/>
    public async Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(messages);
        IReadOnlyList<ChatMessage> list = Materialize(messages);
        ChatRuntimeSettings settings = rt.Settings;
        PreparedChatRequest prepared = rt.Prepare(list, options, streaming: false, settings);
        rt.StartActivity(prepared);
        var session = new ObserveSession(rt, prepared, cancellationToken);
        try
        {
            session.StartProbe();
            if (await TryServeAsync(session, prepared, cancellationToken).ConfigureAwait(false) is { } served && Replay(session, prepared, served) is { } replayed)
            {
                session.Emit();
                return replayed;
            }

            await session.BeforeProviderAsync().ConfigureAwait(false);
            ChatResponse response;
            session.ProviderStarting();
            try
            {
                response = await rt.Inner.GetResponseAsync(list, options, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                session.ProviderFailed(ex);
                throw;
            }

            session.ProviderSucceeded();
            session.InputTokens = response.Usage?.InputTokenCount;
            session.OutputTokens = response.Usage?.OutputTokenCount;
            session.ResponseModelId = response.ModelId;
            if (session.Eligible)
            {
                await session.AfterProviderAsync().ConfigureAwait(false);
                if (TryCandidateOf(session, response, options) is { } candidate)
                {
                    await session.AdmitAsync(candidate.Facts, () => new CachedResponse(response.Text, candidate.Sources).WithUsage(UsageOf(session))).ConfigureAwait(false);
                }
            }

            session.Emit();
            return response;
        }
        catch (Exception ex)
        {
            await session.FailAsync(ex).ConfigureAwait(false);
            throw;
        }
    }

    /// <inheritdoc/>
    public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(messages);
        IReadOnlyList<ChatMessage> list = Materialize(messages);
        ChatRuntimeSettings settings = rt.Settings;
        PreparedChatRequest prepared = rt.Prepare(list, options, streaming: true, settings);
        if (prepared.Bypass is not null)
        {
            // A bypassed stream is the inner stream itself: no wrapper, no buffering. The outcome is published at call time (the provider result is not tracked).
            rt.StartActivity(prepared);
            var bypass = new ObserveSession(rt, prepared, cancellationToken);
            bypass.Emit();
            return rt.Inner.GetStreamingResponseAsync(list, options, cancellationToken);
        }

        return StreamAsync(list, options, prepared, cancellationToken);
    }

    /// <summary>
    /// A hook that runs right after the probe started and before the provider is called. Return an answer to serve it without calling the provider, or <see langword="null"/> to go on and call the provider exactly once.
    /// Observe mode never serves, so this returns <see langword="null"/>; the serve handler overrides it.
    /// </summary>
    /// <param name="session">The session of the request.</param>
    /// <param name="prepared">The prepared request.</param>
    /// <param name="cancellationToken">The caller's token.</param>
    /// <returns>The answer to serve, or <see langword="null"/>.</returns>
    protected virtual ValueTask<ChatServedAnswer?> TryServeAsync(IObserveSession session, PreparedChatRequest prepared, CancellationToken cancellationToken) => ValueTask.FromResult<ChatServedAnswer?>(null);

    private static IReadOnlyList<ChatMessage> Materialize(IEnumerable<ChatMessage> messages) => messages as IReadOnlyList<ChatMessage> ?? [.. messages];

    // A number that makes no sense is dropped alone: the answer is still worth keeping.
    private static TokenUsage? UsageOf(ObserveSession session)
    {
        long? input = session.InputTokens >= 0 ? session.InputTokens : null;
        long? output = session.OutputTokens >= 0 ? session.OutputTokens : null;
        return input is null && output is null ? null : new TokenUsage { InputTokens = input, OutputTokens = output };
    }

    // A malformed provider response (a null message, say) only makes admission fail: the caller still gets the response exactly as the provider sent it.
    private (ChatAdmissionCandidate Facts, IReadOnlyList<CachedSource> Sources)? TryCandidateOf(ObserveSession session, ChatResponse response, ChatOptions? options)
    {
        try
        {
            return CandidateOf(response, options);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            session.AdmissionFailed(ex);
            return null;
        }
    }

    // A replay factory that fails turns the hit into a rejected one before anything was returned, so the provider is called exactly once instead.
    private ChatResponse? Replay(IObserveSession session, PreparedChatRequest prepared, ChatServedAnswer served)
    {
        try
        {
            ChatResponse response = rt.Dependencies.Replay.CreateResponse(served) ?? throw new InvalidOperationException(ChatConstants.Messages.ReplayReturnedNull);
            return KeepsSources(served, response.Messages.SelectMany(message => message.Contents)) ? response : throw new InvalidOperationException(ChatConstants.Messages.ReplayDroppedSources);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            ReplayFailed(session, prepared, ex);
            return null;
        }
    }

    // Every update is built before the first one is yielded, so a factory (or a list) that fails part way is still a failure before any content,
    // and falls back to the provider. A served stream is therefore never cut short and never delivered twice.
    private ChatResponseUpdate[]? ReplayUpdates(IObserveSession session, PreparedChatRequest prepared, ChatServedAnswer served)
    {
        try
        {
            ChatResponseUpdate[] updates = [.. rt.Dependencies.Replay.CreateUpdates(served, prepared.Settings.Options.ReplayChunkChars)];
            if (updates.Length == 0)
            {
                throw new InvalidOperationException(ChatConstants.Messages.ReplayReturnedNull);
            }

            return KeepsSources(served, updates.SelectMany(update => update.Contents)) ? updates : throw new InvalidOperationException(ChatConstants.Messages.ReplayDroppedSources);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            ReplayFailed(session, prepared, ex);
            return null;
        }
    }

    // An answer saved with sources is never served without them, whoever rebuilds it.
    private static bool KeepsSources(ChatServedAnswer served, IEnumerable<AIContent> contents) =>
        served.Sources.Count == 0 || contents.Any(content => content.Annotations?.Any(annotation => annotation is CitationAnnotation) == true);

    private void ReplayFailed(IObserveSession session, PreparedChatRequest prepared, Exception exception)
    {
        session.MarkHitRejected(ChatConstants.Codes.Serve.ReplayError, ChatConstants.Reasons.Error, ChatConstants.Stages.Replay);
        rt.RecordFallback(prepared, ChatConstants.Stages.Replay, ChatConstants.Reasons.Error, exception, TimeSpan.Zero);
    }

    private (ChatAdmissionCandidate Facts, IReadOnlyList<CachedSource> Sources) CandidateOf(ChatResponse response, ChatOptions? options)
    {
        var citations = new CitationReader(_keepsSources);
        if (response.Messages.Count > 1 && response.Messages.SelectMany(message => message.Contents).Any(content => content.Annotations is { Count: > 0 }))
        {
            // The text of several messages has a line break between them, so a position in one message is not a position in the answer.
            citations.GiveUp();
        }

        bool nonText = false;
        int offset = 0;
        foreach (AIContent content in response.Messages.SelectMany(message => message.Contents))
        {
            if (content is TextContent || CitationReader.CarriesOnlyCitations(content))
            {
                citations.Add(content, offset);
                offset += (content as TextContent)?.Text.Length ?? 0;
            }
            else
            {
                nonText |= content is not (TextReasoningContent or UsageContent);
            }
        }

        IReadOnlyList<CachedSource>? sources = citations.Finish(offset);
        bool single = response.Messages.Count == 1 && response.Messages[0].Role == ChatRole.Assistant;
        string text = response.Text;
        int length = string.IsNullOrWhiteSpace(text) ? 0 : text.Length; // a blank answer counts as empty
        var facts = new ChatAdmissionCandidate(
            response.FinishReason,
            nonText || sources is null,
            response.ContinuationToken is not null,
            options?.AllowBackgroundResponses == true,
            length,
            Truncated: false,
            single)
        {
            HasConversationId = response.ConversationId is not null,
            HasUnsupportedCitation = _keepsSources && sources is null,
        };
        return (facts, sources ?? []);
    }

    private async IAsyncEnumerable<ChatResponseUpdate> StreamAsync(
        IReadOnlyList<ChatMessage> list,
        ChatOptions? options,
        PreparedChatRequest prepared,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        rt.StartActivity(prepared);
        var session = new ObserveSession(rt, prepared, cancellationToken);
        var accumulator = new StreamAccumulator(prepared.Settings.Options.MaxStreamBufferChars, _keepsSources);
        IAsyncEnumerator<ChatResponseUpdate>? enumerator = null;
        try
        {
            session.StartProbe();
            if (await TryServeAsync(session, prepared, cancellationToken).ConfigureAwait(false) is { } served && ReplayUpdates(session, prepared, served) is { } replay)
            {
                // The outcome is published before the first update, so the overhead it reports is the time to the first token.
                session.Emit();
                foreach (ChatResponseUpdate replayed in replay)
                {
                    yield return replayed;
                }

                yield break;
            }

            await session.BeforeProviderAsync().ConfigureAwait(false);
            session.ProviderStarting();
            try
            {
                enumerator = rt.Inner.GetStreamingResponseAsync(list, options, cancellationToken).GetAsyncEnumerator(cancellationToken);
            }
            catch (Exception ex)
            {
                session.ProviderFailed(ex);
                throw;
            }

            while (true)
            {
                bool more;
                try
                {
                    more = await enumerator.MoveNextAsync().ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    session.ProviderFailed(ex);
                    throw;
                }

                if (!more)
                {
                    break;
                }

                ChatResponseUpdate update = enumerator.Current;
                Accumulate(accumulator, update);
                yield return update;
            }

            // Reached only on a clean end of the stream, never in a finally block.
            session.ProviderSucceeded();
            session.InputTokens = accumulator.InputTokens;
            session.OutputTokens = accumulator.OutputTokens;
            session.ResponseModelId = accumulator.ModelId;
            await session.AfterProviderAsync().ConfigureAwait(false);
            IReadOnlyList<CachedSource>? sources = accumulator.Sources;
            await session.AdmitAsync(
                new ChatAdmissionCandidate(
                    accumulator.FinishReason,
                    accumulator.HasNonText || accumulator.HasUnsupportedCitation,
                    accumulator.HasContinuationToken,
                    options?.AllowBackgroundResponses == true,
                    accumulator.TextLength,
                    accumulator.Truncated,
                    accumulator.HasAssistantMessage)
                {
                    HasConversationId = accumulator.HasConversationId,
                    HasUnsupportedCitation = accumulator.HasUnsupportedCitation,
                },
                () => new CachedResponse(accumulator.Text(), sources ?? []).WithUsage(UsageOf(session))).ConfigureAwait(false);
            session.Emit();
        }
        finally
        {
            try
            {
                if (enumerator is not null)
                {
                    await enumerator.DisposeAsync().ConfigureAwait(false);
                }
            }
            finally
            {
                if (!session.Emitted)
                {
                    // The consumer stopped early, or the call ended abnormally before the one outcome was emitted: no admission. Runs even when the inner dispose throws.
                    session.ProviderAbandonedIfStarted();
                    await session.AbandonAsync().ConfigureAwait(false);
                    session.Emit();
                }
            }
        }
    }

    private static void Accumulate(StreamAccumulator accumulator, ChatResponseUpdate update)
    {
        try
        {
            accumulator.Add(update);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // Side accumulation can never break the stream; an inconsistent buffer is simply not admitted.
            accumulator.Poison();
        }
    }
}
