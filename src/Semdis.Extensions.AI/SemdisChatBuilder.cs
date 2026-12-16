using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Semdis;

/// <summary>
/// Configures the chat middleware of one cache. Resolution order for every part: an explicit call here, then a service registered in dependency injection, then the built-in default
/// (except the scope resolver, which has no default: tenant isolation is never guessed).
/// </summary>
public sealed class SemdisChatBuilder
{
    private readonly List<Action<SemdisChatOptions>> _optionsActions = [];
    private readonly List<IChatBypassRule> _rules = [];
    private readonly List<IChatProviderAdapter> _adapters = [];
    private readonly List<IFingerprintContributor> _contributors = [];
    private readonly List<ISemdisChatObserver> _observers = [];
    private Func<IServiceProvider, ISemdisChatScopeResolver>? _resolver;
    private IChatEligibilityPolicy? _eligibility;
    private IChatRequestFingerprinter? _fingerprinter;
    private IChatAdmissionPolicy? _admission;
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

    /// <summary>Adjusts the options after configuration binding, on every reload.</summary>
    /// <param name="configure">The adjustment.</param>
    /// <returns>This builder.</returns>
    public SemdisChatBuilder Configure(Action<SemdisChatOptions> configure)
    {
        ArgumentNullException.ThrowIfNull(configure);
        _optionsActions.Add(configure);
        return this;
    }

    /// <summary>Uses a scope resolver instance. It is called per request, never at registration.</summary>
    /// <param name="resolver">The resolver.</param>
    /// <returns>This builder.</returns>
    public SemdisChatBuilder UseScopeResolver(ISemdisChatScopeResolver resolver)
    {
        ArgumentNullException.ThrowIfNull(resolver);
        _resolver = _ => resolver;
        return this;
    }

    /// <summary>Uses a scope resolver created by dependency injection (or activated) when the pipeline is built.</summary>
    /// <typeparam name="T">The resolver type.</typeparam>
    /// <returns>This builder.</returns>
    public SemdisChatBuilder UseScopeResolver<T>()
        where T : class, ISemdisChatScopeResolver
    {
        _resolver = sp => ActivatorUtilities.GetServiceOrCreateInstance<T>(sp);
        return this;
    }

    /// <summary>Uses a scope resolver created from the service provider when the pipeline is built.</summary>
    /// <param name="factory">The factory.</param>
    /// <returns>This builder.</returns>
    public SemdisChatBuilder UseScopeResolver(Func<IServiceProvider, ISemdisChatScopeResolver> factory)
    {
        ArgumentNullException.ThrowIfNull(factory);
        _resolver = factory;
        return this;
    }

    /// <summary>Uses a delegate as the scope resolver.</summary>
    /// <param name="resolve">The delegate, called per request.</param>
    /// <returns>This builder.</returns>
    public SemdisChatBuilder UseScopeResolver(Func<ChatRequestView, CancellationToken, ValueTask<ChatScopeResolution>> resolve)
    {
        ArgumentNullException.ThrowIfNull(resolve);
        _resolver = _ => new DelegateScopeResolver(resolve);
        return this;
    }

    /// <summary>Opts a single-tenant application in to one fixed scope.</summary>
    /// <param name="authorizationScope">The authorization boundary.</param>
    /// <param name="knowledgeRevision">The knowledge revision.</param>
    /// <param name="tenantId">The tenant.</param>
    /// <returns>This builder.</returns>
    public SemdisChatBuilder UseSingleTenantScope(string authorizationScope, string knowledgeRevision, string tenantId = "default") =>
        UseScopeResolver(new SingleTenantScopeResolver(authorizationScope, knowledgeRevision, tenantId));

    /// <summary>Adds a bypass rule that runs after the built-in rules and can only add bypasses.</summary>
    /// <param name="rule">The rule.</param>
    /// <returns>This builder.</returns>
    public SemdisChatBuilder AddBypassRule(IChatBypassRule rule)
    {
        ArgumentNullException.ThrowIfNull(rule);
        _rules.Add(rule);
        return this;
    }

    /// <summary>Replaces the whole eligibility policy, including the built-in safety rules. Advanced and unsafe: tenant and tool isolation are then your responsibility.</summary>
    /// <param name="policy">The policy.</param>
    /// <returns>This builder.</returns>
    public SemdisChatBuilder ReplaceEligibilityPolicy(IChatEligibilityPolicy policy)
    {
        ArgumentNullException.ThrowIfNull(policy);
        _eligibility = policy;
        return this;
    }

    /// <summary>Adds a trusted provider adapter.</summary>
    /// <param name="adapter">The adapter.</param>
    /// <returns>This builder.</returns>
    public SemdisChatBuilder AddProviderAdapter(IChatProviderAdapter adapter)
    {
        ArgumentNullException.ThrowIfNull(adapter);
        _adapters.Add(adapter);
        return this;
    }

    /// <summary>Replaces the request fingerprinter.</summary>
    /// <param name="fingerprinter">The fingerprinter.</param>
    /// <returns>This builder.</returns>
    public SemdisChatBuilder UseFingerprinter(IChatRequestFingerprinter fingerprinter)
    {
        ArgumentNullException.ThrowIfNull(fingerprinter);
        _fingerprinter = fingerprinter;
        return this;
    }

