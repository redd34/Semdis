using Semdis.Abstractions.Caching;
using Semdis.Abstractions.Results;
using Semdis.Extensions.AI.Constants;
using Semdis.Extensions.AI.Interfaces;
using Semdis.Extensions.AI.Sources;
using Semdis.Resilience;

namespace Semdis.Extensions.AI.Runtime;

/// <content>The sources that the application adds to an answer before it is stored.</content>
public partial class ObserveSession
{
    // Runs inside admission: whatever this throws means that the answer is not stored, because it would be stored without some of its sources.
    private async ValueTask<CachedResponse> WithOwnSourcesAsync(IChatSourceProvider provider, CachedResponse response, long start, TimeSpan deadline)
    {
        var context = new ChatSourceContext(prepared.ResolverView ?? prepared.View, response.Text, response.Sources);
        TimeSpan left = Left(start, deadline);

        // As for the write: the token is not linked to the caller's, and the work is raced against the clock off the caller's stack. That includes
        // reading the list, which is the application's object too.
        Deadline d = Deadline.Start(rt.TimeProvider, left, CancellationToken.None);
        CancellationToken token = d.Token;
        CallDeadline? announced = null;
        Task<CachedResponse>? run = null;
        InRequestFlow(() =>
        {
            announced = d.Announce(rt.TimeProvider, left); // the provider may ask a database
            run = Task.Run(async () => WithSources(response, await provider.GetSourcesAsync(context, token).ConfigureAwait(false)), CancellationToken.None);
        });
        try
        {
            CachedResponse complete = await run!.WaitAsync(Left(start, deadline), rt.TimeProvider, cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            if (Left(start, deadline) > TimeSpan.Zero)
            {
                return complete;
            }
        }
        catch (TimeoutException) when (!run!.IsCompleted || Left(start, deadline) <= TimeSpan.Zero)
        {
            announced!.MarkPassed();
        }
        finally
        {
            d.ReleaseAfter(run!);
        }

        throw new OperationCanceledException(); // nothing is left of the deadline for the write
    }

    // The request state as it was when the scope was resolved. A stream can be read on by someone else, and the end of it runs in their async flow:
    // the sources of one user must not go into the scope of another.
    private void InRequestFlow(Action action)
    {
        if (_requestFlow is not null)
        {
            ExecutionContext.Run(_requestFlow, static state => ((Action)state!)(), action);
            return;
        }

        // The application switched the flow off for the request, so there is no state to give, and that of the current reader is not it.
        using AsyncFlowControl? flow = ExecutionContext.IsFlowSuppressed() ? null : ExecutionContext.SuppressFlow();
        action();
    }

    private static CachedResponse WithSources(CachedResponse response, IReadOnlyCollection<CachedSource>? provided)
    {
        // One more than any cache saves is enough for the cache to refuse the answer.
        CachedSource[] own = [.. (provided ?? throw new InvalidOperationException(ChatConstants.Messages.SourceProviderReturnedNull)).Take(CacheEntryOptions.MaxSources + 1)];
        if (own.Length == 0)
        {
            return response;
        }

        List<CachedSource> merged = Merge(own, response.Sources);
        return merged.Exists(source => source.Citations.Any(span => span.End > response.Text.Length))
            ? throw new InvalidOperationException(ChatConstants.Messages.SourceOutsideAnswer)
            : new CachedResponse(response.Text, merged).WithUsage(response.Usage);
    }

    // The application knows its documents better than the model does, so its values win. The model knows which passage it cited where, so a citation is
    // joined with a source only when it can mean no other; otherwise it stays a source of its own.
    private static List<CachedSource> Merge(CachedSource[] own, IReadOnlyList<CachedSource> cited)
    {
        ILookup<string, CachedSource> documents = own.ToLookup(source => source.Id, StringComparer.Ordinal);
        ILookup<CachedSource, CachedSource> joined = cited
            .Select(citation => (Citation: citation, Source: SourceOf(citation, documents[citation.Id])))
            .Where(pair => pair.Source is not null)
            .ToLookup(pair => pair.Source!, pair => pair.Citation, (IEqualityComparer<CachedSource>)ReferenceEqualityComparer.Instance);

        var merged = new List<CachedSource>(own.Length + cited.Count);
        foreach (CachedSource source in own)
        {
            CachedSource[] citations = [.. joined[source]];
            if (citations.Length == 0)
            {
                merged.Add(source);
            }
            else if (source.Passage is null)
            {
                merged.AddRange(citations.Select(citation => Completed(source, [citation]))); // each citation keeps its own passage
            }
            else
            {
                merged.Add(Completed(source, citations));
            }
        }

        // The rest are other documents, or passages of a known document. The latter still get what all its passages agree on.
        var used = new HashSet<CachedSource>(joined.SelectMany(group => group), (IEqualityComparer<CachedSource>)ReferenceEqualityComparer.Instance);
        merged.AddRange(cited.Where(citation => !used.Contains(citation)).Select(citation => citation with
        {
            Uri = Agreed(documents[citation.Id], source => source.Uri) ?? citation.Uri,
            Title = Agreed(documents[citation.Id], source => source.Title) ?? citation.Title,
            Version = Agreed(documents[citation.Id], source => source.Version),
        }));
        return merged;
    }

    private static string? Agreed(IEnumerable<CachedSource> passages, Func<CachedSource, string?> field)
    {
        string?[] values = [.. passages.Select(field).Distinct(StringComparer.Ordinal)];
        return values.Length == 1 ? values[0] : null;
    }

    // The one source that a citation can mean, or null.
    private static CachedSource? SourceOf(CachedSource citation, IEnumerable<CachedSource> document)
    {
        CachedSource[] passages = [.. document];
        if (citation.Passage is null || passages is [{ Passage: null }])
        {
            return passages.Length == 1 ? passages[0] : null;
        }

        CachedSource[] containing = Array.FindAll(passages, source => source.Passage?.Contains(citation.Passage, StringComparison.Ordinal) == true);
        return containing.Length == 1 ? containing[0] : null;
    }

    private static CachedSource Completed(CachedSource own, CachedSource[] citations) => own with
    {
        Uri = own.Uri ?? Array.Find(citations, citation => citation.Uri is not null)?.Uri,
        Title = own.Title ?? Array.Find(citations, citation => citation.Title is not null)?.Title,
        Passage = own.Passage ?? citations[0].Passage,
        Citations = own.Citations.Count > 0 ? own.Citations : [.. citations.SelectMany(citation => citation.Citations)],
    };
}
