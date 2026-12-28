using Semdis.Abstractions.Interfaces;
using Semdis.Testing.Conformance;

namespace Semdis.Storage.Redis.Tests;

/// <summary>
/// Runs the whole conformance kit against Redis 8. Each test gets a factory on a new key prefix, so its store starts empty. The
/// size-limit tests are skipped (the store does not report <c>SizeLimits</c>), as are the two refusal tests (it keeps tags and expiry).
/// </summary>
public sealed class RedisConformanceTests(RedisFixture redis) : SemdisStoreConformanceTests
{
    protected override bool SharesDataBetweenStores => true;

    protected override bool FindsSeveralCandidates => true;

    public override ISemdisStoreFactory CreateFactory()
    {
        redis.RequireServer();
        return new RedisStoreFactory(redis.Connection, new RedisStoreOptions { KeyPrefix = redis.NewPrefix() });
    }
}
