using Semdis.Abstractions.Interfaces;
using Semdis.Abstractions.Scoping;

namespace Semdis.Testing.Tests;

/// <summary>Deliberately broken: a removal handles only the first page of its matches, as a store that does not follow a continuation.</summary>
public class FirstPageStore(ISemdisStore inner) : DelegatingStore(inner)
{
    private const int PageSize = 100;

    public override async ValueTask<int> RemoveScopeAsync(CacheScope scope, CancellationToken cancellationToken = default)
        => Math.Min(PageSize, await base.RemoveScopeAsync(scope, cancellationToken));

    public override async ValueTask<int> RemoveByTagAsync(CacheScope scope, string tag, CancellationToken cancellationToken = default)
        => Math.Min(PageSize, await base.RemoveByTagAsync(scope, tag, cancellationToken));
}
