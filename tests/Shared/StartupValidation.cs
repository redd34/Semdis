using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Semdis.Tests.Shared;

/// <summary>Runs the checks registered with <c>ValidateOnStart</c>, as a host does when it starts.</summary>
internal static class StartupValidation
{
    public static Task ValidateOnStartAsync(this IServiceProvider services, CancellationToken cancellationToken)
    {
        // Options 10 has only IStartupValidator, which Options 11 marks obsolete in favour of IAsyncStartupValidator.
#if SEMDIS_FLOOR_DEPENDENCIES
        cancellationToken.ThrowIfCancellationRequested();
        services.GetRequiredService<IStartupValidator>().Validate();
        return Task.CompletedTask;
#else
        return services.GetRequiredService<IAsyncStartupValidator>().ValidateAsync(cancellationToken);
#endif
    }
}
