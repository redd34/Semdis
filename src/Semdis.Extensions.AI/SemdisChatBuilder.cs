using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Semdis.Abstractions.Results;
using Semdis.Extensions.AI.Admission;
using Semdis.Extensions.AI.Constants;
using Semdis.Extensions.AI.Eligibility;
using Semdis.Extensions.AI.Fingerprinting;
using Semdis.Extensions.AI.Interfaces;
using Semdis.Extensions.AI.Options;
using Semdis.Extensions.AI.Runtime;
using Semdis.Extensions.AI.Scoping;
using Semdis.Extensions.AI.Sources;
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
    private Func<IServiceProvider, Source<ISemdisChatScopeResolver>>? _resolver;
    private Func<string, Range?>? _questionSelector;
    private IChatEligibilityPolicy? _eligibility;
    private IChatRequestFingerprinter? _fingerprinter;
    private IChatAdmissionPolicy? _admission;
    private Func<IServiceProvider, Source<IChatHitVerifier>>? _verifier;
    private IChatSourceProvider? _sourceProvider;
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
        _resolver = _ => new(_ => resolver, Owned: false);
        return this;
    }

    /// <inheritdoc/>
    public ISemdisChatBuilder UseScopeResolver<T>()
        where T : class, ISemdisChatScopeResolver
    {
        _resolver = RegisteredOrActivated<ISemdisChatScopeResolver, T>;
        return this;
    }

    /// <inheritdoc/>
    public ISemdisChatBuilder UseScopeResolver(Func<IServiceProvider, ISemdisChatScopeResolver> factory)
    {
        ArgumentNullException.ThrowIfNull(factory);
        _resolver = _ => new(factory, Owned: false);
        return this;
    }

    /// <inheritdoc/>
    public ISemdisChatBuilder UseScopeResolver(Func<ChatRequestView, CancellationToken, ValueTask<ChatScopeResolution>> resolve)
    {
        ArgumentNullException.ThrowIfNull(resolve);
        _resolver = _ => new(_ => new DelegateScopeResolver(resolve), Owned: false);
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
    public ISemdisChatBuilder UseSourceProvider(IChatSourceProvider provider)
    {
        ArgumentNullException.ThrowIfNull(provider);
        _sourceProvider = provider;
        return this;
    }

    /// <inheritdoc/>
    public ISemdisChatBuilder UseSourceProvider(Func<ChatSourceContext, CancellationToken, ValueTask<IReadOnlyCollection<CachedSource>>> getSources)
    {
        ArgumentNullException.ThrowIfNull(getSources);
        return UseSourceProvider(new DelegateSourceProvider(getSources));
    }

    /// <inheritdoc/>
    public ISemdisChatBuilder UseHitVerifier(IChatHitVerifier verifier)
    {
        ArgumentNullException.ThrowIfNull(verifier);
        _verifier = _ => new(_ => verifier, Owned: false);
        return this;
    }

    /// <inheritdoc/>
    public ISemdisChatBuilder UseHitVerifier<T>()
        where T : class, IChatHitVerifier
    {
        _verifier = RegisteredOrActivated<IChatHitVerifier, T>;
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
        merged._sourceProvider = other._sourceProvider ?? _sourceProvider;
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
            SourceProvider = _sourceProvider,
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
        IServiceScopeFactory? scopes = RootScopes(services);
        Func<IServiceProvider, Source<ISemdisChatScopeResolver>?> find = Finder(_resolver);
        Source<ISemdisChatScopeResolver> source = FindNow(find, services, scopes) ?? throw new InvalidOperationException(
            $"No scope resolver is configured for the Semdis chat middleware of cache '{CacheName}'. Call UseScopeResolver(...) to resolve the tenant, authorization scope and knowledge revision per request, or UseSingleTenantScope(...) for a single-tenant app.");
        return scopes is null && !source.Owned ? source.GetRequired(services) : new PerRequestScopeResolver(find, services, scopes);
    }

    // An application's own provider may wrap the root provider and hide or replace a verifier. A new scope would not know, and could give one that accepts more,
    // so scopes are used only when Microsoft's own provider was given. This package does not reference the assembly of that provider, hence the name.
    private IChatHitVerifier? CreateVerifier(IServiceProvider services)
    {
        IServiceScopeFactory? scopes = string.Equals(services.GetType().Assembly.GetName().Name, ChatConstants.Defaults.ContainerAssembly, StringComparison.Ordinal) ? RootScopes(services) : null;
        Func<IServiceProvider, Source<IChatHitVerifier>?> find = Finder(_verifier);
        if (FindNow(find, services, scopes) is not { } source)
        {
            return null;
        }

        // The container keeps the disposable dependencies of a new instance until its scope ends. Here that is when the application stops, so they would pile up with every hit.
        if (source.Owned && scopes is null && RootScopes(services) is not null)
        {
            throw new InvalidOperationException(
                $"The type given to {nameof(UseHitVerifier)} for cache '{CacheName}' is not registered, so it is created for every check, but the given service provider wraps the root provider and would keep its dependencies until the application stops. Pass an instance to {nameof(UseHitVerifier)}, register the type as a singleton that reads the user inside the check, or build the client with Microsoft's own root provider.");
        }

        return scopes is null && !source.Owned ? source.GetRequired(services) : new PerRequestVerifier(find, services, scopes);
    }

    // For the check when the client is built: whether there is a service at all. With new scopes the choice is made again in the scope of each request,
    // because an application may create its scopes from different containers.
    private static Source<T>? FindNow<T>(Func<IServiceProvider, Source<T>?> find, IServiceProvider services, IServiceScopeFactory? scopes)
        where T : class
    {
        using IServiceScope? scope = scopes?.CreateScope();
        return find(scope?.ServiceProvider ?? services);
    }

    // Says where a provider gets the service from; null when it has none. It keeps what is configured now, so changing the builder later does not change a client.
    private Func<IServiceProvider, Source<T>?> Finder<T>(Func<IServiceProvider, Source<T>>? configured)
        where T : class
    {
        if (configured is not null)
        {
            return configured;
        }

        string cacheName = CacheName;
        return services =>
        {
            // Known but out of reach. Another registration may be less strict, and having none may mean no check at all, so the application has to choose.
            if (services is not IKeyedServiceProvider && ReportsKeyed<T>(services, cacheName))
            {
                throw new InvalidOperationException(
                    $"An {typeof(T).Name} is registered for cache '{cacheName}' as a keyed service, but the given service provider does not implement {nameof(IKeyedServiceProvider)}. Call {nameof(UseScopeResolver)} or {nameof(UseHitVerifier)}, or build the client with a provider that supports keyed services.");
            }

            return Registered<T, T>(services, cacheName) ?? Registered<T, T>(services, key: null);
        };
    }

    private static Source<T> RegisteredOrActivated<T, TImplementation>(IServiceProvider services)
        where T : class
        where TImplementation : class, T =>
        Registered<T, TImplementation>(services, key: null) ?? new(sp => ActivatorUtilities.CreateInstance<TImplementation>(sp), Owned: true);

    // Goes by the registration when the provider reports it. One that gives null then throws: it must not mean "none", nor hand over to something else.
    private static Source<T>? Registered<T, TService>(IServiceProvider services, string? key)
        where T : class
        where TService : class, T
    {
        if (Reports<TService>(services, key))
        {
            return new(sp => Get<TService>(sp, key), Owned: false);
        }

        return Get<TService>(services, key) is { } found ? new(_ => found, Owned: false) : null;
    }

    // A provider that cannot give keyed services does not have one, whatever the container behind it reports.
    private static bool Reports<T>(IServiceProvider services, string? key) =>
        key is null
            ? services.GetService<IServiceProviderIsService>()?.IsService(typeof(T)) == true
            : services is IKeyedServiceProvider && ReportsKeyed<T>(services, key);

    // A wrapper may give only the first of the two services; Microsoft's object behind it implements both.
    internal static bool ReportsKeyed<T>(IServiceProvider services, string key) =>
        (services.GetService<IServiceProviderIsKeyedService>() ?? services.GetService<IServiceProviderIsService>() as IServiceProviderIsKeyedService)?.IsKeyedService(typeof(T), key) == true;

    private static T? Get<T>(IServiceProvider services, string? key)
        where T : class =>
        key is null ? services.GetService<T>() : (services as IKeyedServiceProvider)?.GetKeyedService<T>(key);

    // One instance registered through several routes (adapter and contributor) must contribute once; distinct instances sharing a name still throw in the fingerprinter.
    private static IEnumerable<T> Distinct<T>(IEnumerable<T> items)
        where T : class => items.Distinct((IEqualityComparer<T>)ReferenceEqualityComparer.Instance);

    // Tolerant of minimal service providers (the empty one a ChatClientBuilder uses without dependency injection).
    private static IEnumerable<T> All<T>(IServiceProvider? services) => services?.GetService(typeof(IEnumerable<T>)) as IEnumerable<T> ?? [];

    private sealed class DelegateScopeResolver(Func<ChatRequestView, CancellationToken, ValueTask<ChatScopeResolution>> resolve) : ISemdisChatScopeResolver
    {
        public ValueTask<ChatScopeResolution> ResolveAsync(ChatRequestView request, CancellationToken cancellationToken) => resolve(request, cancellationToken);
    }

    private sealed class DelegateSourceProvider(Func<ChatSourceContext, CancellationToken, ValueTask<IReadOnlyCollection<CachedSource>>> getSources) : IChatSourceProvider
    {
        public ValueTask<IReadOnlyCollection<CachedSource>> GetSourcesAsync(ChatSourceContext context, CancellationToken cancellationToken) => getSources(context, cancellationToken);
    }

    private sealed class PerRequestScopeResolver(Func<IServiceProvider, Source<ISemdisChatScopeResolver>?> find, IServiceProvider services, IServiceScopeFactory? scopes) : ISemdisChatScopeResolver
    {
        public ValueTask<ChatScopeResolution> ResolveAsync(ChatRequestView request, CancellationToken cancellationToken) =>
            UseOnceAsync(find, services, scopes, resolver => resolver.ResolveAsync(request, cancellationToken));
    }

    // Fails closed like any verifier: a verifier that cannot be created throws, and the hit is not served.
    private sealed class PerRequestVerifier(Func<IServiceProvider, Source<IChatHitVerifier>?> find, IServiceProvider services, IServiceScopeFactory? scopes) : IChatHitVerifier
    {
        public ValueTask<ChatHitVerdict> VerifyAsync(ChatHitCandidate candidate, CancellationToken cancellationToken) =>
            UseOnceAsync(find, services, scopes, verifier => verifier.VerifyAsync(candidate, cancellationToken));
    }

    private static async ValueTask<TResult> UseOnceAsync<T, TResult>(Func<IServiceProvider, Source<T>?> find, IServiceProvider services, IServiceScopeFactory? scopes, Func<T, ValueTask<TResult>> use)
        where T : class
    {
        if (scopes is null)
        {
            return await UseAsync(find, services, use).ConfigureAwait(false);
        }

        AsyncServiceScope scope = scopes.CreateAsyncScope();
        await using (scope.ConfigureAwait(false))
        {
            return await UseAsync(find, scope.ServiceProvider, use).ConfigureAwait(false);
        }
    }

    private static async ValueTask<TResult> UseAsync<T, TResult>(Func<IServiceProvider, Source<T>?> find, IServiceProvider services, Func<T, ValueTask<TResult>> use)
        where T : class
    {
        Source<T> source = find(services) ?? throw new InvalidOperationException($"The service scope of this request has no {typeof(T).Name}.");
        T service = source.GetRequired(services);
        try
        {
            return await use(service).ConfigureAwait(false);
        }
        finally
        {
            if (source.Owned && service is IAsyncDisposable asynchronous)
            {
                await asynchronous.DisposeAsync().ConfigureAwait(false);
            }
            else if (source.Owned)
            {
                (service as IDisposable)?.Dispose();
            }
        }
    }

    // Where a service comes from. An owned instance is created here and not by the container, so nobody else releases it: it is created and released for each use.
    private sealed record Source<T>(Func<IServiceProvider, T?> Create, bool Owned)
        where T : class
    {
        public T GetRequired(IServiceProvider services) => Create(services) ?? throw new InvalidOperationException($"The registration or factory of {typeof(T).Name} returned null.");
    }

    private sealed class EmptyServices : IServiceProvider
    {
        public static EmptyServices Instance { get; } = new();

        public object? GetService(Type serviceType) => null;
    }
}
