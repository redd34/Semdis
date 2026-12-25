using Semdis.Abstractions.Results;
using Semdis.Extensions.AI.Constants;
using Semdis.Extensions.AI.Sources;
using Semdis.Resilience;

namespace Semdis.Extensions.AI.Runtime;

/// <content>The sources that the application adds to an answer before it is stored.</content>
public partial class ObserveSession
{
    // Runs inside admission: whatever this throws means that the answer is not stored, because it would be stored without some of its sources.
    private async ValueTask<CachedResponse> WithOwnSourcesAsync(CachedResponse response, long start, TimeSpan deadline)
    {
        if (rt.Dependencies.SourceProvider is not { } provider || rt.Engine is not { KeepsSources: true })
        {
            return response;
        }

        var context = new ChatSourceContext(prepared.ResolverView ?? prepared.View, response.Text, response.Sources);
        TimeSpan left = Left(start, deadline);
        Deadline d = Deadline.Start(rt.TimeProvider, left, cancellationToken);
        CancellationToken token = d.Token;
        CallDeadline announced = d.Announce(rt.TimeProvider, left); // the provider may ask a database

        // Off the caller's stack and raced against the clock, like the write after it. Task.Run keeps the caller's async flow, so the provider sees its request state.
        Task<IReadOnlyCollection<CachedSource>> run = Task.Run(() => provider.GetSourcesAsync(context, token).AsTask(), CancellationToken.None);
        try
        {
            IReadOnlyCollection<CachedSource> own = await run.WaitAsync(Left(start, deadline), rt.TimeProvider, cancellationToken).ConfigureAwait(false)
                ?? throw new InvalidOperationException(ChatConstants.Messages.SourceProviderReturnedNull);
            if (Left(start, deadline) > TimeSpan.Zero)
            {
                return own.Count == 0 ? response : new CachedResponse(response.Text, Merge(own, response.Sources));
            }
        }
        catch (TimeoutException) when (!run.IsCompleted)
        {
            announced.MarkPassed();
        }
        finally
        {
            d.ReleaseAfter(run);
        }

        throw new OperationCanceledException(); // nothing is left of the deadline for the write
    }

    // The application knows its documents better than the model does, so its values win. The model knows where it cited them.
    private static List<CachedSource> Merge(IReadOnlyCollection<CachedSource> own, IReadOnlyList<CachedSource> cited)
    {
        ILookup<string, CachedSource> citations = cited.ToLookup(source => source.Id, StringComparer.Ordinal);
        var ids = new HashSet<string>(StringComparer.Ordinal);
        var merged = new List<CachedSource>(own.Count + cited.Count);
        foreach (CachedSource source in own)
        {
            // Of several passages of one document, the first gets the places that cite the document.
            merged.Add(ids.Add(source.Id) && citations.Contains(source.Id) ? Completed(source, [.. citations[source.Id]]) : source);
        }

        merged.AddRange(cited.Where(source => !ids.Contains(source.Id)));
        return merged;
    }

    private static CachedSource Completed(CachedSource own, CachedSource[] cited) => own with
    {
        Uri = own.Uri ?? Array.Find(cited, source => source.Uri is not null)?.Uri,
        Title = own.Title ?? Array.Find(cited, source => source.Title is not null)?.Title,
        Passage = own.Passage ?? Array.Find(cited, source => source.Passage is not null)?.Passage,
        Citations = own.Citations.Count > 0 ? own.Citations : [.. cited.SelectMany(source => source.Citations)],
    };
}
