using System.ComponentModel.DataAnnotations;

namespace Semdis.Tests;

public sealed class DummyOptions
{
    [Range(1, 10)]
    public int Level { get; set; } = 1;
}
