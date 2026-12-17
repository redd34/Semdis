using Semdis.Extensions.AI.Interfaces;

namespace Semdis.Extensions.AI.Registration;

/// <summary>The default <see cref="ISemdisChatRegistration"/>: the recorded, deferred configuration of one cache's chat middleware.</summary>
/// <param name="builder">The recorded builder.</param>
public class SemdisChatRegistration(ISemdisChatBuilder builder) : ISemdisChatRegistration
{
    /// <inheritdoc/>
    public ISemdisChatBuilder Builder { get; } = builder;
}
