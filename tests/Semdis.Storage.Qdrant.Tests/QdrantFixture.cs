using System.Collections.Concurrent;
using Qdrant.Client;
using Testcontainers.Qdrant;

[assembly: AssemblyFixture(typeof(Semdis.Storage.Qdrant.Tests.QdrantFixture))]

namespace Semdis.Storage.Qdrant.Tests;

/// <summary>
/// One Qdrant in Docker for the whole test run, or the server named by <see cref="ConnectionVariable"/> when it is set. Each test
/// uses its own collection prefix, so stores never see each other's collections. Without Docker every test that needs the server is
/// skipped with the reason, unless <see cref="RequireDockerVariable"/> is <c>true</c> (the Linux CI job sets it), in which case the
/// run fails, so a broken provider cannot hide behind a skip.
/// </summary>
public sealed class QdrantFixture : IAsyncLifetime
{
    /// <summary>The environment variable that turns a missing Docker into a failure.</summary>
    public const string RequireDockerVariable = "SEMDIS_REQUIRE_DOCKER";

    /// <summary>The environment variable with the gRPC address of a Qdrant, such as http://localhost:6334, used instead of Docker.</summary>
    public const string ConnectionVariable = "SEMDIS_QDRANT_CONNECTION";

    /// <summary>The pinned Qdrant image.</summary>
    public const string Image = "qdrant/qdrant:v1.20.0";

    private QdrantContainer? _container;
    private QdrantClient? _client;
    private Uri? _address;
    private string? _skipReason;
    private readonly ConcurrentBag<string> _prefixes = [];

    /// <summary>Gets the shared client. Call <see cref="RequireServer"/> first.</summary>
    public QdrantClient Client => _client ?? throw new InvalidOperationException(_skipReason);

    /// <summary>Gets the gRPC address of the server.</summary>
    public Uri Address => _address ?? throw new InvalidOperationException(_skipReason);

    /// <summary>Returns a new collection prefix that no other test uses. With <see cref="ConnectionVariable"/> its collections are deleted after the run.</summary>
    /// <returns>The prefix.</returns>
    public string NewPrefix()
    {
        string prefix = "t" + Guid.NewGuid().ToString("N") + "_";
        _prefixes.Add(prefix);
        return prefix;
    }

    /// <summary>Skips the calling test when there is no server.</summary>
    public void RequireServer() => Assert.SkipWhen(_skipReason is not null, _skipReason ?? string.Empty);

    public async ValueTask InitializeAsync()
    {
        try
        {
            string? connection = Environment.GetEnvironmentVariable(ConnectionVariable);
            if (string.IsNullOrEmpty(connection))
            {
                // The tests make hundreds of small collections, and each would otherwise reserve 32 MB of write-ahead log.
                _container = new QdrantBuilder(Image)
                    .WithEnvironment("QDRANT__STORAGE__WAL__WAL_CAPACITY_MB", "1")
                    .WithEnvironment("QDRANT__STORAGE__WAL__WAL_SEGMENTS_AHEAD", "0")
                    .Build();
                await _container.StartAsync(TestContext.Current.CancellationToken);
                connection = new UriBuilder(Uri.UriSchemeHttp, _container.Hostname, _container.GetMappedPublicPort(QdrantBuilder.QdrantGrpcPort)).Uri.ToString();
            }

            _address = new Uri(connection);
            _client = new QdrantClient(_address);
        }
        catch (Exception exception) when (!string.Equals(Environment.GetEnvironmentVariable(RequireDockerVariable), "true", StringComparison.OrdinalIgnoreCase))
        {
            _skipReason = "Docker with Linux containers is not available, so the Qdrant tests are skipped (set " + RequireDockerVariable + "=true to fail instead): "
                + exception.GetType().Name + ": " + exception.Message.Split('\n')[0].Trim();
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_client is not null)
        {
            // A container is thrown away whole; a server of your own keeps nothing from the run.
            if (_container is null)
            {
                foreach (string collection in await _client.ListCollectionsAsync())
                {
                    if (_prefixes.Any(prefix => collection.StartsWith(prefix, StringComparison.Ordinal)))
                    {
                        await _client.DeleteCollectionAsync(collection);
                    }
                }
            }

            _client.Dispose();
        }

        if (_container is not null)
        {
            await _container.DisposeAsync();
        }
    }
}
