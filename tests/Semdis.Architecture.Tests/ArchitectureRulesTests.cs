using System.Reflection;
using ArchUnitNET.Fluent;
using ArchUnitNET.Loader;
using ArchUnitNET.xUnitV3;
using Semdis.Abstractions.Interfaces;
using Semdis.Dashboard;
using Semdis.Extensions.AI;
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
/// ArchUnitNET rules for the dependency graph and naming/visibility conventions of the shipped assemblies.
/// Where a rule overlaps a reflection check in <see cref="StructureRulesTests"/> the stronger reflection check is kept there and this file
/// only adds what reflection cannot express (assembly layering, type-level dependency edges).
/// </summary>
public sealed class ArchitectureRulesTests
{
    private static readonly Assembly s_abstractions = typeof(ISemdisCache).Assembly;
    private static readonly Assembly s_inMemory = typeof(InMemoryStore).Assembly;
    private static readonly Assembly s_di = typeof(SemdisCache).Assembly;
    private static readonly Assembly s_chat = typeof(SemdisChatClient).Assembly;
    private static readonly Assembly s_testing = typeof(IStoreConformanceSuite).Assembly;
    private static readonly Assembly[] s_storage =
    [
        typeof(CosmosDbStore).Assembly,
        typeof(DynamoDbStore).Assembly,
        typeof(MongoDbStore).Assembly,
        typeof(PgVectorStore).Assembly,
        typeof(QdrantStore).Assembly,
        typeof(RedisStore).Assembly,
        typeof(SqliteStore).Assembly,
    ];

    private static readonly Assembly s_dashboard = typeof(SemdisDashboardOptions).Assembly;

    private static readonly ArchUnitNET.Domain.Architecture s_architecture = new ArchLoader()
        .LoadAssemblies([s_abstractions, s_inMemory, s_di, s_chat, s_testing, s_dashboard, .. s_storage])
        .Build();

    public static TheoryData<string> StoragePackages => [.. s_storage.Select(assembly => assembly.GetName().Name!)];

    [Fact]
    public void Abstractions_Depends_On_No_Other_Semdis_Assembly()
        => ArchRuleDefinition.Types().That().ResideInAssembly(s_abstractions)
            .Should().NotDependOnAny(ArchRuleDefinition.Types().That().ResideInAssembly(s_inMemory)
                .Or().ResideInAssembly(s_di)
                .Or().ResideInAssembly(s_chat)
                .Or().ResideInAssembly(s_testing)
                .Or().ResideInAssembly(s_storage[0], s_storage[1..]))
            .Check(s_architecture);

    [Fact]
    public void InMemory_Depends_Only_On_Abstractions()
        => ArchRuleDefinition.Types().That().ResideInAssembly(s_inMemory)
            .Should().NotDependOnAny(ArchRuleDefinition.Types().That().ResideInAssembly(s_di)
                .Or().ResideInAssembly(s_chat)
                .Or().ResideInAssembly(s_testing)
                .Or().ResideInAssembly(s_storage[0], s_storage[1..]))
            .Check(s_architecture);

    [Fact]
    public void Extensions_AI_Does_Not_Depend_On_A_Storage_Package()
        => ArchRuleDefinition.Types().That().ResideInAssembly(s_chat)
            .Should().NotDependOnAny(ArchRuleDefinition.Types().That().ResideInAssembly(s_storage[0], s_storage[1..]))
            .Check(s_architecture);

    // A storage provider brings only its database driver, never an engine it does not use or another provider
    // (docs/extending/storage-providers.md).
    [Theory]
    [MemberData(nameof(StoragePackages))]
    public void A_Storage_Package_Depends_Only_On_Abstractions(string package)
    {
        Assembly storage = s_storage.Single(assembly => assembly.GetName().Name == package);
        Assembly[] others = [s_inMemory, s_di, s_chat, s_testing, .. s_storage.Where(assembly => assembly != storage)];

        ArchRuleDefinition.Types().That().ResideInAssembly(storage)
            .Should().NotDependOnAny(ArchRuleDefinition.Types().That().ResideInAssembly(others[0], others[1..]))
            .Check(s_architecture);
    }

