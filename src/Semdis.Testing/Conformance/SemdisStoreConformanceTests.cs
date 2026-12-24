using System.Globalization;
using Microsoft.Extensions.Time.Testing;
using Semdis.Abstractions.Caching;
using Semdis.Abstractions.Embeddings;
using Semdis.Abstractions.Interfaces;
using Semdis.Abstractions.Results;
using Semdis.Abstractions.Scoping;
using Semdis.Abstractions.Stores;
using Semdis.Testing.Constants;
using Semdis.Testing.Interfaces;

namespace Semdis.Testing.Conformance;

/// <summary>
/// The store conformance kit. Derive from this class in your provider's test project, override <see cref="CreateFactory"/> and run the tests:
/// every test builds a fresh store through your factory and checks one rule of the <see cref="ISemdisStore"/> contract.
/// Tests for optional capabilities (tags, time to live, size limits) are skipped when the factory does not report them.
/// The baseline tests (exact lookup, semantic lookup, scope isolation and scope versions) always run.
/// </summary>
public abstract partial class SemdisStoreConformanceTests : IStoreConformanceSuite
{
    private ISemdisStoreFactory? _factory;
    private StoreCreationContext? _lastContext;
    private int _storesCreated;

    /// <summary>Gets the fake clock handed to the store. Move it with <see cref="FakeTimeProvider.Advance"/> to test expiry.</summary>
    protected FakeTimeProvider Clock { get; } = new();

    /// <summary>Gets the settings used by <see cref="CreateStore"/> when none are given.</summary>
    protected static StoreSettings DefaultSettings { get; } = new(
        SemdisTestingConstants.Cache.Threshold,
        SemdisTestingConstants.Cache.ExactMatch,
        TimeToLive: null,
        MaxEntries: null,
        MaxBytes: null,
        MaxEntryBytes: null)
    {
        KeepSources = true,
    };

    private ISemdisStoreFactory Factory => _factory ??= CreateFactory();

    /// <summary>
    /// Gets whether two stores that the factory creates for one cache see the same data, as stores on one database do. The default is
    /// <see langword="false"/>, which skips the tests that open a second store.
    /// </summary>
    protected virtual bool SharesDataBetweenStores => false;

    /// <inheritdoc/>
    public abstract ISemdisStoreFactory CreateFactory();

    /// <summary>Verifies that the factory reports at least the baseline capabilities.</summary>
    [Fact]
    public void FactoryReportsBaselineCapabilities()
        => Assert.True((Factory.Capabilities & StoreCapabilities.Baseline) == StoreCapabilities.Baseline, SemdisTestingConstants.Messages.BaselineMissing);

    /// <summary>Creates a fresh store through the factory under test, as a cache of its own (see <see cref="CacheNameFor"/>).</summary>
    /// <param name="settings">The settings, or <see langword="null"/> for <see cref="DefaultSettings"/>.</param>
    /// <returns>The store.</returns>
    protected ISemdisStore CreateStore(StoreSettings? settings = null)
    {
        _lastContext = new StoreCreationContext(
            CacheNameFor(++_storesCreated),
            settings ?? DefaultSettings,
            new EmbedderIdentity(SemdisTestingConstants.Cache.Model, SemdisTestingConstants.Cache.Dimensions),
            Services: null,
            Clock);
        return Factory.Create(_lastContext);
    }

    /// <summary>
    /// Creates a second store for the cache of the last <see cref="CreateStore"/> call, with the same settings and clock, as another
    /// instance of the application would.
    /// </summary>
    /// <returns>The store.</returns>
    /// <exception cref="InvalidOperationException">No store was created yet.</exception>
    protected ISemdisStore OpenSameCache()
        => Factory.Create(_lastContext ?? throw new InvalidOperationException(SemdisTestingConstants.Messages.NoStoreYet));

    /// <summary>
    /// Names the cache of a store a test creates. Every store of a test is a separate cache, even when two have different settings,
    /// so a store that keeps one table per cache name never sees another store's rows. The default is <c>conformance_1</c>,
    /// <c>conformance_2</c> and so on (only <c>[a-z0-9_]</c>), counted per test. Override it if your names must differ across tests too.
    /// </summary>
    /// <param name="storeNumber">1 for the test's first store, 2 for its second, and so on.</param>
    /// <returns>The cache name.</returns>
    protected virtual string CacheNameFor(int storeNumber)
        => SemdisTestingConstants.Cache.Name + SemdisTestingConstants.Cache.NameSeparator + storeNumber.ToString(CultureInfo.InvariantCulture);

