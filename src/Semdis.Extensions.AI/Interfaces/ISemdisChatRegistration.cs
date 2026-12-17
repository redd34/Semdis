namespace Semdis.Extensions.AI.Interfaces;

/// <summary>The recorded, deferred configuration of one cache's chat middleware, registered as a keyed singleton by <c>AddSemdisChat</c>.</summary>
public interface ISemdisChatRegistration
{
    /// <summary>Gets the recorded builder.</summary>
    ISemdisChatBuilder Builder { get; }
}
