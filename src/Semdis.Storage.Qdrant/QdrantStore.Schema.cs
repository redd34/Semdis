using System.Globalization;
using Grpc.Core;
using Qdrant.Client.Grpc;
using Semdis.Storage.Qdrant.Constants;

namespace Semdis.Storage.Qdrant;

public partial class QdrantStore
{
    /// <summary>
    /// Checks the server version, then creates the two collections and their payload indexes, or with
    /// <see cref="QdrantStoreOptions.CreateCollections"/> off checks that the collections exist. A record collection with other
    /// vectors than the cache's embedder makes is refused, as is a strict mode that forbids what the store does, and more than one
    /// replica unless <see cref="QdrantStoreOptions.AllowReplication"/> is set. A collection that acknowledges writes on fewer than all of its replicas has its write consistency factor raised, or with
    /// <see cref="QdrantStoreOptions.CreateCollections"/> off is refused.
    /// </summary>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <returns>A task that completes when the store is ready.</returns>
    /// <exception cref="InvalidOperationException">The server is too old, or a collection is missing or cannot be used.</exception>
    protected override async ValueTask InitializeAsync(CancellationToken cancellationToken)
    {
        await RequireServerAsync(cancellationToken).ConfigureAwait(false);
        await RequireCollectionAsync(_records, _dimensions, cancellationToken).ConfigureAwait(false);
        await RequireCollectionAsync(_states, QdrantConstants.Limits.StateDimensions, cancellationToken).ConfigureAwait(false);
        if (!_createCollections)
        {
            return;
        }

        // Every filtered field has an index, which Qdrant Cloud requires. Creating one that is there changes nothing, so this also
        // completes a creation that was interrupted.
        await IndexAsync(_records, QdrantConstants.Names.Scope, PayloadSchemaType.Keyword, new PayloadIndexParams { KeywordIndexParams = new() { IsTenant = true } }, cancellationToken).ConfigureAwait(false);
        await IndexAsync(_records, QdrantConstants.Names.EntryId, PayloadSchemaType.Keyword, parameters: null, cancellationToken).ConfigureAwait(false);
        await IndexAsync(_records, QdrantConstants.Names.ScopeVersion, PayloadSchemaType.Integer, parameters: null, cancellationToken).ConfigureAwait(false);
        await IndexAsync(_records, QdrantConstants.Names.ExpiresAt, PayloadSchemaType.Integer, parameters: null, cancellationToken).ConfigureAwait(false);
        await IndexAsync(_records, QdrantConstants.Names.Tags, PayloadSchemaType.Keyword, parameters: null, cancellationToken).ConfigureAwait(false);
        await IndexAsync(_states, QdrantConstants.Names.StateVersion, PayloadSchemaType.Integer, parameters: null, cancellationToken).ConfigureAwait(false);
    }

    private async Task RequireServerAsync(CancellationToken cancellationToken)
    {
        HealthCheckReply health = await _client.HealthAsync(cancellationToken).ConfigureAwait(false);
        if (!Version.TryParse(health.Version.Split(QdrantConstants.Names.VersionSuffixStart)[0], out Version? version)
            || version < QdrantConstants.Limits.MinimumServer)
        {
            throw new InvalidOperationException(string.Format(CultureInfo.InvariantCulture, QdrantConstants.Messages.ServerTooOld, health.Version, QdrantConstants.Limits.MinimumServer));
        }
    }

    // Dot keeps a vector as it is given (Cosine would normalize it again), and every vector the base writes has unit length.
    private async Task RequireCollectionAsync(string collection, ulong dimensions, CancellationToken cancellationToken)
    {
        if (!await _client.CollectionExistsAsync(collection, cancellationToken).ConfigureAwait(false))
        {
            if (!_createCollections)
            {
                throw new InvalidOperationException(string.Format(CultureInfo.InvariantCulture, QdrantConstants.Messages.CollectionMissing, collection));
            }

            try
            {
                await _client.CreateCollectionAsync(collection, new VectorParams { Size = dimensions, Distance = Distance.Dot }, cancellationToken: cancellationToken).ConfigureAwait(false);
            }
            catch (RpcException exception) when (exception.StatusCode == StatusCode.AlreadyExists)
            {
                // Another instance created it first. It is checked below like any collection that was there.
            }
        }

        CollectionInfo info = await _client.GetCollectionInfoAsync(collection, cancellationToken).ConfigureAwait(false);
        VectorParams? vectors = info.Config.Params.VectorsConfig?.Params;
        if (vectors is not { Distance: Distance.Dot, Datatype: Datatype.Default or Datatype.Float32 } || vectors.Size != dimensions)
        {
            throw new InvalidOperationException(string.Format(CultureInfo.InvariantCulture, QdrantConstants.Messages.CollectionMismatch, collection, dimensions));
        }

        RequireStrictMode(collection, info.Config.StrictModeConfig);

        uint replicas = info.Config.Params.ReplicationFactor;
        if (!_allowReplication)
        {
            // A shard can be copied to another node by hand, whatever the factor says.
            CollectionClusterInfoResponse shards = await _client.GetCollectionClusterSetupInfoAsync(collection, cancellationToken).ConfigureAwait(false);
            replicas = shards.LocalShards.Select(shard => shard.ShardId)
                .Concat(shards.RemoteShards.Select(shard => shard.ShardId))
                .CountBy(id => id)
                .Aggregate(replicas, (most, shard) => Math.Max(most, (uint)shard.Value));
        }

        if (replicas > 1 && !_allowReplication)
        {
            throw new InvalidOperationException(string.Format(CultureInfo.InvariantCulture, QdrantConstants.Messages.Replicated, collection, replicas));
        }

        uint acknowledging = info.Config.Params.WriteConsistencyFactor;

        // With a lower factor a write succeeds although some replicas do not have it yet.
        if (acknowledging < replicas)
        {
            if (!_createCollections)
            {
                throw new InvalidOperationException(string.Format(CultureInfo.InvariantCulture, QdrantConstants.Messages.WeakWrites, collection, acknowledging, replicas));
            }

            await _client.UpdateCollectionAsync(collection, collectionParams: new CollectionParamsDiff { WriteConsistencyFactor = replicas }, cancellationToken: cancellationToken).ConfigureAwait(false);
        }
    }

    private void RequireStrictMode(string collection, StrictModeConfig? strict)
    {
        if (strict is not { Enabled: true })
        {
            return;
        }

        if ((strict.HasSearchAllowExact && !strict.SearchAllowExact)
            || (strict.HasMaxQueryLimit && strict.MaxQueryLimit < QdrantConstants.Limits.ScrollPage)
            || (strict.HasFilterMaxConditions && strict.FilterMaxConditions < QdrantConstants.Limits.MinimumFilterConditions))
        {
            throw new InvalidOperationException(string.Format(
                CultureInfo.InvariantCulture,
                QdrantConstants.Messages.StrictMode,
                collection,
                QdrantConstants.Limits.ScrollPage,
                QdrantConstants.Limits.MinimumFilterConditions));
        }

        if (strict.HasMaxQueryLimit && string.Equals(collection, _records, StringComparison.Ordinal))
        {
            _maxQueryLimit = Math.Min(_maxQueryLimit, strict.MaxQueryLimit);
        }
    }

    private async Task IndexAsync(string collection, string field, PayloadSchemaType type, PayloadIndexParams? parameters, CancellationToken cancellationToken)
        => Require(await _client.CreatePayloadIndexAsync(collection, field, type, parameters, wait: true, ordering: WriteOrderingType.Strong, cancellationToken: cancellationToken).ConfigureAwait(false));
}