    /// <summary>Adds a fingerprint contributor to the default fingerprinter.</summary>
    /// <param name="contributor">The contributor.</param>
    /// <returns>This builder.</returns>
    public SemdisChatBuilder AddFingerprintContributor(IFingerprintContributor contributor)
    {
        ArgumentNullException.ThrowIfNull(contributor);
        _contributors.Add(contributor);
        return this;
    }

    /// <summary>Replaces the admission policy.</summary>
    /// <param name="policy">The policy.</param>
    /// <returns>This builder.</returns>
    public SemdisChatBuilder UseAdmissionPolicy(IChatAdmissionPolicy policy)
    {
        ArgumentNullException.ThrowIfNull(policy);
        _admission = policy;
        return this;
    }

    /// <summary>Adds an outcome observer, in addition to those registered in dependency injection.</summary>
    /// <param name="observer">The observer.</param>
    /// <returns>This builder.</returns>
    public SemdisChatBuilder AddObserver(ISemdisChatObserver observer)
    {
        ArgumentNullException.ThrowIfNull(observer);
        _observers.Add(observer);
        return this;
    }

    /// <summary>Uses a time provider for deadlines and durations. Defaults to the one in dependency injection, else the system clock.</summary>
    /// <param name="timeProvider">The time provider.</param>
    /// <returns>This builder.</returns>
    public SemdisChatBuilder UseTimeProvider(TimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(timeProvider);
        _timeProvider = timeProvider;
        return this;
    }

    internal IReadOnlyList<Action<SemdisChatOptions>> OptionsActions => _optionsActions;

    /// <summary>Layers a later builder over this one: single-valued parts of <paramref name="later"/> win, lists are appended.</summary>
    internal SemdisChatBuilder Merge(SemdisChatBuilder later)
    {
        var merged = new SemdisChatBuilder(CacheName) { OptionsName = later.OptionsName };
        merged._optionsActions.AddRange(_optionsActions);
        merged._optionsActions.AddRange(later._optionsActions);
        merged._rules.AddRange(_rules);
        merged._rules.AddRange(later._rules);
        merged._adapters.AddRange(_adapters);
        merged._adapters.AddRange(later._adapters);
        merged._contributors.AddRange(_contributors);
        merged._contributors.AddRange(later._contributors);
        merged._observers.AddRange(_observers);
        merged._observers.AddRange(later._observers);
        merged._resolver = later._resolver ?? _resolver;
        merged._eligibility = later._eligibility ?? _eligibility;
        merged._fingerprinter = later._fingerprinter ?? _fingerprinter;
        merged._admission = later._admission ?? _admission;
        merged._timeProvider = later._timeProvider ?? _timeProvider;
        return merged;
    }

    internal SemdisChatDependencies Build(IServiceProvider? services, IOptionsMonitor<SemdisChatOptions>? monitor, IReadOnlyList<Action<SemdisChatOptions>> localOptionsActions)
    {
        ISemdisChatScopeResolver resolver = _resolver?.Invoke(services ?? EmptyServices.Instance)
            ?? (services as IKeyedServiceProvider)?.GetKeyedService<ISemdisChatScopeResolver>(CacheName)
            ?? services?.GetService<ISemdisChatScopeResolver>()
            ?? throw new InvalidOperationException(
                $"No scope resolver is configured for the Semdis chat middleware of cache '{CacheName}'. Call UseScopeResolver(...) to resolve the tenant, authorization scope and knowledge revision per request, or UseSingleTenantScope(...) for a single-tenant app.");

        IChatProviderAdapter[] adapters = [.. Distinct([.. _adapters, .. All<IChatProviderAdapter>(services)])];
        IChatBypassRule[] rules = [.. All<IChatBypassRule>(services), .. _rules];
        IFingerprintContributor[] contributors = [.. Distinct<IFingerprintContributor>([.. _contributors, .. All<IFingerprintContributor>(services), .. adapters])];
        ISemdisChatObserver[] observers = [.. All<ISemdisChatObserver>(services), .. _observers];

        IOptionsMonitor<SemdisChatOptions> effective = new LayeredOptionsMonitor(monitor, OptionsName, localOptionsActions);
        return new SemdisChatDependencies
        {
            Options = effective,
            OptionsName = OptionsName,
            ScopeResolver = resolver,
            Eligibility = _eligibility ?? services?.GetService<IChatEligibilityPolicy>() ?? new DefaultChatEligibilityPolicy(rules, adapters),
            Fingerprinter = _fingerprinter ?? services?.GetService<IChatRequestFingerprinter>() ?? new Sha256ChatRequestFingerprinter(contributors),
            Admission = _admission ?? services?.GetService<IChatAdmissionPolicy>() ?? DefaultChatAdmissionPolicy.Instance,
            Observers = observers,
            LoggerFactory = services?.GetService<Microsoft.Extensions.Logging.ILoggerFactory>(),
            TimeProvider = _timeProvider ?? services?.GetService<TimeProvider>() ?? TimeProvider.System,
        };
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

    private sealed class EmptyServices : IServiceProvider
    {
        public static EmptyServices Instance { get; } = new();

        public object? GetService(Type serviceType) => null;
    }
}
