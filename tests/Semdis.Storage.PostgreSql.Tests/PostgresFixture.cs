using System.Collections.Concurrent;
using Npgsql;
using Testcontainers.PostgreSql;

[assembly: AssemblyFixture(typeof(Semdis.Storage.PostgreSql.Tests.PostgresFixture))]

namespace Semdis.Storage.PostgreSql.Tests;

/// <summary>
/// One PostgreSQL with pgvector in Docker for the whole test run, or the database named by <see cref="ConnectionVariable"/> when it is set.
/// Each test works in its own new schema, so stores never see each other's tables. Without Docker every test that needs the database is
/// skipped with the reason, unless <see cref="RequireDockerVariable"/> is <c>true</c> (the Linux CI job sets it), in which case the run
/// fails, so a broken provider cannot hide behind a skip.
/// </summary>
public sealed class PostgresFixture : IAsyncLifetime
{
    /// <summary>The environment variable that turns a missing Docker into a failure.</summary>
    public const string RequireDockerVariable = "SEMDIS_REQUIRE_DOCKER";

    /// <summary>The environment variable with a connection string to a PostgreSQL that has pgvector, used instead of Docker.</summary>
    public const string ConnectionVariable = "SEMDIS_POSTGRES_CONNECTION";

    /// <summary>The pinned pgvector image (PostgreSQL 18).</summary>
    public const string Image = "pgvector/pgvector:1.0.0-pg18";

    private PostgreSqlContainer? _container;
    private NpgsqlDataSource? _dataSource;
    private string? _connectionString;
    private string? _skipReason;
    private readonly ConcurrentBag<string> _schemas = [];

    /// <summary>Gets the shared data source. Call <see cref="RequireDatabase"/> first.</summary>
    public NpgsqlDataSource DataSource => _dataSource ?? throw new InvalidOperationException(_skipReason);

    /// <summary>Gets the connection string of the container.</summary>
    public string ConnectionString => _connectionString ?? throw new InvalidOperationException(_skipReason);

    /// <summary>Returns a new schema name that no other test uses. With <see cref="ConnectionVariable"/> the schema is dropped after the run.</summary>
    /// <param name="prefix">The start of the name.</param>
    /// <returns>The schema name.</returns>
    public string NewSchema(string prefix = "t")
    {
        string schema = prefix + Guid.NewGuid().ToString("N");
        _schemas.Add(schema);
        return schema;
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
                _container = new PostgreSqlBuilder(Image).Build();
                await _container.StartAsync(TestContext.Current.CancellationToken);
                _connectionString = _container.GetConnectionString();
            }

            _dataSource = NpgsqlDataSource.Create(_connectionString);
        }
        catch (Exception exception) when (!string.Equals(Environment.GetEnvironmentVariable(RequireDockerVariable), "true", StringComparison.OrdinalIgnoreCase))
        {
            _skipReason = "Docker with Linux containers is not available, so the PostgreSQL tests are skipped (set " + RequireDockerVariable + "=true to fail instead): "
                + exception.GetType().Name + ": " + exception.Message.Split('\n')[0].Trim();
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_dataSource is not null)
        {
            // A container is thrown away whole; a database of your own keeps nothing from the run.
            if (_container is null)
            {
                foreach (string schema in _schemas)
                {
                    await using NpgsqlCommand drop = _dataSource.CreateCommand($"DROP SCHEMA IF EXISTS \"{schema}\" CASCADE");
                    await drop.ExecuteNonQueryAsync();
                }
            }

            await _dataSource.DisposeAsync();
        }

        if (_container is not null)
        {
            await _container.DisposeAsync();
        }
    }
}
