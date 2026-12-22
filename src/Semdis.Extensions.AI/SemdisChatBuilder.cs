using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Semdis.Extensions.AI.Admission;
using Semdis.Extensions.AI.Constants;
using Semdis.Extensions.AI.Eligibility;
using Semdis.Extensions.AI.Fingerprinting;
using Semdis.Extensions.AI.Interfaces;
using Semdis.Extensions.AI.Options;
using Semdis.Extensions.AI.Runtime;
using Semdis.Extensions.AI.Scoping;
using Semdis.Extensions.AI.Verification;

namespace Semdis.Extensions.AI;

/// <summary>
/// Configures the chat middleware of one cache. Resolution order for every part: an explicit call here, then a service registered in dependency injection, then the built-in default
/// (except the scope resolver, which has no default: tenant isolation is never guessed).
/// </summary>
public class SemdisChatBuilder : ISemdisChatBuilder
{
    private readonly List<Action<SemdisChatOptions>> _optionsActions = [];
    private readonly List<IChatBypassRule> _rules = [];
    private readonly List<IChatProviderAdapter> _adapters = [];
    private readonly List<IFingerprintContributor> _contributors = [];
    private readonly List<ISemdisChatObserver> _observers = [];
    private Func<IServiceProvider, ISemdisChatScopeResolver>? _resolver;
    private Func<string, Range?>? _questionSelector;
    private IChatEligibilityPolicy? _eligibility;
    private IChatRequestFingerprinter? _fingerprinter;
    private IChatAdmissionPolicy? _admission;
    private Func<IServiceProvider, IChatHitVerifier>? _verifier;
    private TimeProvider? _timeProvider;

    /// <summary>Initializes a new instance of the <see cref="SemdisChatBuilder"/> class.</summary>
    /// <param name="cacheName">The cache name.</param>
    public SemdisChatBuilder(string cacheName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(cacheName);
        CacheName = cacheName;
        OptionsName = cacheName;
    }

    /// <summary>Gets the cache name.</summary>
    public string CacheName { get; }

