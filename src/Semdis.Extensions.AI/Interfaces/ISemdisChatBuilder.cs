using Microsoft.Extensions.Options;
using Semdis.Abstractions.Results;
using Semdis.Extensions.AI.Constants;
using Semdis.Extensions.AI.Eligibility;
using Semdis.Extensions.AI.Options;
using Semdis.Extensions.AI.Scoping;
using Semdis.Extensions.AI.Sources;

namespace Semdis.Extensions.AI.Interfaces;

/// <summary>Configures the chat middleware of one cache. Resolution order for every part: an explicit call here, then a service registered in dependency injection, then the built-in default (except the scope resolver, which has no default: tenant isolation is never guessed).</summary>
public interface ISemdisChatBuilder
{
    /// <summary>Gets the cache name.</summary>
    string CacheName { get; }

    /// <summary>Gets or sets the name of the options instance. Defaults to the cache name.</summary>
    string OptionsName { get; set; }

    /// <summary>Adjusts the options after configuration binding, on every reload.</summary>
    /// <param name="configure">The adjustment.</param>
    /// <returns>This builder.</returns>
    ISemdisChatBuilder Configure(Action<SemdisChatOptions> configure);

    /// <summary>Uses a scope resolver instance. It is called per request, never at registration.</summary>
    /// <param name="resolver">The resolver.</param>
    /// <returns>This builder.</returns>
    ISemdisChatBuilder UseScopeResolver(ISemdisChatScopeResolver resolver);

    /// <summary>Uses a scope resolver created by dependency injection (or activated). A client built from the root provider creates it again for each request, in a new service scope: register it as a singleton if it keeps state.</summary>
    /// <typeparam name="T">The resolver type.</typeparam>
    /// <returns>This builder.</returns>
    ISemdisChatBuilder UseScopeResolver<T>()
        where T : class, ISemdisChatScopeResolver;

    /// <summary>Uses a scope resolver created from the service provider. For a client built from the root provider the factory runs for each request, with a new service scope.</summary>
    /// <param name="factory">The factory.</param>
    /// <returns>This builder.</returns>
    ISemdisChatBuilder UseScopeResolver(Func<IServiceProvider, ISemdisChatScopeResolver> factory);

    /// <summary>Uses a delegate as the scope resolver.</summary>
    /// <param name="resolve">The delegate, called per request.</param>
    /// <returns>This builder.</returns>
    ISemdisChatBuilder UseScopeResolver(Func<ChatRequestView, CancellationToken, ValueTask<ChatScopeResolution>> resolve);

    /// <summary>Opts a single-tenant application in to one fixed scope.</summary>
    /// <param name="authorizationScope">The authorization boundary.</param>
    /// <param name="knowledgeRevision">The knowledge revision.</param>
    /// <param name="tenantId">The tenant.</param>
    /// <returns>This builder.</returns>
    ISemdisChatBuilder UseSingleTenantScope(string authorizationScope, string knowledgeRevision, string tenantId = ChatConstants.Defaults.TenantId);

    /// <summary>Adds a bypass rule that runs after the built-in rules and can only add bypasses.</summary>
    /// <param name="rule">The rule.</param>
    /// <returns>This builder.</returns>
    ISemdisChatBuilder AddBypassRule(IChatBypassRule rule);

    /// <summary>Replaces the whole eligibility policy, including the built-in safety rules. Advanced and unsafe: tenant and tool isolation are then your responsibility.</summary>
    /// <param name="policy">The policy.</param>
    /// <returns>This builder.</returns>
    ISemdisChatBuilder ReplaceEligibilityPolicy(IChatEligibilityPolicy policy);

    /// <summary>
    /// Tells the middleware which part of the user message is the question, for an application that puts retrieved context or other text into the same message.
    /// Only that part is matched. All text before and after it separates entries like the rest of the request does, so an answer is never served for another context.
    /// By default the whole text is the question, and shared text makes different questions look alike.
    /// </summary>
    /// <remarks>
    /// The function gets the text of the last user message and returns where the question is. <see cref="Range.All"/> means all of it; <see langword="null"/> means
    /// it cannot tell, and the request bypasses the cache as <c>question_not_selected</c>. A function that throws or returns a range outside the text bypasses as <c>eligibility_error</c>.
    /// A bypass rule that applies anyway, such as <c>multi_turn</c>, is reported first. Return <see langword="null"/> when the marker you look for occurs more than once: text from a user or a document may contain it.
    /// It runs on the caller's thread for every request, so it must be fast and safe to call from many threads. The provider always gets the whole message.
    /// </remarks>
    /// <param name="selector">The function.</param>
    /// <returns>This builder.</returns>
    ISemdisChatBuilder UseQuestionSelector(Func<string, Range?> selector);

    /// <summary>Adds a trusted provider adapter.</summary>
    /// <param name="adapter">The adapter.</param>
    /// <returns>This builder.</returns>
    ISemdisChatBuilder AddProviderAdapter(IChatProviderAdapter adapter);

