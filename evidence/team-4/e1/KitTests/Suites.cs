using Semdis.Abstractions.Interfaces;
using Semdis.Abstractions.Stores;
using Semdis.Testing.Conformance;

namespace KitGaps;

public sealed class Factory(Bug bug) : SemdisStoreFactoryBase
{
    public override StoreCapabilities Capabilities => StoreCapabilities.Baseline | StoreCapabilities.Tags | StoreCapabilities.TimeToLive;

    protected override ISemdisStore CreateStore(StoreCreationContext context) => new SampleStore(context.Settings, context.TimeProvider, bug);
}

// Each class below runs the whole shipped kit (plus the Gap_ tests of GapTests) against one store.
public sealed class Correct : GapTests { public override ISemdisStoreFactory CreateFactory() => new Factory(Bug.None); }
public sealed class ForgetsToNormalize : GapTests { public override ISemdisStoreFactory CreateFactory() => new Factory(Bug.ForgetsToNormalize); }
public sealed class UpsertKeepsOldTags : GapTests { public override ISemdisStoreFactory CreateFactory() => new Factory(Bug.UpsertKeepsOldTags); }
public sealed class UpsertKeepsOldExpiry : GapTests { public override ISemdisStoreFactory CreateFactory() => new Factory(Bug.UpsertKeepsOldExpiry); }
public sealed class ExpiryFilteredAfterTop1 : GapTests { public override ISemdisStoreFactory CreateFactory() => new Factory(Bug.ExpiryFilteredAfterTop1); }

// Controls: the two stores that ship today.
public sealed class ShippedInMemory : GapTests { public override ISemdisStoreFactory CreateFactory() => new Semdis.Stores.InMemoryStoreFactory(); }

// Needs a PostgreSQL with pgvector: set SEMDIS_PG to a connection string. Not part of run.sh.
public sealed class ShippedPostgres : GapTests
{
    public override ISemdisStoreFactory CreateFactory() => new Semdis.Storage.PostgreSql.PgVectorStoreFactory(
        Npgsql.NpgsqlDataSource.Create(Environment.GetEnvironmentVariable("SEMDIS_PG")!),
        new Semdis.Storage.PostgreSql.PgVectorStoreOptions { Schema = "gap_" + Guid.NewGuid().ToString("N") });
}
