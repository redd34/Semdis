using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace Semdis.InMemory.Tests;

public sealed class FingerprintTests
{
    private const string KnownFingerprint = "v1:5c900b3ea52eaca4918d703d7d9b51d689d7af07d611f05cca1b5213a406c1ee";

    private static CacheScope KnownScope() => TestData.Scope(
        tenant: "contoso",
        authorization: "role:customer",
        revision: "kb-2026-12-01",
        context: "faq-assistant:v1",
        model: "test-embedding-8d",
        dimensions: 8);

    private static string ExpectedFingerprint(string t, string a, string r, string c, string m, int d)
    {
        using var stream = new MemoryStream();
        stream.Write(Encoding.ASCII.GetBytes("Semdis.CacheScope\0v1\0"));
        foreach (string field in new[] { t, a, r, c, m })
        {
            byte[] bytes = Encoding.UTF8.GetBytes(field);
            byte[] length = new byte[4];
            BinaryPrimitives.WriteInt32LittleEndian(length, bytes.Length);
            stream.Write(length);
            stream.Write(bytes);
        }

        byte[] dims = new byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(dims, d);
        stream.Write(dims);
        return "v1:" + Convert.ToHexString(SHA256.HashData(stream.ToArray())).ToLowerInvariant();
    }

    [Fact]
    public void Fingerprint_Is_Stable_Known_Vector()
    {
        CacheScope scope = KnownScope();

        Assert.Equal(
            ExpectedFingerprint("contoso", "role:customer", "kb-2026-12-01", "faq-assistant:v1", "test-embedding-8d", 8),
            scope.Fingerprint);
        Assert.Equal(KnownFingerprint, scope.Fingerprint);
    }

