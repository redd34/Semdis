using System.Collections.Concurrent;
using StackExchange.Redis;
using Testcontainers.Redis;

[assembly: AssemblyFixture(typeof(Semdis.Storage.Redis.Tests.RedisFixture))]

namespace Semdis.Storage.Redis.Tests;

/// <summary>
/// One durable Redis 8 in Docker for the whole test run, or the server named by <see cref="ConnectionVariable"/> when it is set.
/// Each test works under its own new key prefix, so stores never see each other's keys. Without Docker every test that needs the
/// server is skipped with the reason, unless <see cref="RequireDockerVariable"/> is <c>true</c> (the Linux CI job sets it), in which
/// case the run fails, so a broken provider cannot hide behind a skip.
/// </summary>
public sealed class RedisFixture : IAsyncLifetime
{
    /// <summary>The environment variable that turns a missing Docker into a failure.</summary>
    public const string RequireDockerVariable = "SEMDIS_REQUIRE_DOCKER";

    /// <summary>The environment variable with a connection string to a durable Redis 8, used instead of Docker.</summary>
    public const string ConnectionVariable = "SEMDIS_REDIS_CONNECTION";

    /// <summary>The Redis image.</summary>
    public const string Image = "redis:8-alpine";

    private readonly ConcurrentBag<string> _prefixes = [];
    private RedisContainer? _container;
    private ConnectionMultiplexer? _connection;
    private string? _skipReason;

    /// <summary>Gets the shared connection. Call <see cref="RequireServer"/> first.</summary>
    public IConnectionMultiplexer Connection => _connection ?? throw new InvalidOperationException(_skipReason);

    /// <summary>Gets a value indicating whether the server is one of your own, named by <see cref="ConnectionVariable"/>.</summary>
    public static bool OwnServer => !string.IsNullOrEmpty(Environment.GetEnvironmentVariable(ConnectionVariable));

    /// <summary>Returns a container of the image that keeps what it acknowledged.</summary>
    /// <returns>The container, not started.</returns>
    public static RedisContainer NewDurableContainer() => new RedisBuilder(Image).WithCommand("--appendonly", "yes", "--appendfsync", "always").Build();

    /// <summary>Connects in admin mode, which the store needs to read the server's durability settings.</summary>
    /// <param name="connectionString">The connection string.</param>
    /// <returns>The connection.</returns>
    public static Task<ConnectionMultiplexer> ConnectAsync(string connectionString)
    {
        ConfigurationOptions options = ConfigurationOptions.Parse(connectionString);
        options.AllowAdmin = true;
        return ConnectionMultiplexer.ConnectAsync(options);
    }

    /// <summary>Returns a key prefix that no other test uses. With <see cref="ConnectionVariable"/> its keys are deleted after the run.</summary>
    /// <returns>The prefix.</returns>
    public string NewPrefix()
    {
        string prefix = "semdis-test-" + Guid.NewGuid().ToString("N");
        _prefixes.Add(prefix);
        return prefix;
    }

    /// <summary>Skips the calling test when there is no server.</summary>
    public void RequireServer() => Assert.SkipWhen(_skipReason is not null, _skipReason ?? string.Empty);

    public async ValueTask InitializeAsync()
    {
        try
        {
            string? connectionString = Environment.GetEnvironmentVariable(ConnectionVariable);
            if (string.IsNullOrEmpty(connectionString))
            {
                _container = NewDurableContainer();
                await _container.StartAsync(TestContext.Current.CancellationToken);
                connectionString = _container.GetConnectionString();
            }

            _connection = await ConnectAsync(connectionString);
        }
        catch (Exception exception) when (!string.Equals(Environment.GetEnvironmentVariable(RequireDockerVariable), "true", StringComparison.OrdinalIgnoreCase))
        {
            _skipReason = "Docker with Linux containers is not available, so the Redis tests are skipped (set " + RequireDockerVariable + "=true to fail instead): "
                + exception.GetType().Name + ": " + exception.Message.Split('\n')[0].Trim();
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_connection is not null)
        {
            // A container is thrown away whole; a server of your own keeps nothing from the run.
            if (_container is null)
            {
                IDatabase database = _connection.GetDatabase();
                foreach (IServer server in _connection.GetServers().Where(server => !server.IsReplica))
                {
                    foreach (string prefix in _prefixes)
                    {
                        await foreach (RedisKey key in server.KeysAsync(database.Database, "*" + prefix + ":*"))
                        {
                            await database.KeyDeleteAsync(key);
                        }
                    }
                }
            }

            await _connection.DisposeAsync();
        }

        if (_container is not null)
        {
            await _container.DisposeAsync();
        }
    }
}