    [Fact]
    public void Semdis_Does_Not_Depend_On_Extensions_AI()
        => ArchRuleDefinition.Types().That().ResideInAssembly(s_di)
            .Should().NotDependOnAny(ArchRuleDefinition.Types().That().ResideInAssembly(s_chat))
            .Check(s_architecture);

    [Fact]
    public void Semdis_Does_Not_Depend_On_Testing()
        => ArchRuleDefinition.Types().That().ResideInAssembly(s_di)
            .Should().NotDependOnAny(ArchRuleDefinition.Types().That().ResideInAssembly(s_testing))
            .Check(s_architecture);

    // An application chooses a store provider; the packages it builds on never pull one in.
    [Fact]
    public void Semdis_Does_Not_Depend_On_A_Storage_Package()
        => ArchRuleDefinition.Types().That().ResideInAssembly(s_di)
            .Should().NotDependOnAny(ArchRuleDefinition.Types().That().ResideInAssembly(s_storage[0], s_storage[1..]))
            .Check(s_architecture);

    [Fact]
    public void Testing_Depends_Only_On_Abstractions()
        => ArchRuleDefinition.Types().That().ResideInAssembly(s_testing)
            .Should().NotDependOnAny(ArchRuleDefinition.Types().That().ResideInAssembly(s_inMemory)
                .Or().ResideInAssembly(s_di)
                .Or().ResideInAssembly(s_chat)
                .Or().ResideInAssembly(s_storage[0], s_storage[1..]))
            .Check(s_architecture);

    // The dashboard brings ASP.NET Core, which no application that only caches should have to load.
    [Fact]
    public void Nothing_Depends_On_The_Dashboard()
        => ArchRuleDefinition.Types().That().DoNotResideInAssembly(s_dashboard)
            .Should().NotDependOnAny(ArchRuleDefinition.Types().That().ResideInAssembly(s_dashboard))
            .Check(s_architecture);

    // It reads the meter, not the packages that write to it, so it works with any store and with or without the chat middleware.
    [Fact]
    public void Dashboard_Depends_Only_On_The_Core_Package()
        => ArchRuleDefinition.Types().That().ResideInAssembly(s_dashboard)
            .Should().NotDependOnAny(ArchRuleDefinition.Types().That().ResideInAssembly(s_inMemory)
                .Or().ResideInAssembly(s_chat)
                .Or().ResideInAssembly(s_testing)
                .Or().ResideInAssembly(s_storage[0], s_storage[1..]))
            .Check(s_architecture);

    // Overlaps StructureRulesTests.A_Every_Public_Interface_Lives_In_An_Interfaces_Namespace (reflection, stronger: also checks the reverse direction).
    // Kept here as the ArchUnit statement of the rule over every loaded type, including non-public ones.
    [Fact]
    public void Interfaces_Reside_In_Interfaces_Namespaces()
        => ArchRuleDefinition.Interfaces().That().ResideInNamespaceMatching(@"^Semdis(\..*)?$")
            .Should().ResideInNamespaceMatching(@"^Semdis(\..+)?\.Interfaces$")
            .Check(s_architecture);

    // Overlaps StructureRulesTests.F_Base_Classes_Exist_Are_Abstract_And_Implement_Their_Interface (reflection, stronger: pins the exact base list).
    [Fact]
    public void Base_Classes_Are_Abstract()
        => ArchRuleDefinition.Classes().That().HaveNameEndingWith("Base")
            .Should().BeAbstract()
            .Check(s_architecture);

    [Fact]
    public void Constants_Namespaces_Hold_Only_Non_Public_Types()
        => ArchRuleDefinition.Types().That().ResideInNamespaceMatching(@"^Semdis(\..*)?\.Constants$")
            .Should().NotBePublic()
            .Check(s_architecture);
}
