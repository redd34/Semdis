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
    private Func<IServiceProvider, Created<ISemdisChatScopeResolver>>? _resolver;
    private Func<string, Range?>? _questionSelector;
    private IChatEligibilityPolicy? _eligibility;
    private IChatRequestFingerprinter? _fingerprinter;
    private IChatAdmissionPolicy? _admission;
    private Func<IServiceProvider, Created<IChatHitVerifier>>? _verifier;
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
        _resolver = _ => new(resolver, Owned: false);
        return this;
    }

    /// <inheritdoc/>
    public ISemdisChatBuilder UseScopeResolver<T>()
        where T : class, ISemdisChatScopeResolver
    {
        _resolver = GetOrCreate<ISemdisChatScopeResolver, T>;
        return this;
    }

    /// <inheritdoc/>
    public ISemdisChatBuilder UseScopeResolver(Func<IServiceProvider, ISemdisChatScopeResolver> factory)
    {
        ArgumentNullException.ThrowIfNull(factory);
        _resolver = sp => new(factory(sp), Owned: false);
        return this;
    }

    /// <inheritdoc/>
    public ISemdisChatBuilder UseScopeResolver(Func<ChatRequestView, CancellationToken, ValueTask<ChatScopeResolution>> resolve)
    {
        ArgumentNullException.ThrowIfNull(resolve);
        _resolver = _ => new(new DelegateScopeResolver(resolve), Owned: false);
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
        _verifier = _ => new(verifier, Owned: false);
        return this;
    }

    /// <inheritdoc/>
    public ISemdisChatBuilder UseHitVerifier<T>()
        where T : class, IChatHitVerifier
    {
        _verifier = GetOrCreate<IChatHitVerifier, T>;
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
        Func<IServiceProvider, Created<ISemdisChatScopeResolver>> create = Route(_resolver, services) ?? throw new InvalidOperationException(
            $"No scope resolver is configured for the Semdis chat middleware of cache '{CacheName}'. Call UseScopeResolver(...) to resolve the tenant, authorization scope and knowledge revision per request, or UseSingleTenantScope(...) for a single-tenant app.");
        return RootScopes(services) is { } scopes ? new PerRequestScopeResolver(scopes, create) : create(services).Service;
    }

    private IChatHitVerifier? CreateVerifier(IServiceProvider services)
    {
        if (Route(_verifier, services) is not { } create)
        {
            return null;
        }

        return RootScopes(services) is { } scopes ? new PerRequestVerifier(scopes, create) : create(services).Service;
    }

    // Decides once, when the client is built, where the service comes from; null when there is none. It looks at the registration and creates nothing, so a registration
    // that gives null later throws: it must not mean "no verifier", nor hand over to another registration.
    private Func<IServiceProvider, Created<T>>? Route<T>(Func<IServiceProvider, Created<T>>? configured, IServiceProvider services)
        where T : class
    {
        if (configured is not null)
        {
            return sp => configured(sp) is { Service: not null } created ? created : throw new InvalidOperationException($"The factory of {typeof(T).Name} for cache '{CacheName}' returned null.");
        }

        // A container that cannot tell what is registered is asked for the service itself.
        if (services.GetService<IServiceProviderIsKeyedService>()?.IsKeyedService(typeof(T), CacheName) ?? (services as IKeyedServiceProvider)?.GetKeyedService<T>(CacheName) is not null)
        {
            return sp => new(sp.GetRequiredKeyedService<T>(CacheName), Owned: false);
        }

        return services.GetService<IServiceProviderIsService>()?.IsService(typeof(T)) ?? services.GetService<T>() is not null
            ? sp => new(sp.GetRequiredService<T>(), Owned: false)
            : null;
    }

    private static Created<T> GetOrCreate<T, TImplementation>(IServiceProvider services)
        where T : class
        where TImplementation : class, T =>
        services.GetService<TImplementation>() is { } registered ? new(registered, Owned: false) : new(ActivatorUtilities.CreateInstance<TImplementation>(services), Owned: true);

    private static async ValueTask<TResult> UseOnceAsync<T, TResult>(IServiceScopeFactory scopes, Func<IServiceProvider, Created<T>> create, Func<T, ValueTask<TResult>> use)
        where T : class
    {
        AsyncServiceScope scope = scopes.CreateAsyncScope();
        await using (scope.ConfigureAwait(false))
        {
            Created<T> created = create(scope.ServiceProvider);
            await using (created.ConfigureAwait(false))
            {
                return await use(created.Service).ConfigureAwait(false);
            }
        }
    }

    // One instance registered through several routes (adapter and contributor) must contribute once; distinct instances sharing a name still throw in the fingerprinter.
    private static IEnumerable<T> Distinct<T>(IEnumerable<T> items)
        where T : class => items.Distinct((IEqualityComparer<T>)ReferenceEqualityComparer.Instance);

    // Tolerant of minimal service providers (the empty one a ChatClientBuilder uses without dependency injection).
    private static IEnumerable<T> All<T>(IServiceProvider? services) => services?.GetService(typeof(IEnumerable<T>)) as IEnumerable<T> ?? [];

    private sealed class DelegateScopeResolver(Func<ChatRequestView, CancellationToken, ValueTask<ChatScopeResolution>> resolve) : ISemdisChatScopeResolver
    {
        public ValueTask<ChatScopeResolution> ResolveAsync(ChatRequestView request, CancellationToken cancellationToken) => resolve(request, cancellationToken);
    }

    private sealed class PerRequestScopeResolver(IServiceScopeFactory scopes, Func<IServiceProvider, Created<ISemdisChatScopeResolver>> create) : ISemdisChatScopeResolver
    {
        public ValueTask<ChatScopeResolution> ResolveAsync(ChatRequestView request, CancellationToken cancellationToken) =>
            UseOnceAsync(scopes, create, resolver => resolver.ResolveAsync(request, cancellationToken));
    }

    // Fails closed like any verifier: a verifier that cannot be created throws, and the hit is not served.
    private sealed class PerRequestVerifier(IServiceScopeFactory scopes, Func<IServiceProvider, Created<IChatHitVerifier>> create) : IChatHitVerifier
    {
        public ValueTask<ChatHitVerdict> VerifyAsync(ChatHitCandidate candidate, CancellationToken cancellationToken) =>
            UseOnceAsync(scopes, create, verifier => verifier.VerifyAsync(candidate, cancellationToken));
    }

    // An owned instance was created here and not by the container, so nobody else releases it.
    private readonly record struct Created<T>(T Service, bool Owned) : IAsyncDisposable
        where T : class
    {
        public ValueTask DisposeAsync()
        {
            if (Owned && Service is IAsyncDisposable asynchronous)
            {
                return asynchronous.DisposeAsync();
            }

            if (Owned)
            {
                (Service as IDisposable)?.Dispose();
            }

            return ValueTask.CompletedTask;
        }
    }

    private sealed class EmptyServices : IServiceProvider
    {
        public static EmptyServices Instance { get; } = new();

        public object? GetService(Type serviceType) => null;
    }
}
