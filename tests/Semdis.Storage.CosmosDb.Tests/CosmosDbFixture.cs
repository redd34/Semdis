using System.Text.Json;
using Microsoft.Azure.Cosmos;
using Testcontainers.CosmosDb;

[assembly: AssemblyFixture(typeof(Semdis.Storage.CosmosDb.Tests.CosmosDbFixture))]

namespace Semdis.Storage.CosmosDb.Tests;

/// <summary>
/// One Cosmos DB emulator in Docker for the whole test run, or the account named by <see cref="ConnectionVariable"/> when it is set.
/// The run works in its own new database, and each store in a new container. Without Docker every test that needs the database is
/// skipped with the reason, unless <see cref="RequireDockerVariable"/> is <c>true</c> (the Linux CI job sets it), in which case the run
/// fails, so a broken provider cannot hide behind a skip.
/// </summary>
public sealed class CosmosDbFixture : IAsyncLifetime
{
    /// <summary>The environment variable that turns a missing Docker into a failure.</summary>
    public const string RequireDockerVariable = "SEMDIS_REQUIRE_DOCKER";

    /// <summary>The environment variable with a connection string to a Cosmos DB account, used instead of Docker.</summary>
    public const string ConnectionVariable = "SEMDIS_COSMOSDB_CONNECTION";

    /// <summary>The pinned emulator image.</summary>
    public const string Image =
        "mcr.microsoft.com/cosmosdb/linux/azure-cosmos-emulator:vnext-latest@sha256:84c17aaea89478e4bad9a6136ef3980952c4e19d482d82306c8d756127082c37";

    private CosmosDbContainer? _container;
    private CosmosClient? _client;
    private string? _connectionString;
    private string? _skipReason;

    /// <summary>Gets the database of this run.</summary>
    public string DatabaseId { get; } = "semdis-test-" + Guid.NewGuid().ToString("N");

    /// <summary>Gets the shared client. Call <see cref="RequireDatabase"/> first.</summary>
    public CosmosClient Client => _client ?? throw new InvalidOperationException(_skipReason);

    /// <summary>Creates a client of its own, which the caller disposes.</summary>
    /// <param name="consistency">The consistency level the client asks for, or <see langword="null"/> for the account's.</param>
    /// <param name="serializer">The options of the client's own serializer, or <see langword="null"/> for the SDK's.</param>
    /// <returns>The client.</returns>
    public CosmosClient NewClient(ConsistencyLevel? consistency = null, JsonSerializerOptions? serializer = null)
    {
        var options = new CosmosClientOptions { ConnectionMode = ConnectionMode.Gateway, LimitToEndpoint = true, ConsistencyLevel = consistency };
        if (serializer is not null)
        {
            options.UseSystemTextJsonSerializerWithOptions = serializer;
        }

        if (_container is { } container)
        {
            // Sends the requests to the mapped port of the container.
            options.HttpClientFactory = () => container.HttpClient;
        }

        return new CosmosClient(_connectionString ?? throw new InvalidOperationException(_skipReason), options);
    }

    /// <summary>Skips the calling test when there is no database.</summary>
    public void RequireDatabase() => Assert.SkipWhen(_skipReason is not null, _skipReason ?? string.Empty);

    public async ValueTask InitializeAsync()
    {
        try
        {
            _connectionString = Environment.GetEnvironmentVariable(ConnectionVariable);
            if (string.IsNullOrEmpty(_connectionString))
            {
                _container = new CosmosDbBuilder(Image).Build();
                await _container.StartAsync(TestContext.Current.CancellationToken);
                _connectionString = _container.GetConnectionString();
            }

            _client = NewClient();
        }
        catch (Exception exception) when (!string.Equals(Environment.GetEnvironmentVariable(RequireDockerVariable), "true", StringComparison.OrdinalIgnoreCase))
        {
            _skipReason = "Docker with Linux containers is not available, so the Cosmos DB tests are skipped (set " + RequireDockerVariable + "=true to fail instead): "
                + exception.GetType().Name + ": " + exception.Message.Split('\n')[0].Trim();
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_client is not null)
        {
            // A container is thrown away whole; an account of your own keeps nothing from the run.
            if (_container is null)
            {
                using ResponseMessage deleted = await _client.GetDatabase(DatabaseId).DeleteStreamAsync();
            }

            _client.Dispose();
        }

        if (_container is not null)
        {
            await _container.DisposeAsync();
        }
    }
}
