using System.Globalization;
using Semdis.Abstractions.Constants;
using Semdis.Abstractions.Scoping;

namespace Semdis.Abstractions.Interfaces;

/// <summary>A named cache with an embedding model. Use <see cref="ForScope"/> to get a scoped handle.</summary>
public interface ISemdisCache
{
    /// <summary>Gets the cache name.</summary>
    string Name { get; }

    /// <summary>Gets a handle bound to <paramref name="scope"/>. Handles are cheap and interchangeable: the cache remembers a bounded number of them (so repeated calls for the same scope normally return the same instance), and past that bound it returns a new handle per call. Do not rely on reference equality.</summary>
    /// <param name="scope">The scope.</param>
    /// <returns>The handle.</returns>
    ISemdisScopedCache ForScope(SemdisScope scope);

    /// <summary>
    /// Removes every cached answer of a tenant from this cache, over all its scopes, also those that the chat middleware wrote. An answer that
    /// <c>GetOrCreateAsync</c> is computing when the call begins is not stored afterwards.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The same holds for the chat middleware once it has read the scope version, which it does right after the scope resolver. In Observe mode
    /// the model call starts at the same time as the resolver, so the answer to a chat request that has only just begun can still be stored. To
    /// be sure, stop the traffic of the tenant first, or call this again when those requests have ended.
    /// </para>
    /// <para>
    /// An answer that you compute yourself and store with <see cref="ISemdisScopedCache.SetAsync"/> after the call is new to the cache and is
    /// stored, unless you pass the scope version you read before you computed it (<see cref="Caching.CacheEntryOptions.ExpectedScopeVersion"/>).
    /// </para>
    /// <para>
    /// It covers this one cache. An application with several calls it for each name of <see cref="ISemdisCacheProvider.Names"/>. An in-memory
    /// cache is one per process, so every process has to make the call.
    /// </para>
    /// <para>
    /// <b>After an upgrade from a version without this method, the first call on a database deletes the answers of every tenant that were stored
    /// before the upgrade</b>, because nobody can tell whose they are. An application instance of such a version can still store an answer of the
    /// tenant afterwards: upgrade every instance first, and call this again when the last old one has stopped.
    /// </para>
    /// <para>When it throws, a part of the answers can be gone and the rest can still be read: call it again.</para>
    /// </remarks>
    /// <param name="tenantId">
    /// The tenant, exactly as the scopes have it (<see cref="SemdisScope.TenantId"/>). An application that puts a hash of the id into its scopes
    /// passes the same hash here.
    /// </param>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <returns>The number removed, expired answers included. <c>0</c> is also the answer for a tenant id that nobody used, so it can mean a wrong id.</returns>
    /// <exception cref="NotSupportedException">The store of this cache does not support it. Nothing was removed.</exception>
    /// <exception cref="InvalidOperationException">The table of the store was made by an earlier version and could not be upgraded. Nothing was removed.</exception>
    ValueTask<int> RemoveTenantAsync(string tenantId, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException(string.Format(CultureInfo.InvariantCulture, AbstractionsConstants.Messages.TenantRemovalNotSupported, GetType().Name));

    /// <summary>Removes expired entries and compacts internal structures.</summary>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <returns>The number of expired entries removed.</returns>
    ValueTask<int> CompactAsync(CancellationToken cancellationToken = default);
}
