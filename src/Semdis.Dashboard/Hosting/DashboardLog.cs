using Microsoft.Extensions.Logging;
using Semdis.Dashboard.Constants;

namespace Semdis.Dashboard.Hosting;

/// <summary>Source-generated log messages of the dashboard (category <c>Semdis.Dashboard</c>).</summary>
internal static partial class DashboardLog
{
    [LoggerMessage(EventId = DashboardConstants.Logging.NotMappedId, Level = LogLevel.Warning, Message = DashboardConstants.Logging.NotMapped)]
    public static partial void NotMapped(ILogger logger, string environment);

    [LoggerMessage(EventId = DashboardConstants.Logging.MappedId, Level = LogLevel.Information, Message = DashboardConstants.Logging.Mapped)]
    public static partial void Mapped(ILogger logger, string pattern);

    [LoggerMessage(EventId = DashboardConstants.Logging.GaugeFailedId, Level = LogLevel.Debug, Message = DashboardConstants.Logging.GaugeFailed)]
    public static partial void GaugeFailed(ILogger logger, string exceptionType);
}
