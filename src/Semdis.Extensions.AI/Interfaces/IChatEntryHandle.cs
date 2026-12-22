namespace Semdis.Extensions.AI.Interfaces;

/// <summary>
/// A way to remove one cached chat answer, for example after a user reports it as wrong. It shows the entry id and nothing about the scope the entry belongs to.
/// It works only in the process that created it and cannot be saved and restored.
/// </summary>
public interface IChatEntryHandle
{
    /// <summary>Gets the id of the entry.</summary>
    Guid EntryId { get; }

    /// <summary>Removes this one entry from the store.</summary>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <returns><see langword="true"/> when removed; <see langword="false"/> when the store no longer holds the entry (removed, replaced or evicted). An expired entry that the store has not cleaned up yet still counts as removed.</returns>
    /// <remarks>A store failure is thrown to the caller.</remarks>
    ValueTask<bool> RemoveAsync(CancellationToken cancellationToken = default);
}
