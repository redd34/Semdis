using System.Reflection;
using System.Runtime.CompilerServices;
using Semdis.Abstractions.Interfaces;
using Semdis.Dashboard;
using Semdis.Extensions.AI;
using Semdis.Extensions.AI.Interfaces;
using Semdis.InMemory;
using Semdis.Storage.CosmosDb;
using Semdis.Storage.DynamoDb;
using Semdis.Storage.MongoDb;
using Semdis.Storage.PostgreSql;
using Semdis.Storage.Qdrant;
using Semdis.Storage.Redis;
using Semdis.Storage.Sqlite;
using Semdis.Testing.Interfaces;

namespace Semdis.Architecture.Tests;

/// <summary>
/// Reflection checks that keep the shipped assemblies on the agreed structure: interfaces in Interfaces namespaces,
/// public classes behind interfaces or base classes, sealing only where justified, internals only where justified,
/// namespaces that start with the assembly name, and the template base classes.
/// </summary>
// Overlap with ArchitectureRulesTests: the reflection checks here (A_*, F_*) are the stronger ones (they also cover nested-free top-level types,
// allowlists and the base/interface pairing), so ArchitectureRulesTests only adds the ArchUnit rules that have no reflection equivalent.
public sealed class StructureRulesTests
{
    private static readonly Assembly[] s_assemblies =
    [
        typeof(ISemdisCache).Assembly,   // Semdis.Abstractions
        typeof(InMemoryStore).Assembly,  // Semdis.InMemory
        typeof(SemdisCache).Assembly,    // Semdis
        typeof(SemdisChatClient).Assembly, // Semdis.Extensions.AI
        typeof(IStoreConformanceSuite).Assembly, // Semdis.Testing
        typeof(PgVectorStore).Assembly,  // Semdis.Storage.PostgreSql
        typeof(CosmosDbStore).Assembly,  // Semdis.Storage.CosmosDb
        typeof(DynamoDbStore).Assembly,  // Semdis.Storage.DynamoDb
        typeof(MongoDbStore).Assembly,   // Semdis.Storage.MongoDb
        typeof(QdrantStore).Assembly,    // Semdis.Storage.Qdrant
        typeof(RedisStore).Assembly,     // Semdis.Storage.Redis
        typeof(SqliteStore).Assembly,    // Semdis.Storage.Sqlite
        typeof(SemdisDashboardOptions).Assembly, // Semdis.Dashboard
    ];

    // (b) Public concrete classes that are intentionally not behind an interface or a Base class.
    private static readonly HashSet<string> s_dataTypesWithoutInterface = new(StringComparer.Ordinal)
    {
        // Value and result types that carry data only.
        "Semdis.Abstractions.Results.CacheEntry",
        "Semdis.Abstractions.Results.CachedResponse",
        "Semdis.Abstractions.Scoping.CacheScope", // equality value type; IEquatable<T> is a capability, not a service contract
        "Semdis.Extensions.AI.Eligibility.ChatRequestView",
        "Semdis.Extensions.AI.Runtime.ChatProbe",
        "Semdis.Resilience.CallDeadline",
        "Semdis.Extensions.AI.Runtime.ChatRuntimeSettings",
        "Semdis.Extensions.AI.Runtime.PreparedChatRequest",
        // Options POCOs and their nested option groups: pure data bound from configuration or set by callers.
        "Semdis.Abstractions.Caching.CacheEntryOptions",
        "Semdis.InMemory.InMemoryStoreOptions",
        "Semdis.Storage.PostgreSql.PgVectorStoreOptions",
        "Semdis.Storage.CosmosDb.CosmosDbStoreOptions",
        "Semdis.Storage.DynamoDb.DynamoDbStoreOptions",
        "Semdis.Storage.Qdrant.QdrantStoreOptions",
        "Semdis.Storage.Qdrant.QdrantSourceMapperOptions",
        "Semdis.Storage.Redis.RedisStoreOptions",
        "Semdis.SemdisCacheOptions",
        "Semdis.SemdisEmbeddingOptions",
        "Semdis.SemdisLimitsOptions",
        "Semdis.SemdisSweeperOptions",
        "Semdis.SemdisCircuitBreakerOptions",
        "Semdis.SemdisSourceOptions",
        "Semdis.Dashboard.SemdisDashboardOptions",
        "Semdis.Extensions.AI.Options.SemdisChatOptions",
        "Semdis.Extensions.AI.Options.SemdisChatBypassToggles",
        "Semdis.Extensions.AI.Options.SemdisChatTimeouts",
        // Dependency bag of init-only properties for the chat client: a data type, no behavior.
        "Semdis.Extensions.AI.SemdisChatDependencies",
        // Marker option types that only carry the name of a startup validation run.
        "Semdis.DependencyInjection.SemdisStartupCheck",
        "Semdis.Extensions.AI.Registration.SemdisChatStartupCheck",
    };

