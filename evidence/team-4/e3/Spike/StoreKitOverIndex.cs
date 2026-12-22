// What an index author can do today: put the index inside InMemoryStore and run the shipped store kit.
using Semdis.Abstractions.Interfaces;
using Semdis.Abstractions.Stores;
using Semdis.InMemory;
using Semdis.Testing.Conformance;

namespace Spike;

public sealed class InMemoryWithIndex(IVectorIndexFactory index) : SemdisStoreFactoryBase
{
    public override StoreCapabilities Capabilities => StoreCapabilities.Baseline | StoreCapabilities.Tags | StoreCapabilities.TimeToLive | StoreCapabilities.SizeLimits;

    protected override ISemdisStore CreateStore(StoreCreationContext c) => new InMemoryStore(
        new InMemoryStoreOptions
        {
            SimilarityThreshold = c.Settings.SimilarityThreshold, ExactMatch = c.Settings.ExactMatch, TimeToLive = c.Settings.TimeToLive,
            MaxEntries = c.Settings.MaxEntries, MaxBytes = c.Settings.MaxBytes, MaxEntryBytes = c.Settings.MaxEntryBytes, TimeProvider = c.TimeProvider,
        },
        new InMemoryStoreComponents { VectorIndexFactory = index });
}

public sealed class StoreKit_None : SemdisStoreConformanceTests { public override ISemdisStoreFactory CreateFactory() => new InMemoryWithIndex(new ListIndexFactory(Bug.None)); }
public sealed class StoreKit_RemoveAtForgetsToMoveLast : SemdisStoreConformanceTests { public override ISemdisStoreFactory CreateFactory() => new InMemoryWithIndex(new ListIndexFactory(Bug.RemoveAtForgetsToMoveLast)); }
public sealed class StoreKit_ReplaceIgnored : SemdisStoreConformanceTests { public override ISemdisStoreFactory CreateFactory() => new InMemoryWithIndex(new ListIndexFactory(Bug.ReplaceIgnored)); }
public sealed class StoreKit_IgnoresQueryNorm : SemdisStoreConformanceTests { public override ISemdisStoreFactory CreateFactory() => new InMemoryWithIndex(new ListIndexFactory(Bug.IgnoresQueryNorm)); }
public sealed class StoreKit_IgnoresExpiry : SemdisStoreConformanceTests { public override ISemdisStoreFactory CreateFactory() => new InMemoryWithIndex(new ListIndexFactory(Bug.IgnoresExpiry)); }
