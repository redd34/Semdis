namespace Semdis;

/// <summary>The recorded, deferred configuration of one cache's chat middleware, registered as a keyed singleton by <c>AddSemdisChat</c>.</summary>
internal sealed class SemdisChatRegistration(SemdisChatBuilder builder)
{
    public SemdisChatBuilder Builder { get; } = builder;
}
