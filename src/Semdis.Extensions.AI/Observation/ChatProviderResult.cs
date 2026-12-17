namespace Semdis.Extensions.AI.Observation;

/// <summary>How the provider call ended.</summary>
public enum ChatProviderResult
{
    /// <summary>The provider was not called (or, for a bypassed stream, not tracked).</summary>
    NotCalled = 0,

    /// <summary>The provider returned normally.</summary>
    Succeeded = 1,

    /// <summary>The provider threw.</summary>
    Failed = 2,

    /// <summary>The caller cancelled.</summary>
    Canceled = 3,

    /// <summary>A streaming consumer stopped before the end.</summary>
    Abandoned = 4,
}
