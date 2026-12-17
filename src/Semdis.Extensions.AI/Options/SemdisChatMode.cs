namespace Semdis.Extensions.AI.Options;

/// <summary>How the chat middleware treats traffic. <c>Serve</c> arrives in a later phase as an additive value.</summary>
public enum SemdisChatMode
{
    /// <summary>The middleware is a transparent pass-through: no cache, embedding or resolver work.</summary>
    Bypass = 0,

    /// <summary>Passive measurement: the provider is always called exactly once and no cached answer is ever returned.</summary>
    Observe = 1,
}
