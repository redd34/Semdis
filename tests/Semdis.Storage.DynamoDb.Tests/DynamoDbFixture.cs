using System.Collections.Concurrent;
using Amazon.DynamoDBv2;
using Amazon.DynamoDBv2.Model;
using Amazon.Runtime;
using Testcontainers.DynamoDb;

[assembly: AssemblyFixture(typeof(Semdis.Storage.DynamoDb.Tests.DynamoDbFixture))]

namespace Semdis.Storage.DynamoDb.Tests;

/// <summary>
/// One DynamoDB local in Docker for the whole test run, or the endpoint named by <see cref="UrlVariable"/> when it is set. Without Docker
/// every test that needs the database is skipped with the reason, unless <see cref="RequireDockerVariable"/> is <c>true</c> (the Linux CI
/// job sets it), in which case the run fails, so a broken provider cannot hide behind a skip.
/// </summary>
public sealed class DynamoDbFixture : IAsyncLifetime
{
    /// <summary>The environment variable that turns a missing Docker into a failure.</summary>
    public const string RequireDockerVariable = "SEMDIS_REQUIRE_DOCKER";

    /// <summary>The environment variable with the URL of a DynamoDB local, used instead of Docker.</summary>
    public const string UrlVariable = "SEMDIS_DYNAMODB_URL";

    /// <summary>The pinned DynamoDB local image.</summary>
    public const string Image = "amazon/dynamodb-local@sha256:6ada631ec7aa5fc83446855eb17233e3dad184fec47477e8140c6c569cfe0c86";

    private DynamoDbContainer? _container;
    private AmazonDynamoDBClient? _client;
    private string? _skipReason;
    private string? _url;
    private readonly ConcurrentBag<string> _tables = [];

    public DynamoDbFixture() => SharedTable = NewTable();

    /// <summary>Gets the shared client. Call <see cref="RequireDatabase"/> first.</summary>
    public IAmazonDynamoDB Client => _client ?? throw new InvalidOperationException(_skipReason);

    /// <summary>Gets the URL of the database, for a client of a test's own. Call <see cref="RequireDatabase"/> first.</summary>
    public string ServiceUrl => _url ?? throw new InvalidOperationException(_skipReason);

    /// <summary>Gets the table that the caches of the conformance run share.</summary>
    public string SharedTable { get; }

    /// <summary>Returns a new table name that no other test uses. With <see cref="UrlVariable"/> the table is deleted after the run.</summary>
    /// <returns>The table name.</returns>
    public string NewTable()
    {
        string table = "semdis_test_" + Guid.NewGuid().ToString("N");
        _tables.Add(table);
        return table;
    }

    /// <summary>Skips the calling test when there is no database.</summary>
    public void RequireDatabase() => Assert.SkipWhen(_skipReason is not null, _skipReason ?? string.Empty);

    // DynamoDB local takes any credentials; these are never real ones.
    internal static AWSCredentials Credentials() => new BasicAWSCredentials("semdis", "semdis");

    internal static AmazonDynamoDBConfig Config(string url) => new() { ServiceURL = url };

    public async ValueTask InitializeAsync()
    {
        try
        {
            string? url = Environment.GetEnvironmentVariable(UrlVariable);
            if (string.IsNullOrEmpty(url))
            {
                _container = new DynamoDbBuilder(Image).Build();
                await _container.StartAsync(TestContext.Current.CancellationToken);
                url = _container.GetConnectionString();
            }

            _url = url;
            _client = new AmazonDynamoDBClient(Credentials(), Config(url));
        }
        catch (Exception exception) when (!string.Equals(Environment.GetEnvironmentVariable(RequireDockerVariable), "true", StringComparison.OrdinalIgnoreCase))
        {
            _skipReason = "Docker with Linux containers is not available, so the DynamoDB tests are skipped (set " + RequireDockerVariable + "=true to fail instead): "
                + exception.GetType().Name + ": " + exception.Message.Split('\n')[0].Trim();
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_client is not null)
        {
            // A container is thrown away whole; a database of your own keeps nothing from the run.
            if (_container is null)
            {
                foreach (string table in _tables)
                {
                    try
                    {
                        await _client.DeleteTableAsync(table);
                    }
                    catch (ResourceNotFoundException)
                    {
                        // Named but never created.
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