    // (b2) Public static classes that may expose non-extension public methods. Every other public static class may only hold extension methods
    // (and constants, properties, fields), because a static class doing real work cannot be replaced, mocked or injected. Keep this list short and commented.
    private static readonly HashSet<string> s_staticWithRealMethodsAllowed = new(StringComparer.Ordinal)
    {
        // Telemetry name holder: the closed vocabulary of metric and trace tag values plus total enum-to-name mappings. Stateless, process-wide by design (like the Meter and ActivitySource), nothing to substitute.
        "Semdis.Extensions.AI.Telemetry.ChatTags",
        // Pure checks over a span that every store must apply identically (same rejections, same messages, same unit-length copy). Stateless, nothing to substitute.
        "Semdis.Abstractions.Embeddings.EmbeddingValidator",
    };

    // (c) Sealed classes that are allowed: value/result types, exceptions, equality records, and the internal engine types.
    private static readonly HashSet<string> s_sealedAllowed = new(StringComparer.Ordinal)
    {
        // Value/result types.
        "Semdis.Abstractions.Results.CacheEntry",
        "Semdis.Abstractions.Results.CachedResponse",
        "Semdis.Abstractions.Scoping.CacheScope", // equality value type; IEquatable<T> is a capability, not a service contract
        // Internal engine types (exceptions and equality records are exempt by rule and need no entry).
        "Semdis.InMemory.Partitioning.Partition",
        "Semdis.InMemory.Partitioning.TagIndex",
        "Semdis.InMemory.Expiry.ExpiryTracker",
        "Semdis.InMemory.Eviction.TenantShares",
        "Semdis.InMemory.Eviction.TenantUsage",
        "Semdis.InMemory.Indexing.CompressedVectors",
        "Semdis.InMemory.Indexing.HnswGraph",
        "Semdis.InMemory.Indexing.HnswLinker",
        "Semdis.InMemory.Indexing.HnswNodes",
        "Semdis.InMemory.Indexing.HnswSlots",
        // The state machine behind the public store and embedder wrappers.
        "Semdis.Resilience.CircuitBreaker",
        // The table of running misses behind the public scope handle.
        "Semdis.Concurrency.SharedCalls",
        // Reads the citations of one answer, for the stream accumulator and the handler.
        "Semdis.Extensions.AI.Runtime.CitationReader",
        // Internal bookkeeping of the dashboard's metrics collector, on the path of every measurement.
        "Semdis.Dashboard.Collection.InstrumentSeries",
        "Semdis.Dashboard.Collection.MetricSeries",
        "Semdis.Dashboard.Collection.SeriesBudget",
    };