    // A store keeps this value in its database, so it must never change.
    [Fact]
    public void Fingerprint_Of_A_Tenant_Is_Stable_And_Refuses_What_A_Scope_Refuses()
    {
        Assert.Equal(
            "t1:" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("Semdis.Tenant\0v1\0Größe"))).ToLowerInvariant(),
            CacheScope.FingerprintOfTenant("Größe"));
        Assert.NotEqual(CacheScope.FingerprintOfTenant("contoso"), CacheScope.FingerprintOfTenant("Contoso"));
        Assert.Throws<ArgumentException>("tenantId", () => CacheScope.FingerprintOfTenant(" "));
        Assert.Throws<ArgumentException>("tenantId", () => CacheScope.FingerprintOfTenant("\ud800"));
    }

    [Fact]
    public void Fingerprint_Matches_Independent_Computation_For_NonAscii_Text()
    {
        CacheScope scope = TestData.Scope(tenant: "tenant-é-日本-😀", authorization: "ü", revision: "r", context: "c", model: "m", dimensions: 1536);

        Assert.Equal(ExpectedFingerprint("tenant-é-日本-😀", "ü", "r", "c", "m", 1536), scope.Fingerprint);
    }

    [Fact]
    public void Fingerprint_Equal_For_Equal_Scopes_Different_Instances()
    {
        CacheScope first = KnownScope();
        CacheScope second = KnownScope();

        Assert.NotSame(first, second);
        Assert.Equal(first, second);
        Assert.Equal(first.Fingerprint, second.Fingerprint);
    }

    public static TheoryData<string> ChangedFields() => new() { "tenant", "authorization", "revision", "context", "model", "dimensions" };

    [Theory]
    [MemberData(nameof(ChangedFields))]
    public void Fingerprint_Differs_When_Any_Single_Field_Changes(string field)
    {
        CacheScope changed = field switch
        {
            "tenant" => TestData.Scope(tenant: "fabrikam"),
            "authorization" => TestData.Scope(authorization: "role:admin"),
            "revision" => TestData.Scope(revision: "kb-2026-12-02"),
            "context" => TestData.Scope(context: "faq-assistant:v2"),
            "model" => TestData.Scope(model: "other-model"),
            "dimensions" => TestData.Scope(dimensions: 9),
            _ => throw new ArgumentOutOfRangeException(nameof(field)),
        };

        Assert.NotEqual(TestData.Scope().Fingerprint, changed.Fingerprint);
    }

    [Fact]
    public void Fingerprint_Differs_For_Case_Only_Change()
    {
        Assert.NotEqual(TestData.Scope(tenant: "contoso").Fingerprint, TestData.Scope(tenant: "Contoso").Fingerprint);
    }

    [Fact]
    public void Fingerprint_Length_Prefix_Prevents_Boundary_Collisions()
    {
        CacheScope left = TestData.Scope(tenant: "ab", authorization: "c");
        CacheScope right = TestData.Scope(tenant: "a", authorization: "bc");
        CacheScope shifted = TestData.Scope(revision: "x", context: "yz");
        CacheScope shiftedOther = TestData.Scope(revision: "xy", context: "z");
        CacheScope separator1 = TestData.Scope(tenant: "a\0b", authorization: "c");
        CacheScope separator2 = TestData.Scope(tenant: "a", authorization: "b\0c");

        Assert.NotEqual(left.Fingerprint, right.Fingerprint);
        Assert.NotEqual(shifted.Fingerprint, shiftedOther.Fingerprint);
        Assert.NotEqual(separator1.Fingerprint, separator2.Fingerprint);
    }

    [Fact]
    public void Fingerprint_Format_Is_v1_Prefix_And_64_Lowercase_Hex()
    {
        string fingerprint = TestData.Scope().Fingerprint;

        Assert.StartsWith("v1:", fingerprint, StringComparison.Ordinal);
        Assert.Equal(3 + 64, fingerprint.Length);
        Assert.Matches("^v1:[0-9a-f]{64}$", fingerprint);
    }

    [Fact]
    public void Fingerprint_Is_Cached_Same_Instance()
    {
        CacheScope scope = TestData.Scope();

        Assert.Same(scope.Fingerprint, scope.Fingerprint);
    }

    [Fact]
    public async Task Fingerprint_Concurrent_First_Access_Same_Value()
    {
        const int Workers = 16;
        for (int round = 0; round < 50; round++)
        {
            CacheScope scope = TestData.Scope(tenant: "tenant-" + round);
            string expected = ExpectedFingerprint("tenant-" + round, "role:customer", "kb-2026-12-01", "faq-assistant:v1", TestData.Model, TestData.Dimensions);
            using var barrier = new Barrier(Workers);
            string[] results = new string[Workers];

            Task[] tasks = Enumerable.Range(0, Workers).Select(i => Task.Factory.StartNew(
                () =>
                {
                    barrier.SignalAndWait();
                    results[i] = scope.Fingerprint;
                },
                CancellationToken.None,
                TaskCreationOptions.LongRunning,
                TaskScheduler.Default)).ToArray();
            await Task.WhenAll(tasks);

            Assert.All(results, r => Assert.Equal(expected, r));
            Assert.Same(scope.Fingerprint, scope.Fingerprint);
        }
    }

    public static TheoryData<string> TextFields() => new() { "tenant", "authorization", "revision", "context", "model" };

    private static CacheScope Build(string field, string value) => field switch
    {
        "tenant" => TestData.Scope(tenant: value),
        "authorization" => TestData.Scope(authorization: value),
        "revision" => TestData.Scope(revision: value),
        "context" => TestData.Scope(context: value),
        "model" => TestData.Scope(model: value),
        _ => throw new ArgumentOutOfRangeException(nameof(field)),
    };

    [Theory]
    [MemberData(nameof(TextFields))]
    public void Scope_Rejects_Lone_High_Surrogate(string field)
    {
        Assert.Throws<ArgumentException>(() => Build(field, "abc\uD83D"));
        Assert.Throws<ArgumentException>(() => Build(field, "\uD83Dabc"));
        Assert.Throws<ArgumentException>(() => Build(field, "a\uD83D\uD83Dz"));
    }

    [Theory]
    [MemberData(nameof(TextFields))]
    public void Scope_Rejects_Lone_Low_Surrogate(string field)
    {
        Assert.Throws<ArgumentException>(() => Build(field, "abc\uDE00"));
        Assert.Throws<ArgumentException>(() => Build(field, "\uDE00abc"));
        Assert.Throws<ArgumentException>(() => Build(field, "\uDE00\uD83D"));
    }

    [Theory]
    [MemberData(nameof(TextFields))]
    public void Scope_Accepts_Valid_Surrogate_Pairs(string field)
    {
        CacheScope scope = Build(field, "team-\U0001F600-\U0001F680");

        Assert.Matches("^v1:[0-9a-f]{64}$", scope.Fingerprint);
        Assert.NotEqual(TestData.Scope().Fingerprint, scope.Fingerprint);
    }
}
