using System.Collections.Concurrent;
using Docker.DotNet;
using Docker.DotNet.Models;
using DotNet.Testcontainers.Configurations;
using MongoDB.Driver;
using Testcontainers.MongoDb;

[assembly: AssemblyFixture(typeof(Semdis.Storage.MongoDb.Tests.MongoDbFixture))]
[assembly: AssemblyFixture(typeof(Semdis.Storage.MongoDb.Tests.MongoDbReplicaSetFixture))]

namespace Semdis.Storage.MongoDb.Tests;

/// <summary>
/// One MongoDB in Docker for the whole test run, or the server named by <see cref="ConnectionVariable"/> when it is set.
/// Each test works in its own new database, so stores never see each other's collections. Without Docker every test that needs the
/// server is skipped with the reason, unless <see cref="RequireDockerVariable"/> is <c>true</c> (the Linux CI job sets it), in which
/// case the run fails, so a broken provider cannot hide behind a skip.
/// </summary>
public class MongoDbFixture : IAsyncLifetime
{
    /// <summary>The environment variable that turns a missing Docker into a failure.</summary>
    public const string RequireDockerVariable = "SEMDIS_REQUIRE_DOCKER";

    /// <summary>The environment variable with a connection string to a MongoDB, used instead of Docker.</summary>
    public const string ConnectionVariable = "SEMDIS_MONGODB_CONNECTION";

    /// <summary>The MongoDB image.</summary>
    public const string Image = "mongo:8";

    private readonly ConcurrentBag<string> _databases = [];
    private MongoDbContainer? _container;
    private MongoClient? _client;
    private string? _connectionString;
    private string? _skipReason;
    private readonly string _variable;
    private readonly Func<MongoDbBuilder, MongoDbBuilder> _configure;

    /// <summary>Initializes a new instance of the <see cref="MongoDbFixture"/> class for a standalone server.</summary>
    public MongoDbFixture()
        : this(ConnectionVariable, builder => builder)
    {
    }

    /// <summary>Initializes a new instance of the <see cref="MongoDbFixture"/> class.</summary>
    /// <param name="variable">The environment variable with a connection string, used instead of Docker.</param>
    /// <param name="configure">What the container needs beyond the image.</param>
    protected MongoDbFixture(string variable, Func<MongoDbBuilder, MongoDbBuilder> configure)
    {
        _variable = variable;
        _configure = configure;
    }

    /// <summary>Gets the connection string of the server. Skips the calling test when there is none.</summary>
    public string ConnectionString
    {
        get
        {
            Assert.SkipWhen(_skipReason is not null, _skipReason ?? string.Empty);
            return _connectionString!;
        }
    }

    /// <summary>Returns a database that no other test uses. With <see cref="ConnectionVariable"/> it is dropped after the run.</summary>
    /// <returns>The database.</returns>
    public IMongoDatabase NewDatabase()
    {
        _ = ConnectionString;
        string name = "t" + Guid.NewGuid().ToString("N");
        _databases.Add(name);
        return _client!.GetDatabase(name);
    }

    public async ValueTask InitializeAsync()
    {
        try
        {
            _connectionString = Environment.GetEnvironmentVariable(_variable);
            if (string.IsNullOrEmpty(_connectionString))
            {
                _container = _configure(new MongoDbBuilder(Image)).Build();
                await RequireLinuxContainersAsync(TestContext.Current.CancellationToken);
                await _container.StartAsync(TestContext.Current.CancellationToken);
                _connectionString = _container.GetConnectionString();
            }
        }
        catch (Exception exception) when (!string.Equals(Environment.GetEnvironmentVariable(RequireDockerVariable), "true", StringComparison.OrdinalIgnoreCase))
        {
            _skipReason = "Docker with Linux containers is not available, so the MongoDB tests are skipped (set " + RequireDockerVariable + "=true to fail instead): "
                + exception.GetType().Name + ": " + exception.Message.Split('\n')[0].Trim();
            return;
        }

        // Outside the try: a connection string of yours that is wrong is a failure, not a missing Docker.
        _client = new MongoClient(_connectionString);
    }

    public async ValueTask DisposeAsync()
    {
        if (_client is not null)
        {
            // A container is thrown away whole; a server of your own keeps nothing from the run.
            if (_container is null)
            {
                foreach (string database in _databases)
                {
                    await _client.DropDatabaseAsync(database);
                }
            }

            _client.Dispose();
        }

        if (_container is not null)
        {
            await _container.DisposeAsync();
        }

        GC.SuppressFinalize(this);
    }

    // mongo also has a Windows image, so a Docker that runs Windows containers, as on GitHub's Windows runners, would pull and start
    // that one instead of refusing it, and the wait for it uses Linux tools.
    private static async Task RequireLinuxContainersAsync(CancellationToken cancellationToken)
    {
        using DockerClient docker = TestcontainersSettings.OS.DockerEndpointAuthConfig.GetDockerClientBuilder(Guid.NewGuid()).Build();
        VersionResponse engine = await docker.System.GetVersionAsync(cancellationToken);
        if (!string.Equals(engine.Os, "linux", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("Docker runs " + engine.Os + " containers, not Linux containers.");
        }
    }
}

/// <summary>
/// The same as <see cref="MongoDbFixture"/> for a single-node replica set, or the replica set named by
/// <see cref="ReplicaSetConnectionVariable"/> when it is set.
/// </summary>
public sealed class MongoDbReplicaSetFixture() : MongoDbFixture(ReplicaSetConnectionVariable, builder => builder.WithReplicaSet())
{
    /// <summary>The environment variable with a connection string to a replica set, used instead of Docker.</summary>
    public const string ReplicaSetConnectionVariable = "SEMDIS_MONGODB_REPLICA_SET_CONNECTION";
}