    /// <summary>Gets or sets the name of the options instance. Defaults to the cache name.</summary>
    public string OptionsName
    {
        get;
        set
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(value);
            field = value;
        }
    }

    /// <inheritdoc/>
    public ISemdisChatBuilder Configure(Action<SemdisChatOptions> configure)
    {
        ArgumentNullException.ThrowIfNull(configure);
        _optionsActions.Add(configure);
        return this;
    }

    /// <inheritdoc/>
    public ISemdisChatBuilder UseScopeResolver(ISemdisChatScopeResolver resolver)
    {
        ArgumentNullException.ThrowIfNull(resolver);
        _resolver = _ => resolver;
        return this;
    }

    /// <inheritdoc/>
    public ISemdisChatBuilder UseScopeResolver<T>()
        where T : class, ISemdisChatScopeResolver
    {
        _resolver = sp => ActivatorUtilities.GetServiceOrCreateInstance<T>(sp);
        return this;
    }

    /// <inheritdoc/>
    public ISemdisChatBuilder UseScopeResolver(Func<IServiceProvider, ISemdisChatScopeResolver> factory)
    {
        ArgumentNullException.ThrowIfNull(factory);
        _resolver = factory;
        return this;
    }

    /// <inheritdoc/>
    public ISemdisChatBuilder UseScopeResolver(Func<ChatRequestView, CancellationToken, ValueTask<ChatScopeResolution>> resolve)
    {
        ArgumentNullException.ThrowIfNull(resolve);
        _resolver = _ => new DelegateScopeResolver(resolve);
        return this;
    }

    /// <inheritdoc/>
    public ISemdisChatBuilder UseSingleTenantScope(string authorizationScope, string knowledgeRevision, string tenantId = ChatConstants.Defaults.TenantId) =>
        UseScopeResolver(new SingleTenantScopeResolver(authorizationScope, knowledgeRevision, tenantId));

    /// <inheritdoc/>
    public ISemdisChatBuilder AddBypassRule(IChatBypassRule rule)
    {
        ArgumentNullException.ThrowIfNull(rule);
        _rules.Add(rule);
        return this;
    }

    /// <inheritdoc/>
    public ISemdisChatBuilder ReplaceEligibilityPolicy(IChatEligibilityPolicy policy)
    {
        ArgumentNullException.ThrowIfNull(policy);
        _eligibility = policy;
        return this;
    }

    /// <inheritdoc/>
    public ISemdisChatBuilder UseQuestionSelector(Func<string, Range?> selector)
    {
        ArgumentNullException.ThrowIfNull(selector);
        _questionSelector = selector;
        return this;
    }

    /// <inheritdoc/>
    public ISemdisChatBuilder AddProviderAdapter(IChatProviderAdapter adapter)
    {
        ArgumentNullException.ThrowIfNull(adapter);
        _adapters.Add(adapter);
        return this;
    }

    /// <inheritdoc/>
    public ISemdisChatBuilder UseFingerprinter(IChatRequestFingerprinter fingerprinter)
    {
        ArgumentNullException.ThrowIfNull(fingerprinter);
        _fingerprinter = fingerprinter;
        return this;
    }

    /// <inheritdoc/>
    public ISemdisChatBuilder AddFingerprintContributor(IFingerprintContributor contributor)
    {
        ArgumentNullException.ThrowIfNull(contributor);
        _contributors.Add(contributor);
        return this;
    }

    /// <inheritdoc/>
    public ISemdisChatBuilder UseAdmissionPolicy(IChatAdmissionPolicy policy)
    {
        ArgumentNullException.ThrowIfNull(policy);
        _admission = policy;
        return this;
    }

    /// <inheritdoc/>
    public ISemdisChatBuilder UseHitVerifier(IChatHitVerifier verifier)
    {
        ArgumentNullException.ThrowIfNull(verifier);
        _verifier = _ => verifier;
        return this;
    }

    /// <inheritdoc/>
    public ISemdisChatBuilder UseHitVerifier<T>()
        where T : class, IChatHitVerifier
    {
        _verifier = sp => ActivatorUtilities.GetServiceOrCreateInstance<T>(sp);
        return this;
    }

    /// <inheritdoc/>
    public ISemdisChatBuilder AddObserver(ISemdisChatObserver observer)
    {
        ArgumentNullException.ThrowIfNull(observer);
        _observers.Add(observer);
        return this;
    }

    /// <inheritdoc/>
    public ISemdisChatBuilder UseTimeProvider(TimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(timeProvider);
        _timeProvider = timeProvider;
        return this;
    }

    /// <inheritdoc/>
    public IReadOnlyList<Action<SemdisChatOptions>> OptionsActions => _optionsActions;

    /// <inheritdoc/>
    public ISemdisChatBuilder Merge(ISemdisChatBuilder later)
    {
        ArgumentNullException.ThrowIfNull(later);
        if (later is not SemdisChatBuilder other)
        {
            throw new ArgumentException($"Only builders created by {nameof(SemdisChatBuilder)} can be merged.", nameof(later));
        }

        var merged = new SemdisChatBuilder(CacheName) { OptionsName = other.OptionsName };
        merged._optionsActions.AddRange(_optionsActions);
        merged._optionsActions.AddRange(other._optionsActions);
        merged._rules.AddRange(_rules);
        merged._rules.AddRange(other._rules);
        merged._adapters.AddRange(_adapters);
        merged._adapters.AddRange(other._adapters);
        merged._contributors.AddRange(_contributors);
        merged._contributors.AddRange(other._contributors);
        merged._observers.AddRange(_observers);
        merged._observers.AddRange(other._observers);
        merged._resolver = other._resolver ?? _resolver;
        merged._questionSelector = other._questionSelector ?? _questionSelector;
        merged._eligibility = other._eligibility ?? _eligibility;
        merged._fingerprinter = other._fingerprinter ?? _fingerprinter;
        merged._admission = other._admission ?? _admission;
        merged._verifier = other._verifier ?? _verifier;
        merged._timeProvider = other._timeProvider ?? _timeProvider;
        return merged;
    }

    /// <inheritdoc/>
    public SemdisChatDependencies Build(IServiceProvider? services, IOptionsMonitor<SemdisChatOptions>? monitor, IReadOnlyList<Action<SemdisChatOptions>> localOptionsActions)
    {
        ISemdisChatScopeResolver resolver = CreateScopeResolver(services ?? EmptyServices.Instance);

        IChatProviderAdapter[] adapters = [.. Distinct([.. _adapters, .. All<IChatProviderAdapter>(services)])];
        IChatBypassRule[] rules = [.. All<IChatBypassRule>(services), .. _rules];
        IFingerprintContributor[] contributors = [.. Distinct<IFingerprintContributor>([.. _contributors, .. All<IFingerprintContributor>(services), .. adapters])];
        ISemdisChatObserver[] observers = [.. All<ISemdisChatObserver>(services), .. _observers];

        IBuiltInChatBypassRules? builtInRules = services?.GetService<IBuiltInChatBypassRules>();
        IOptionsMonitor<SemdisChatOptions> effective = new LayeredOptionsMonitor(monitor, OptionsName, localOptionsActions);
        return new SemdisChatDependencies
        {
            Options = effective,
            OptionsName = OptionsName,
            ScopeResolver = resolver,
            QuestionSelector = _questionSelector,
            Eligibility = _eligibility ?? services?.GetService<IChatEligibilityPolicy>() ?? new DefaultChatEligibilityPolicy(rules, adapters, builtInRules),
            Fingerprinter = _fingerprinter ?? services?.GetService<IChatRequestFingerprinter>() ?? new Sha256ChatRequestFingerprinter(contributors, builtInRules),
            Admission = _admission ?? services?.GetService<IChatAdmissionPolicy>() ?? DefaultChatAdmissionPolicy.Instance,
            Observers = observers,
            LoggerFactory = services?.GetService<Microsoft.Extensions.Logging.ILoggerFactory>(),
            TimeProvider = _timeProvider ?? services?.GetService<TimeProvider>() ?? TimeProvider.System,
            ProbeRunner = services?.GetService<IChatProbeRunner>() ?? ChatProbeRunner.Default,
            Verifier = CreateVerifier(services ?? EmptyServices.Instance),
            Replay = services?.GetService<IChatReplayFactory>() ?? ChatReplayFactory.Instance,
        };
    }

    // A client built from the root provider outlives every request, so a resolver or verifier taken once would keep the first request's tenant or user: it is taken from a new service scope
    // for each request. A client built inside a scope keeps that scope, where the application may already have filled in the tenant.
    // In Microsoft's container the scope factory is the root provider itself; any other provider counts as a scope.
    private static IServiceScopeFactory? RootScopes(IServiceProvider services) =>
        services.GetService<IServiceScopeFactory>() is { } scopes && ReferenceEquals(scopes, services.GetService<IServiceProvider>()) ? scopes : null;

    private ISemdisChatScopeResolver CreateScopeResolver(IServiceProvider services)
    {
        if (RootScopes(services) is not { } scopes)
        {
            return ResolveScopeResolver(services);
        }

        // Taken once now, so a missing or broken registration fails when the client is built and not on the first request.
        _ = InNewScope(scopes, ResolveScopeResolver);
        return new PerRequestScopeResolver(scopes, ResolveScopeResolver);
    }

    // Building is synchronous, but a service in the scope may implement only IAsyncDisposable, which a synchronous release refuses.
    // So the release is started and not waited for; for a service that is released synchronously it is done on return.
    private static T InNewScope<T>(IServiceScopeFactory scopes, Func<IServiceProvider, T> resolve)
    {
        AsyncServiceScope scope = scopes.CreateAsyncScope();
        try
        {
            return resolve(scope.ServiceProvider);
        }
        finally
        {
            _ = ReleaseAsync(scope);
        }
    }

    private static async Task ReleaseAsync(AsyncServiceScope scope) => await scope.DisposeAsync().ConfigureAwait(false);

    private IChatHitVerifier? CreateVerifier(IServiceProvider services)
    {
        if (RootScopes(services) is not { } scopes)
        {
            return ResolveVerifier(services);
        }

        // Taken once now, to learn whether there is one and so that a broken registration fails when the client is built.
        return InNewScope(scopes, ResolveVerifier) is null ? null : new PerRequestVerifier(scopes, ResolveVerifier);
    }

    private IChatHitVerifier? ResolveVerifier(IServiceProvider services) =>
        _verifier?.Invoke(services)
        ?? (services as IKeyedServiceProvider)?.GetKeyedService<IChatHitVerifier>(CacheName)
        ?? services.GetService<IChatHitVerifier>();

    private ISemdisChatScopeResolver ResolveScopeResolver(IServiceProvider services) =>
        _resolver?.Invoke(services)
        ?? (services as IKeyedServiceProvider)?.GetKeyedService<ISemdisChatScopeResolver>(CacheName)
        ?? services.GetService<ISemdisChatScopeResolver>()
        ?? throw new InvalidOperationException(
            $"No scope resolver is configured for the Semdis chat middleware of cache '{CacheName}'. Call UseScopeResolver(...) to resolve the tenant, authorization scope and knowledge revision per request, or UseSingleTenantScope(...) for a single-tenant app.");

    // One instance registered through several routes (adapter and contributor) must contribute once; distinct instances sharing a name still throw in the fingerprinter.
    private static IEnumerable<T> Distinct<T>(IEnumerable<T> items)
        where T : class => items.Distinct((IEqualityComparer<T>)ReferenceEqualityComparer.Instance);

    // Tolerant of minimal service providers (the empty one a ChatClientBuilder uses without dependency injection).
    private static IEnumerable<T> All<T>(IServiceProvider? services) => services?.GetService(typeof(IEnumerable<T>)) as IEnumerable<T> ?? [];

    private sealed class DelegateScopeResolver(Func<ChatRequestView, CancellationToken, ValueTask<ChatScopeResolution>> resolve) : ISemdisChatScopeResolver
    {
        public ValueTask<ChatScopeResolution> ResolveAsync(ChatRequestView request, CancellationToken cancellationToken) => resolve(request, cancellationToken);
    }

    private sealed class PerRequestScopeResolver(IServiceScopeFactory scopes, Func<IServiceProvider, ISemdisChatScopeResolver> resolve) : ISemdisChatScopeResolver
    {
        public async ValueTask<ChatScopeResolution> ResolveAsync(ChatRequestView request, CancellationToken cancellationToken)
        {
            AsyncServiceScope scope = scopes.CreateAsyncScope();
            await using (scope.ConfigureAwait(false))
            {
                return await resolve(scope.ServiceProvider).ResolveAsync(request, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    // Fails closed like any verifier: a verifier that can no longer be created throws, and the hit is not served.
    private sealed class PerRequestVerifier(IServiceScopeFactory scopes, Func<IServiceProvider, IChatHitVerifier?> resolve) : IChatHitVerifier
    {
        public async ValueTask<ChatHitVerdict> VerifyAsync(ChatHitCandidate candidate, CancellationToken cancellationToken)
        {
            AsyncServiceScope scope = scopes.CreateAsyncScope();
            await using (scope.ConfigureAwait(false))
            {
                return await resolve(scope.ServiceProvider)!.VerifyAsync(candidate, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    private sealed class EmptyServices : IServiceProvider
    {
        public static EmptyServices Instance { get; } = new();

        public object? GetService(Type serviceType) => null;
    }
}