    /// <summary>Skips the test unless the factory reports <paramref name="capability"/>.</summary>
    /// <param name="capability">The capability the test needs.</param>
    /// <param name="reason">Why the test is skipped.</param>
    protected void RequireCapability(StoreCapabilities capability, string reason)
        => Assert.SkipUnless(Factory.Capabilities.HasFlag(capability), reason);

    /// <summary>Skips the test when the factory reports <paramref name="capability"/>.</summary>
    /// <param name="capability">The capability that makes the test pointless.</param>
    /// <param name="reason">Why the test is skipped.</param>
    protected void RequireMissingCapability(StoreCapabilities capability, string reason)
        => Assert.SkipWhen(Factory.Capabilities.HasFlag(capability), reason);

    /// <summary>Builds a scope for a tenant. Every other field is fixed.</summary>
    /// <param name="tenant">The tenant id.</param>
    /// <returns>The scope.</returns>
    protected static CacheScope ScopeFor(string tenant = SemdisTestingConstants.Scopes.TenantA)
        => BuildScope(tenant, SemdisTestingConstants.Scopes.Authorization, SemdisTestingConstants.Scopes.Revision, SemdisTestingConstants.Scopes.Context, SemdisTestingConstants.Cache.Model);

    /// <summary>Builds a scope from all five text fields. The vector length is fixed.</summary>
    /// <param name="tenant">The tenant id.</param>
    /// <param name="authorization">The authorization scope.</param>
    /// <param name="revision">The knowledge revision.</param>
    /// <param name="context">The request context.</param>
    /// <param name="model">The embedding model id.</param>
    /// <returns>The scope.</returns>
    protected static CacheScope BuildScope(string tenant, string authorization, string revision, string context, string model) => new()
    {
        TenantId = tenant,
        AuthorizationScope = authorization,
        KnowledgeRevision = revision,
        RequestContext = context,
        EmbeddingModel = model,
        EmbeddingDimensions = SemdisTestingConstants.Cache.Dimensions,
    };

    /// <summary>Gets the query vector: the first axis. <see cref="VectorAt"/> builds vectors with a known cosine against it.</summary>
    /// <returns>A new vector.</returns>
    protected static float[] Axis() => VectorAt(1f);

    /// <summary>Builds a unit vector whose cosine similarity with <see cref="Axis"/> is <paramref name="cosine"/>.</summary>
    /// <param name="cosine">The wanted cosine, from -1 to 1.</param>
    /// <returns>A new vector.</returns>
    protected static float[] VectorAt(float cosine)
    {
        float[] vector = new float[SemdisTestingConstants.Cache.Dimensions];
        vector[0] = cosine;
        vector[1] = MathF.Sqrt(1f - (cosine * cosine));
        return vector;
    }

    /// <summary>Gets the cancellation token of the running test, passed to every store call.</summary>
    protected static CancellationToken Token => TestContext.Current.CancellationToken;

    /// <summary>Stores an answer and checks that the store accepted it.</summary>
    /// <param name="store">The store.</param>
    /// <param name="scope">The scope.</param>
    /// <param name="question">The question.</param>
    /// <param name="embedding">The embedding.</param>
    /// <param name="options">The per-entry options.</param>
    /// <returns>The stored entry.</returns>
    protected static ValueTask<CacheEntry> PutAsync(ISemdisStore store, CacheScope scope, string question, float[] embedding, CacheEntryOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(store);
        return store.StoreAsync(scope, question, new CachedResponse(SemdisTestingConstants.Texts.Answer), embedding, options, Token);
    }

    /// <summary>Asserts that a lookup missed.</summary>
    /// <param name="result">The lookup result.</param>
    protected static void AssertMiss(CacheLookupResult result)
    {
        Assert.False(result.IsHit);
        Assert.Null(result.Entry);
    }
}