    /// <summary>Replaces the request fingerprinter.</summary>
    /// <param name="fingerprinter">The fingerprinter.</param>
    /// <returns>This builder.</returns>
    ISemdisChatBuilder UseFingerprinter(IChatRequestFingerprinter fingerprinter);

    /// <summary>Adds a fingerprint contributor to the default fingerprinter.</summary>
    /// <param name="contributor">The contributor.</param>
    /// <returns>This builder.</returns>
    ISemdisChatBuilder AddFingerprintContributor(IFingerprintContributor contributor);

    /// <summary>Replaces the admission policy.</summary>
    /// <param name="policy">The policy.</param>
    /// <returns>This builder.</returns>
    ISemdisChatBuilder UseAdmissionPolicy(IChatAdmissionPolicy policy);

    /// <summary>
    /// Adds the documents that the application itself put into the prompt to each answer before it is cached. It needs a cache that saves sources (<c>Sources:Save</c>);
    /// otherwise it is not called.
    /// </summary>
    /// <remarks>
    /// One instance serves every request, so it must not keep anything of a single one. It runs in the async flow in which the request started, as the scope resolver does: read request state in the call, for example from an
    /// <see cref="AsyncLocal{T}"/> or <c>IHttpContextAccessor</c>. It is an explicit choice and is never taken from dependency injection, where a scoped service would keep
    /// the first user it was created for. It shares <see cref="SemdisChatTimeouts.Admission"/> with the write; raise that if it does I/O.
    /// </remarks>
    /// <param name="provider">The provider.</param>
    /// <returns>This builder.</returns>
    ISemdisChatBuilder UseSourceProvider(IChatSourceProvider provider);

    /// <summary>Uses a delegate as the source provider. See <see cref="UseSourceProvider(IChatSourceProvider)"/>.</summary>
    /// <param name="getSources">The delegate, called for each answer that is about to be cached.</param>
    /// <returns>This builder.</returns>
    ISemdisChatBuilder UseSourceProvider(Func<ChatSourceContext, CancellationToken, ValueTask<IReadOnlyCollection<CachedSource>>> getSources);

    /// <summary>Uses a hit verifier instance: a last check on every hit before it is served in serve mode. By default there is none.</summary>
    /// <param name="verifier">The verifier.</param>
    /// <returns>This builder.</returns>
    ISemdisChatBuilder UseHitVerifier(IChatHitVerifier verifier);

    /// <summary>
    /// Uses a hit verifier created by dependency injection (or activated). A client built from the root provider takes it from a new service scope for every check,
    /// so it may read the current user when it is created. Register it as a singleton if it is slow to create or shares state between requests; it must then read the user inside the check.
    /// A type that is not registered is created for each check and disposed after it; building the client fails when the service provider wraps the root provider,
    /// which would keep the dependencies of every instance.
    /// </summary>
    /// <typeparam name="T">The verifier type.</typeparam>
    /// <returns>This builder.</returns>
    ISemdisChatBuilder UseHitVerifier<T>()
        where T : class, IChatHitVerifier;

    /// <summary>Adds an outcome observer, in addition to those registered in dependency injection.</summary>
    /// <param name="observer">The observer.</param>
    /// <returns>This builder.</returns>
    ISemdisChatBuilder AddObserver(ISemdisChatObserver observer);

    /// <summary>Uses a time provider for deadlines and durations. Defaults to the one in dependency injection, else the system clock.</summary>
    /// <param name="timeProvider">The time provider.</param>
    /// <returns>This builder.</returns>
    ISemdisChatBuilder UseTimeProvider(TimeProvider timeProvider);

    /// <summary>Gets the option adjustments recorded by <see cref="Configure"/>, in call order.</summary>
    IReadOnlyList<Action<SemdisChatOptions>> OptionsActions { get; }

    /// <summary>Layers a later builder over this one: single-valued parts of <paramref name="later"/> win, lists are appended.</summary>
    /// <param name="later">The later builder. Only builders created by <see cref="Semdis.Extensions.AI.SemdisChatBuilder"/> can be merged.</param>
    /// <returns>A new merged builder.</returns>
    ISemdisChatBuilder Merge(ISemdisChatBuilder later);

    /// <summary>Resolves every part (explicit, then dependency injection, then default) into the dependencies of a chat client.</summary>
    /// <param name="services">The service provider, or <see langword="null"/> without dependency injection.</param>
    /// <param name="monitor">The options monitor of <c>AddSemdisChat</c>, or <see langword="null"/>.</param>
    /// <param name="localOptionsActions">Option adjustments layered on top of the monitor.</param>
    /// <returns>The dependencies.</returns>
    SemdisChatDependencies Build(IServiceProvider? services, IOptionsMonitor<SemdisChatOptions>? monitor, IReadOnlyList<Action<SemdisChatOptions>> localOptionsActions);
}
