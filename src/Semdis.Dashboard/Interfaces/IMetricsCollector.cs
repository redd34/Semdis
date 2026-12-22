using System.Text.Json;

namespace Semdis.Dashboard.Interfaces;

/// <summary>Listens to the <c>Semdis</c> meter, keeps the current value of every series and writes them as the JSON feed.</summary>
public interface IMetricsCollector
{
    /// <summary>Starts listening. Until then it costs nothing. Calling it again changes nothing.</summary>
    void Start();

    /// <summary>Stops listening for good.</summary>
    void Stop();

    /// <summary>Reads the gauges and writes one feed document.</summary>
    /// <param name="writer">Where to write.</param>
    void Write(Utf8JsonWriter writer);
}