    // (d) Non-public top-level types that are allowed.
    private static readonly HashSet<string> s_internalAllowed = new(StringComparer.Ordinal)
    {
        // The canonical-key engine behind the public normalizers, shared by every store so they build the same exact-match keys.
        "Semdis.Abstractions.Matching.QuestionKey",
        // The internal InMemory engine types.
        "Semdis.InMemory.Partitioning.Partition",
        "Semdis.InMemory.Partitioning.TagIndex",
        "Semdis.InMemory.Expiry.ExpiryTracker",
        "Semdis.InMemory.Eviction.TenantShares",
        "Semdis.InMemory.Eviction.TenantUsage",
        // The parts of the two-step index: its storage, split, measurements and byte comparison.
        "Semdis.InMemory.Indexing.CompressedVectors",
        "Semdis.InMemory.Indexing.CompressedPart",
        "Semdis.InMemory.Indexing.CompressedQuery",
        "Semdis.InMemory.Indexing.TwoStepLayout",
        "Semdis.InMemory.Indexing.SignedByteDotProduct",
        // The parts of the HNSW index: its graph, the storage and choice of links, the slots of each node, and the search.
        "Semdis.InMemory.Indexing.HnswGraph",
        "Semdis.InMemory.Indexing.HnswLayout",
        "Semdis.InMemory.Indexing.HnswLinker",
        "Semdis.InMemory.Indexing.HnswNodes",
        "Semdis.InMemory.Indexing.HnswSlots",
        "Semdis.InMemory.Indexing.HnswSearch",
        "Semdis.InMemory.Indexing.ScoredNode",
        "Semdis.InMemory.Indexing.ScoredNodeHeap",
        // The state machine behind the public store and embedder wrappers.
        "Semdis.Resilience.CircuitBreaker",
        // The table of running misses behind the public scope handle.
        "Semdis.Concurrency.SharedCalls",
        // Reads the citations of one answer, for the stream accumulator and the handler.
        "Semdis.Extensions.AI.Runtime.CitationReader",
        // Internal bookkeeping of the dashboard's metrics collector.
        "Semdis.Dashboard.Collection.InstrumentSeries",
        "Semdis.Dashboard.Collection.MetricSeries",
        "Semdis.Dashboard.Collection.SeriesBudget",
        // One internal constants class per package.
        "Semdis.Abstractions.Constants.AbstractionsConstants",
        "Semdis.InMemory.Constants.InMemoryConstants",
        "Semdis.Constants.SemdisConstants",
        "Semdis.Extensions.AI.Constants.ChatConstants",
        "Semdis.Testing.Constants.SemdisTestingConstants",
        "Semdis.Storage.PostgreSql.Constants.PostgreSqlConstants",
        "Semdis.Storage.CosmosDb.Constants.CosmosDbConstants",
        "Semdis.Storage.DynamoDb.Constants.DynamoDbConstants",
        "Semdis.Storage.MongoDb.Constants.MongoDbConstants",
        "Semdis.Storage.Qdrant.Constants.QdrantConstants",
        "Semdis.Storage.Redis.Constants.RedisConstants",
        "Semdis.Storage.Sqlite.Constants.SqliteConstants",
        "Semdis.Dashboard.Constants.DashboardConstants",
        // Source-generated [LoggerMessage] holders.
        "Semdis.Extensions.AI.Telemetry.SemdisChatLog",
        "Semdis.Dashboard.Hosting.DashboardLog",
    };

    // (e) Types allowed outside the assembly namespace: AddX/UseX/MapX extension discoverability convention.
    private static readonly HashSet<string> s_foreignNamespaceAllowed = new(StringComparer.Ordinal)
    {
        "Microsoft.Extensions.DependencyInjection.SemdisServiceCollectionExtensions",
        "Microsoft.Extensions.DependencyInjection.SemdisChatServiceCollectionExtensions",
        "Microsoft.Extensions.AI.SemdisChatClientBuilderExtensions",
        "Microsoft.Extensions.DependencyInjection.SemdisMetricsBuilderExtensions",
        "Microsoft.Extensions.DependencyInjection.SemdisSweeperBuilderExtensions",
        "Microsoft.Extensions.DependencyInjection.SemdisCircuitBreakerBuilderExtensions",
        "Microsoft.Extensions.DependencyInjection.SemdisDashboardServiceCollectionExtensions",
        "Microsoft.AspNetCore.Builder.SemdisDashboardEndpointRouteBuilderExtensions",
    };

    // (f) The template base classes and the interface each must implement.
    private static readonly (string Base, Type Interface)[] s_bases =
    [
        ("Semdis.Abstractions.Matching.QuestionNormalizerBase", typeof(IQuestionNormalizer)),
        ("Semdis.Abstractions.Eviction.EvictionPolicyBase", typeof(IEvictionPolicy)),
        ("Semdis.Abstractions.Stores.SemdisStoreBase", typeof(ISemdisStore)),
        ("Semdis.Abstractions.Stores.SemdisStoreFactoryBase", typeof(ISemdisStoreFactory)),
        ("Semdis.Extensions.AI.Admission.ChatAdmissionPolicyBase", typeof(IChatAdmissionPolicy)),
        ("Semdis.Extensions.AI.Eligibility.ChatEligibilityPolicyBase", typeof(IChatEligibilityPolicy)),
        ("Semdis.Extensions.AI.Fingerprinting.ChatRequestFingerprinterBase", typeof(IChatRequestFingerprinter)),
        ("Semdis.Extensions.AI.Observation.SemdisChatObserverBase", typeof(ISemdisChatObserver)),
        ("Semdis.Extensions.AI.Verification.ChatHitVerifierBase", typeof(IChatHitVerifier)),
    ];

