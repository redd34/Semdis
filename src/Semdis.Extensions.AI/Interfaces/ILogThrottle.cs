namespace Semdis.Extensions.AI.Interfaces;

/// <summary>A per-key gate that lets the first event through and then at most one per interval, counting what it suppressed.</summary>
public interface ILogThrottle
{
    /// <summary>Tries to acquire the gate of a key.</summary>
    /// <param name="key">The key.</param>
    /// <param name="interval">The minimum interval between two events of the key.</param>
    /// <param name="suppressed">The number of events suppressed since the last one let through, when this method returns <see langword="true"/>.</param>
    /// <returns><see langword="true"/> when the event may be logged.</returns>
    bool TryAcquire(string key, TimeSpan interval, out int suppressed);
}
