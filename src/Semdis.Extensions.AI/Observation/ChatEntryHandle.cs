using System.Diagnostics;
using Semdis.Extensions.AI.Interfaces;

namespace Semdis.Extensions.AI.Observation;

/// <summary>The handle of one entry. The scope stays inside the removal delegate, so printing or serialising the handle never shows it.</summary>
public class ChatEntryHandle : IChatEntryHandle
{
    // Hidden from the debugger: the delegate's target holds the scope.
    [DebuggerBrowsable(DebuggerBrowsableState.Never)]
    private readonly Func<CancellationToken, ValueTask<bool>> _remove;

    /// <summary>Initializes a new instance of the <see cref="ChatEntryHandle"/> class.</summary>
    /// <param name="entryId">The id of the entry.</param>
    /// <param name="remove">Removes that entry and reports whether it was there.</param>
    public ChatEntryHandle(Guid entryId, Func<CancellationToken, ValueTask<bool>> remove)
    {
        ArgumentNullException.ThrowIfNull(remove);
        EntryId = entryId;
        _remove = remove;
    }

    /// <inheritdoc/>
    public Guid EntryId { get; }

    /// <inheritdoc/>
    public virtual ValueTask<bool> RemoveAsync(CancellationToken cancellationToken = default) => _remove(cancellationToken);

    /// <summary>Returns the entry id.</summary>
    /// <returns>The entry id.</returns>
    public override string ToString() => EntryId.ToString();
}
