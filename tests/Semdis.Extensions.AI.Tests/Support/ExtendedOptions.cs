using Microsoft.Extensions.AI;

namespace Semdis.Extensions.AI.Tests.Support;

/// <summary>Options with properties Semdis does not know, like the ones a framework adds.</summary>
internal sealed class ExtendedOptions : ChatOptions
{
    public string? Persona { get; set; }

    public int Depth { get; set; }
}
