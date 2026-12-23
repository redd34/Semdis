namespace Semdis.Resilience;

/// <summary>
/// Thrown instead of calling a store or embedder that failed several times in a row, until <see cref="SemdisCircuitBreakerOptions.BreakDuration"/>
/// has passed. Handle it like any other failure of the store or embedder.
/// </summary>
public sealed class CircuitOpenException : Exception
{
    /// <summary>Initializes a new instance of the <see cref="CircuitOpenException"/> class.</summary>
    public CircuitOpenException()
    {
    }

    /// <summary>Initializes a new instance of the <see cref="CircuitOpenException"/> class.</summary>
    /// <param name="message">The error message.</param>
    public CircuitOpenException(string message)
        : base(message)
    {
    }

    /// <summary>Initializes a new instance of the <see cref="CircuitOpenException"/> class.</summary>
    /// <param name="message">The error message.</param>
    /// <param name="innerException">The exception that caused this one.</param>
    public CircuitOpenException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
