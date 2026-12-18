namespace Semdis.Extensions.AI.Options;

/// <summary>How the chat middleware treats traffic.</summary>
public enum SemdisChatMode
{
    /// <summary>The middleware is a transparent pass-through: no cache, embedding or resolver work.</summary>
    Bypass = 0,

    /// <summary>Passive measurement: the provider is always called exactly once and no cached answer is ever returned.</summary>
    Observe = 1,

    /// <summary>
    /// Active serving: an eligible request that hits the cache (and passes the optional verifier) gets the cached answer and the provider is not called.
    /// A miss, a timeout, an ineligible request or any cache failure calls the provider exactly once and admits its answer, like <see cref="Observe"/>.
    /// </summary>
    Serve = 2,
}
