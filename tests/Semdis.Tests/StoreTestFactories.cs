using Semdis.Abstractions.Stores;
using Semdis.Stores;

namespace Semdis.Tests;

/// <summary>A store factory that builds the real in-memory store and records every context it was asked to build for.</summary>
public class RecordingStoreFactory : SemdisStoreFactoryBase
{
    public List<StoreCreationContext> Contexts { get; } = [];

    public override StoreCapabilities Capabilities => StoreCapabilities.Baseline
        | StoreCapabilities.Tags
        | StoreCapabilities.TimeToLive
        | StoreCapabilities.SizeLimits
        | StoreCapabilities.ComponentOverrides;

    protected override ISemdisStore CreateStore(StoreCreationContext context)
    {
        Contexts.Add(context);
        return new InMemoryStoreFactory().Create(context);
    }
}

/// <summary>A second recording factory type, so two caches can be told apart by their factory.</summary>
public sealed class OtherRecordingStoreFactory : RecordingStoreFactory
{
    public override string ToString() => nameof(OtherRecordingStoreFactory);
}

/// <summary>A recording factory whose constructor needs an argument, so it cannot be created without a container.</summary>
public sealed class NeedsArgumentStoreFactory(string unused) : RecordingStoreFactory
{
    public string Unused { get; } = unused;
}

/// <summary>A factory that reports only the given capabilities and counts how often a store is requested.</summary>
internal sealed class LimitedStoreFactory(StoreCapabilities capabilities) : SemdisStoreFactoryBase
{
    public int Created { get; private set; }

    public override StoreCapabilities Capabilities => capabilities;

    protected override ISemdisStore CreateStore(StoreCreationContext context)
    {
        Created++;
        return new InMemoryStoreFactory().Create(context);
    }
}

/// <summary>A broken factory that returns no store.</summary>
internal sealed class NullStoreFactory : SemdisStoreFactoryBase
{
    public override StoreCapabilities Capabilities => StoreCapabilities.Baseline;

    protected override ISemdisStore CreateStore(StoreCreationContext context) => null!;
}