    private static IEnumerable<Type> TopLevelTypes() =>
        s_assemblies.SelectMany(a => a.GetTypes())
            .Where(t => t.DeclaringType is null
                && !t.IsDefined(typeof(CompilerGeneratedAttribute), inherit: false)
                && !t.Name.StartsWith('<')
                && t.Namespace is not "Microsoft.CodeAnalysis" and not "System.Runtime.CompilerServices"
                // Static code coverage instrumentation injects a tracker type into every instrumented assembly.
                && t.Namespace?.StartsWith("Microsoft.CodeCoverage", StringComparison.Ordinal) != true
                && t.Namespace?.StartsWith("System.Diagnostics.CodeAnalysis", StringComparison.Ordinal) != true);

    private static bool IsSemdisInterfaceNamespace(string? ns) =>
        ns is not null && ns.StartsWith("Semdis", StringComparison.Ordinal) && ns.EndsWith(".Interfaces", StringComparison.Ordinal);

    private static bool IsRecord(Type t) => t.GetMethod("<Clone>$", BindingFlags.Public | BindingFlags.Instance) is not null;

    private static string Name(Type t) => t.FullName!;

    private static List<Type> Violations(IEnumerable<Type> source, Func<Type, bool> isViolation) => [.. source.Where(isViolation)];

    private static void AssertNone(List<Type> violations, string rule) =>
        Assert.True(violations.Count == 0, rule + Environment.NewLine + string.Join(Environment.NewLine, violations.Select(Name)));

    [Fact]
    public void A_Every_Public_Interface_Lives_In_An_Interfaces_Namespace()
        => AssertNone(
            Violations(TopLevelTypes().Where(t => t.IsPublic && t.IsInterface), t => !IsSemdisInterfaceNamespace(t.Namespace)),
            "Public interfaces must be in a namespace ending in .Interfaces:");

    [Fact]
    public void A_Interfaces_Namespace_Holds_Only_Interfaces()
        => AssertNone(
            Violations(TopLevelTypes().Where(t => IsSemdisInterfaceNamespace(t.Namespace)), t => !t.IsInterface),
            "Types in .Interfaces namespaces must be interfaces:");

    private static bool IsStatic(Type t) => t.IsAbstract && t.IsSealed;

    private static bool IsExtensionMethod(MethodInfo m) => m.IsStatic && m.IsDefined(typeof(ExtensionAttribute), inherit: false);

    // Public methods that are not extension methods and not property/event accessors or operators.
    private static IEnumerable<MethodInfo> RealPublicMethods(Type t) =>
        t.GetMethods(BindingFlags.Public | BindingFlags.Static | BindingFlags.Instance | BindingFlags.DeclaredOnly)
            .Where(m => !m.IsSpecialName && !IsExtensionMethod(m));

    private static bool IsExemptFromContractRule(Type t) =>
        (t.IsAbstract && !t.IsSealed)                      // the abstract Base classes themselves
        || typeof(Exception).IsAssignableFrom(t)
        || typeof(Attribute).IsAssignableFrom(t)
        || typeof(EventArgs).IsAssignableFrom(t)
        || typeof(Delegate).IsAssignableFrom(t)
        || IsRecord(t);

    // IDisposable, IEquatable<T> and similar System.* interfaces describe a capability, not a replaceable service contract.
    private static bool IsSystemMarker(Type i) => i.Namespace == "System";

    private static bool IsBehindContract(Type t) =>
        t.GetInterfaces().Any(i => !IsSystemMarker(i))      // any real contract, Semdis or Microsoft (IValidateOptions<T>, IOptionsMonitor<T>, IChatClient, ...)
        || BaseChain(t).Any(b => b.Name.EndsWith("Base", StringComparison.Ordinal) && b.Namespace?.StartsWith("Semdis", StringComparison.Ordinal) == true);

    [Fact]
    public void B_Public_Classes_Are_Behind_An_Interface_Or_A_Base_Class()
        => AssertNone(
            Violations(
                TopLevelTypes().Where(t => t.IsPublic && t.IsClass && !IsStatic(t) && !IsExemptFromContractRule(t)),
                t => !IsBehindContract(t) && !s_dataTypesWithoutInterface.Contains(Name(t))),
            "Public classes must implement an interface or derive from a Semdis *Base class, or be a data type on the allowlist:");

    [Fact]
    public void B_Public_Static_Classes_Hold_Only_Extension_Methods()
        => AssertNone(
            Violations(
                TopLevelTypes().Where(t => t.IsPublic && IsStatic(t)),
                t => RealPublicMethods(t).Any() && !s_staticWithRealMethodsAllowed.Contains(Name(t))),
            "Public static classes may only declare extension methods (or be on the commented allowlist). Move real work into an instance behind an interface:");

