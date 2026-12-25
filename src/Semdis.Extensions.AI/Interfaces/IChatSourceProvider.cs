using Semdis.Abstractions.Results;
using Semdis.Extensions.AI.Sources;

namespace Semdis.Extensions.AI.Interfaces;

/// <summary>
/// Adds the documents that the application itself put into the prompt to an answer that is about to be cached. It fails closed: when it throws, or takes
/// longer than the admission deadline, the answer is not cached. The caller always gets the answer.
/// </summary>
public interface IChatSourceProvider
{
    /// <summary>Gets the sources of a fresh answer.</summary>
    /// <param name="context">The request, the answer and what the model cited.</param>
    /// <param name="cancellationToken">Cancelled when the admission deadline passes or the caller cancels.</param>
    /// <returns>
    /// The sources; empty when there are none. A source with the id of a cited one is joined with it: its own values win, and what it leaves out, such as the
    /// places in the answer, is taken from the citation. When you return several passages of one document, a citation is joined with the passage that contains
    /// its snippet. A citation that could mean more than one of them stays a source of its own.
    /// </returns>
    ValueTask<IReadOnlyCollection<CachedSource>> GetSourcesAsync(ChatSourceContext context, CancellationToken cancellationToken);
}
