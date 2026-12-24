using Semdis.Abstractions.Interfaces;
using Semdis.Abstractions.Results;
using Semdis.Abstractions.Scoping;

namespace Semdis.Abstractions.Sources;

/// <summary>What an <see cref="ISourcePolicy"/> decides on.</summary>
/// <param name="CacheName">The name of the cache.</param>
/// <param name="Scope">The scope the answer would be saved in.</param>
/// <param name="Question">The question.</param>
/// <param name="Sources">The sources as they would be saved, at least one.</param>
public sealed record SourcePolicyContext(string CacheName, CacheScope Scope, string Question, IReadOnlyList<CachedSource> Sources);