    [Fact]
    public void B_Data_Type_Allowlist_Has_No_Redundant_Entries()
    {
        var byName = TopLevelTypes().ToDictionary(Name, StringComparer.Ordinal);
        string[] redundant = [.. s_dataTypesWithoutInterface.Where(n => byName.TryGetValue(n, out Type? t) && (IsExemptFromContractRule(t) || IsBehindContract(t) || IsStatic(t)))];
        Assert.True(redundant.Length == 0, "Allowlist entries that already pass the rule on their own (remove them): " + string.Join(", ", redundant));
    }

    [Fact]
    public void C_Sealed_Allowlist_Has_No_Redundant_Entries()
    {
        var byName = TopLevelTypes().ToDictionary(Name, StringComparer.Ordinal);
        string[] redundant = [.. s_sealedAllowed.Where(n => byName.TryGetValue(n, out Type? t) && (typeof(Exception).IsAssignableFrom(t) || IsRecord(t)))];
        Assert.True(redundant.Length == 0, "Sealed allowlist entries already exempt as exceptions or records (remove them): " + string.Join(", ", redundant));
    }

    [Fact]
    public void B_Allowlist_Has_No_Stale_Entries()
    {
        var all = TopLevelTypes().Select(Name).ToHashSet(StringComparer.Ordinal);
        string[] stale = [.. s_dataTypesWithoutInterface.Concat(s_sealedAllowed).Concat(s_internalAllowed).Concat(s_staticWithRealMethodsAllowed).Where(n => !all.Contains(n))];
        Assert.True(stale.Length == 0, "Allowlist entries that name no type: " + string.Join(", ", stale));
    }

    [Fact]
    public void C_Sealed_Classes_Are_Only_The_Allowed_Ones()
        => AssertNone(
            Violations(
                TopLevelTypes().Where(t => t.IsClass && t.IsSealed && !t.IsAbstract && !typeof(Delegate).IsAssignableFrom(t)),
                t => !s_sealedAllowed.Contains(Name(t)) && !typeof(Exception).IsAssignableFrom(t) && !IsRecord(t) && !typeof(Attribute).IsAssignableFrom(t)),
            "Sealed classes must be value/result types, exceptions, equality records or internal engine types on the allowlist:");

    [Fact]
    public void D_Non_Public_Top_Level_Types_Are_Only_The_Allowed_Ones()
        => AssertNone(
            Violations(TopLevelTypes().Where(t => !t.IsPublic), t => !s_internalAllowed.Contains(Name(t))),
            "Non-public top-level types must be on the allowlist (engine types, constants, LoggerMessage holders):");

    [Fact]
    public void E_Namespaces_Start_With_The_Assembly_Name()
    {
        var violations = new List<Type>();
        foreach (Assembly assembly in s_assemblies)
        {
            string name = assembly.GetName().Name!;
            foreach (Type t in TopLevelTypes().Where(t => t.Assembly == assembly))
            {
                bool ok = t.Namespace == name
                    || t.Namespace?.StartsWith(name + ".", StringComparison.Ordinal) == true
                    || s_foreignNamespaceAllowed.Contains(Name(t));
                if (!ok)
                {
                    violations.Add(t);
                }
            }
        }

        AssertNone(violations, "Namespaces must start with the assembly name (except the documented Microsoft.Extensions.* extension classes):");
    }

    [Fact]
    public void E_Foreign_Namespace_Allowlist_Is_Not_Stale()
    {
        var all = TopLevelTypes().Select(Name).ToHashSet(StringComparer.Ordinal);
        Assert.All(s_foreignNamespaceAllowed, n => Assert.Contains(n, all));
    }

    [Fact]
    public void F_Base_Classes_Exist_Are_Abstract_And_Implement_Their_Interface()
    {
        foreach ((string baseName, Type contract) in s_bases)
        {
            Type? type = s_assemblies.Select(a => a.GetType(baseName)).FirstOrDefault(t => t is not null);
            Assert.True(type is not null, baseName + " does not exist");
            Assert.True(type.IsPublic && type.IsClass && type.IsAbstract && !type.IsSealed, baseName + " must be a public abstract class");
            Assert.True(contract.IsAssignableFrom(type), baseName + " must implement " + contract.Name);
        }
    }

    private static IEnumerable<Type> BaseChain(Type t)
    {
        for (Type? b = t.BaseType; b is not null && b != typeof(object); b = b.BaseType)
        {
            yield return b;
        }
    }
}
