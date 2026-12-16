using System.Collections.Concurrent;

namespace Semdis;

/// <summary>A per-key gate that lets the first event through and then at most one per interval, counting what it suppressed. Driven by a <see cref="TimeProvider"/>.</summary>
internal sealed class LogThrottle(TimeProvider timeProvider)
{
    private readonly ConcurrentDictionary<string, Gate> _gates = new(StringComparer.Ordinal);

    public bool TryAcquire(string key, TimeSpan interval, out int suppressed)
    {
        Gate gate = _gates.GetOrAdd(key, static _ => new Gate());
        long now = timeProvider.GetTimestamp();
        lock (gate)
        {
            if (!gate.Started || timeProvider.GetElapsedTime(gate.Last, now) >= interval)
            {
                gate.Started = true;
                gate.Last = now;
                suppressed = gate.Suppressed;
                gate.Suppressed = 0;
                return true;
            }

            gate.Suppressed++;
            suppressed = 0;
            return false;
        }
    }

    private sealed class Gate
    {
        public bool Started { get; set; }

        public long Last { get; set; }

        public int Suppressed { get; set; }
    }
}
