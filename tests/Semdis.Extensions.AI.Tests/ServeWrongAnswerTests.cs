using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Semdis.Extensions.AI.Verification;

namespace Semdis.Extensions.AI.Tests;

/// <summary>Ways a cached answer could reach a request it does not belong to. Each one was reproduced before it was fixed.</summary>
public sealed class ServeWrongAnswerTests
{
    private const string Question = "What is the capital of France?";

    private static readonly AsyncLocal<string?> s_currentTenant = new();

    // ---------------------------------------------------------------- Stateful conversations

    // Serving such an answer drops the id, so the caller's next turn reaches the provider without its history.
    [Fact]
    public async Task Response_with_a_conversation_id_is_never_stored()
    {
        using var rig = Rig.Serve();
        rig.Inner.Respond = n => new ChatResponse(new ChatMessage(ChatRole.Assistant, "Paris")) { FinishReason = ChatFinishReason.Stop, ConversationId = "resp_" + n };

        await rig.SendAsync(Question);
        ChatResponse second = await rig.SendAsync(Question);

        Assert.Equal(2, rig.Inner.Calls);
        Assert.Equal("resp_2", second.ConversationId);
        Assert.All(rig.Observer.Outcomes, o => Assert.Equal((ChatAdmissionResult.RejectedByPolicy, "conversation_id"), (o.Admission, o.AdmissionCode)));
    }

    [Fact]
    public async Task Stream_with_a_conversation_id_is_never_stored()
    {
        using var rig = Rig.Serve();
        rig.Inner.Updates = n => [new ChatResponseUpdate(ChatRole.Assistant, "Paris") { ConversationId = "resp_" + n }, new ChatResponseUpdate { FinishReason = ChatFinishReason.Stop }];

        await rig.StreamAsync(Question);
        await rig.StreamAsync(Question);

        Assert.Equal(2, rig.Inner.Calls);
        Assert.All(rig.Observer.Outcomes, o => Assert.Equal("conversation_id", o.AdmissionCode));
    }

    // ---------------------------------------------------------------- Citations

    [Fact]
    public async Task Response_with_citations_is_never_stored()
    {
        using var rig = Rig.Serve();
        rig.Inner.Respond = _ => new ChatResponse(new ChatMessage(ChatRole.Assistant, [Cited()])) { FinishReason = ChatFinishReason.Stop };

        await rig.SendAsync(Question);
        await rig.SendAsync(Question);

        Assert.Equal(2, rig.Inner.Calls);
        Assert.All(rig.Observer.Outcomes, o => Assert.Equal("non_text", o.AdmissionCode));
    }

    [Fact]
    public async Task Stream_with_citations_is_never_stored()
    {
        using var rig = Rig.Serve();
        rig.Inner.Updates = _ => [new ChatResponseUpdate(ChatRole.Assistant, [Cited()]) { FinishReason = ChatFinishReason.Stop }];

        await rig.StreamAsync(Question);
        await rig.StreamAsync(Question);

        Assert.Equal(2, rig.Inner.Calls);
        Assert.All(rig.Observer.Outcomes, o => Assert.Equal("non_text", o.AdmissionCode));
    }

    // An application can put a list of documents without an answer into the cache of its chat. It is not an empty answer.
    [Fact]
    public async Task List_of_sources_without_an_answer_is_never_served()
    {
        using var rig = Rig.Serve(cache: o => o.Sources.Save = SemdisSourceContent.Ids);
        CacheScope? scope = null;
        rig.Store.OnFindExact = seen => scope = seen;
        await rig.SendAsync(Question);
        float[] vector = new float[scope!.EmbeddingDimensions];
        vector[0] = 1f;
        await rig.Store.Inner.StoreAsync(scope, Question, new CachedResponse([new CachedSource("a")]), vector, cancellationToken: TestContext.Current.CancellationToken);

        ChatResponse response = await rig.SendAsync(Question);

        Assert.NotEmpty(response.Text);
        Assert.Equal(2, rig.Inner.Calls);
        Assert.Equal("no_answer", rig.Observer.Outcomes[1].RejectionCode);
    }

    // ---------------------------------------------------------------- Tools

    [Fact]
    public async Task Tool_that_is_not_a_function_bypasses_the_cache_even_when_tools_are_allowed()
    {
        using var rig = Rig.Serve(o => o.Bypass.Tools = false);

        await rig.SendAsync(Question, WithTool(new HostedWebSearchTool()));
        await rig.SendAsync(Question, WithTool(new HostedWebSearchTool()));

        Assert.Equal(2, rig.Inner.Calls);
        Assert.All(rig.Observer.Outcomes, o => Assert.Equal(BypassReason.FingerprintUnavailable, o.BypassReason));
    }

    [Fact]
    public async Task Function_tool_still_hits_when_tools_are_allowed()
    {
        using var rig = Rig.Serve(o => o.Bypass.Tools = false);
        AIFunction tool = AIFunctionFactory.Create(() => 1, "count");

        await rig.SendAsync(Question, WithTool(tool));
        await rig.SendAsync(Question, WithTool(tool));

        Assert.Equal(1, rig.Inner.Calls);
    }

    // ---------------------------------------------------------------- Long questions

    // A pasted context dominates the vector, so two different questions about the same text look alike.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Long_question_is_served_only_on_an_exact_match(bool opaque)
    {
        using var rig = Rig.Create(o => o.Mode = SemdisChatMode.Serve, opaque: opaque);
        string context = string.Join(' ', Enumerable.Repeat("refunds are paid within thirty days", 20));

        await rig.SendAsync(context + " who pays");
        ChatResponse other = await rig.SendAsync(context + " how soon");
        ChatResponse same = await rig.SendAsync(context + " how soon");

        Assert.Equal("answer 2", other.Text);
        Assert.Equal("answer 2", same.Text);
        Assert.Equal([ChatOutcomeKind.WouldMiss, ChatOutcomeKind.WouldMiss, ChatOutcomeKind.ServedExact], rig.Observer.Outcomes.Select(o => o.Kind));
    }

    [Theory]
    [InlineData(29, 2)]
    [InlineData(30, 1)]
    public async Task Semantic_length_limit_applies_to_the_question_and_to_the_stored_one(int limit, int calls)
    {
        using var rig = Rig.Serve(o => o.MaxSemanticQuestionChars = limit);

        await rig.SendAsync("what is the capital of france?"); // 30 characters
        await rig.SendAsync("what is the capital of france"); // 29 characters

        Assert.Equal(calls, rig.Inner.Calls);
    }

    // ---------------------------------------------------------------- Resolver lifetime

    [Theory]
    [InlineData(ServiceLifetime.Scoped)]
    [InlineData(ServiceLifetime.Transient)]
    public async Task Resolver_that_reads_the_tenant_when_constructed_never_serves_another_tenant(ServiceLifetime lifetime)
    {
        var inner = new CountingChatClient();
        ServiceCollection services = Services();
        ((ICollection<ServiceDescriptor>)services).Add(new ServiceDescriptor(typeof(ISemdisChatScopeResolver), _ => new ConstructedForTenant(), lifetime));
        await using ServiceProvider provider = services.BuildServiceProvider(validateScopes: false);
        s_currentTenant.Value = "alice-corp"; // the client is built while Alice's request is running
        using IChatClient client = new ChatClientBuilder(inner).UseSemdis("faq").Build(provider);

        await AssertTenantsAreIsolated(client, inner);
    }

    [Fact]
    public async Task Resolver_type_with_a_scoped_dependency_never_serves_another_tenant()
    {
        var inner = new CountingChatClient();
        ServiceCollection services = Services();
        services.AddScoped<TenantContext>();
        services.AddSemdisChat("faq", configure: chat => chat.UseScopeResolver<TenantContextResolver>());
        await using ServiceProvider provider = services.BuildServiceProvider(validateScopes: true);
        using IChatClient client = new ChatClientBuilder(inner).UseSemdis("faq").Build(provider);

        await AssertTenantsAreIsolated(client, inner);
    }

    // The registration most applications use: a singleton client, resolved while the first request runs.
    [Fact]
    public async Task Singleton_from_AddChatClient_never_serves_another_tenant()
    {
        var inner = new CountingChatClient();
        ServiceCollection services = Services();
        services.AddScoped<ISemdisChatScopeResolver>(_ => new ConstructedForTenant());
        services.AddChatClient(inner).UseSemdis("faq");
        await using ServiceProvider provider = services.BuildServiceProvider(validateScopes: false);
        s_currentTenant.Value = "alice-corp";
        await using AsyncServiceScope request = provider.CreateAsyncScope();

        await AssertTenantsAreIsolated(request.ServiceProvider.GetRequiredService<IChatClient>(), inner);
    }

    // A client built inside a request scope must keep using that scope: its tenant context was filled in by the application.
    [Fact]
    public async Task Client_built_in_a_scope_uses_the_resolver_of_that_scope()
    {
        var inner = new CountingChatClient();
        ServiceCollection services = Services();
        services.AddScoped<TenantContext>();
        services.AddScoped<ISemdisChatScopeResolver, TenantContextResolver>();
        await using ServiceProvider provider = services.BuildServiceProvider(validateScopes: true);
        s_currentTenant.Value = null;

        foreach (string tenant in new[] { "alice-corp", "bob-corp", "alice-corp" })
        {
            await using AsyncServiceScope scope = provider.CreateAsyncScope();
            scope.ServiceProvider.GetRequiredService<TenantContext>().Tenant = tenant;
            using IChatClient client = new ChatClientBuilder(inner).UseSemdis("faq").Build(scope.ServiceProvider);
            await client.GetResponseAsync(Question, Rig.Opts(), TestContext.Current.CancellationToken);
        }

        Assert.Equal(2, inner.Calls); // one per tenant; the third request is Alice's own answer
    }

    // Providers that wrap the root provider, create its scopes, and hide or forward what is registered. The new scope decides, never the outer provider.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Keyed_scoped_resolver_behind_a_wrapping_provider_never_serves_another_tenant(bool hidesKeyedCheck)
    {
        var inner = new CountingChatClient();
        ServiceCollection services = Services();
        services.AddKeyedScoped<ISemdisChatScopeResolver>("faq", (_, _) => new ConstructedForTenant());
        await using ServiceProvider provider = services.BuildServiceProvider(validateScopes: false);
        s_currentTenant.Value = "alice-corp";
        using IChatClient client = new ChatClientBuilder(inner).UseSemdis("faq").Build(new KeyedWrappingRoot(provider, hidesKeyedCheck));

        await AssertTenantsAreIsolated(client, inner);
    }

    [Fact]
    public async Task Keyed_resolver_wins_over_a_shared_one_behind_a_wrapping_provider_that_creates_scopes()
    {
        var inner = new CountingChatClient();
        ServiceCollection services = Services(setup: false);
        services.AddKeyedScoped<ISemdisChatScopeResolver>("faq", (_, _) => new ConstructedForTenant());
        services.AddSingleton<ISemdisChatScopeResolver>(new SingleTenantScopeResolver("public", "kb-1", "shared"));
        await using ServiceProvider provider = services.BuildServiceProvider(validateScopes: true);
        using IChatClient client = new ChatClientBuilder(inner).UseSemdis("faq", chat => chat.Configure(o => o.Mode = SemdisChatMode.Serve)).Build(new WrappingRoot(provider));

        await AssertTenantsAreIsolated(client, inner);
    }

    // Built at startup, where the keyed resolver gives null and nothing says that it is registered. The shared one must not be chosen for good.
    [Fact]
    public async Task Keyed_resolver_that_gives_null_at_startup_is_used_once_there_is_a_tenant()
    {
        var inner = new CountingChatClient();
        ServiceCollection services = Services();
        services.AddKeyedScoped<ISemdisChatScopeResolver>("faq", (_, _) => s_currentTenant.Value is null ? null! : new ConstructedForTenant());
        services.AddSingleton<ISemdisChatScopeResolver>(new SingleTenantScopeResolver("public", "kb-1", "shared"));
        await using ServiceProvider provider = services.BuildServiceProvider(validateScopes: true);
        s_currentTenant.Value = null;
        using IChatClient client = new ChatClientBuilder(inner).UseSemdis("faq").Build(new KeyedWrappingRoot(provider, hidesKeyedCheck: true, wrapsScopes: true));

        await AssertTenantsAreIsolated(client, inner);
    }

    // An application with a container for each tenant: at startup, scopes come from a public one, which knows less.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Resolver_is_chosen_in_the_scope_of_each_request(bool byType)
    {
        var inner = new CountingChatClient();
        ServiceCollection shared = Services(setup: false);
        ServiceCollection tenants = Services(setup: false);
        if (byType)
        {
            tenants.AddSingleton(new ConfiguredResolver { ReadsTenant = true });
        }
        else
        {
            shared.AddSingleton<ISemdisChatScopeResolver>(new ConfiguredResolver());
            tenants.AddSingleton<ISemdisChatScopeResolver>(new ConfiguredResolver());
            tenants.AddKeyedSingleton<ISemdisChatScopeResolver>("faq", new ConfiguredResolver { ReadsTenant = true });
        }

        await using ServiceProvider atStartup = shared.BuildServiceProvider(validateScopes: true);
        await using ServiceProvider inRequests = tenants.BuildServiceProvider(validateScopes: true);
        s_currentTenant.Value = null;
        using IChatClient client = new ChatClientBuilder(inner)
            .UseSemdis("faq", chat =>
            {
                chat.Configure(o => o.Mode = SemdisChatMode.Serve);
                if (byType)
                {
                    chat.UseScopeResolver<ConfiguredResolver>();
                }
            })
            .Build(new KeyedWrappingRoot(atStartup, hidesKeyedCheck: false, scopesFrom: () => s_currentTenant.Value is null ? atStartup : inRequests));

        await AssertTenantsAreIsolated(client, inner);
    }

    [Fact]
    public async Task Keyed_resolver_that_the_provider_of_a_scope_cannot_give_fails_the_build()
    {
        ServiceCollection services = Services(setup: false);
        services.AddKeyedScoped<ISemdisChatScopeResolver>("faq", (_, _) => new ConstructedForTenant());
        services.AddSingleton<ISemdisChatScopeResolver>(new SingleTenantScopeResolver("public", "kb-1", "shared"));
        await using ServiceProvider provider = services.BuildServiceProvider(validateScopes: true);
        await using AsyncServiceScope scope = provider.CreateAsyncScope();
        ChatClientBuilder pipeline = new ChatClientBuilder(new CountingChatClient()).UseSemdis("faq", chat => chat.Configure(o => o.Mode = SemdisChatMode.Serve));

        InvalidOperationException error = Assert.Throws<InvalidOperationException>(() => pipeline.Build(new DelegateProvider(scope.ServiceProvider.GetService)));

        Assert.Contains("UseScopeResolver", error.Message, StringComparison.Ordinal);
    }

    // ---------------------------------------------------------------- Verifier lifetime

    // A verifier that checks the user's permissions would otherwise check those of whoever asked first.
    [Theory]
    [InlineData(ServiceLifetime.Scoped, false)]
    [InlineData(ServiceLifetime.Transient, false)]
    [InlineData(ServiceLifetime.Scoped, true)]
    public async Task Verifier_that_reads_the_user_when_constructed_checks_every_request(ServiceLifetime lifetime, bool byType)
    {
        var inner = new CountingChatClient();
        ServiceCollection services = Services();
        ((ICollection<ServiceDescriptor>)services).Add(byType
            ? new ServiceDescriptor(typeof(AliceOnlyVerifier), typeof(AliceOnlyVerifier), lifetime)
            : new ServiceDescriptor(typeof(IChatHitVerifier), typeof(AliceOnlyVerifier), lifetime));
        services.AddSemdisChat("faq", configure: chat =>
        {
            chat.UseSingleTenantScope("staff", "kb-1");
            if (byType)
            {
                chat.UseHitVerifier<AliceOnlyVerifier>();
            }
        });
        await using ServiceProvider provider = services.BuildServiceProvider(validateScopes: false);
        s_currentTenant.Value = "alice-corp"; // the client is built while Alice's request is running
        using IChatClient client = new ChatClientBuilder(inner).UseSemdis("faq").Build(provider);

        ChatResponse first = await client.GetResponseAsync(Question, Rig.Opts(), TestContext.Current.CancellationToken);
        ChatResponse served = await client.GetResponseAsync(Question, Rig.Opts(), TestContext.Current.CancellationToken);
        s_currentTenant.Value = "bob-corp";
        ChatResponse bob = await client.GetResponseAsync(Question, Rig.Opts(), TestContext.Current.CancellationToken);

        Assert.Equal(("answer 1", "answer 1", "answer 2"), (first.Text, served.Text, bob.Text));
    }

    [Fact]
    public async Task Scoped_verifier_is_released_after_its_check_and_not_before()
    {
        var inner = new CountingChatClient();
        var log = new List<string>();
        ServiceCollection services = Services();
        services.AddScoped<IChatHitVerifier>(_ => new DisposableVerifier(log));
        services.AddSemdisChat("faq", configure: chat => chat.UseSingleTenantScope("staff", "kb-1"));
        await using ServiceProvider provider = services.BuildServiceProvider(validateScopes: true);
        using IChatClient client = new ChatClientBuilder(inner).UseSemdis("faq").Build(provider);
        Assert.Empty(log); // building looks at the registration and creates none

        await client.GetResponseAsync(Question, Rig.Opts(), TestContext.Current.CancellationToken);
        await client.GetResponseAsync(Question, Rig.Opts(), TestContext.Current.CancellationToken);

        Assert.Equal(1, inner.Calls);
        Assert.Equal(["checked", "disposed"], log);
    }

    [Fact]
    public async Task Client_built_in_a_scope_uses_the_verifier_of_that_scope()
    {
        ServiceCollection services = Services();
        services.AddScoped<IChatHitVerifier, AliceOnlyVerifier>();
        services.AddSemdisChat("faq", configure: chat => chat.UseSingleTenantScope("staff", "kb-1"));
        await using ServiceProvider provider = services.BuildServiceProvider(validateScopes: true);
        await using AsyncServiceScope scope = provider.CreateAsyncScope();

        SemdisChatDependencies built = new SemdisChatBuilder("faq").UseSingleTenantScope("staff", "kb-1").Build(scope.ServiceProvider, null, []);

        Assert.Same(scope.ServiceProvider.GetRequiredService<IChatHitVerifier>(), built.Verifier);
    }

    // The instance is not the container's, so nobody else would release it.
    [Fact]
    public async Task Verifier_and_resolver_of_unregistered_types_are_released_after_every_use()
    {
        var log = new List<string>();
        ServiceCollection services = Services();
        services.AddSingleton(log);
        services.AddSemdisChat("faq", configure: chat => chat.UseScopeResolver<LoggingResolver>().UseHitVerifier<LoggingVerifier>());
        await using ServiceProvider provider = services.BuildServiceProvider(validateScopes: true);
        using IChatClient client = new ChatClientBuilder(new CountingChatClient()).UseSemdis("faq").Build(provider);

        for (int i = 0; i < 3; i++)
        {
            await client.GetResponseAsync(Question, Rig.Opts(), TestContext.Current.CancellationToken);
        }

        Assert.Equal(3, log.Count(l => l == "resolver"));
        Assert.Equal(3, log.Count(l => l == "resolver released"));
        Assert.Equal(2, log.Count(l => l == "verifier"));
        Assert.Equal(2, log.Count(l => l == "verifier released"));
    }

    // The container keeps what it creates for the verifier until the scope ends. That scope must be the one of the check, not the root provider.
    [Fact]
    public async Task Dependencies_of_an_unregistered_verifier_are_released_after_every_check()
    {
        var log = new List<string>();
        ServiceCollection services = Services();
        services.AddSingleton(log);
        services.AddTransient<LoggingDependency>();
        services.AddSemdisChat("faq", configure: chat => chat.UseSingleTenantScope("staff", "kb-1").UseHitVerifier<DependentVerifier>());
        await using ServiceProvider provider = services.BuildServiceProvider(validateScopes: true);
        using IChatClient client = new ChatClientBuilder(new CountingChatClient()).UseSemdis("faq").Build(provider);

        for (int i = 0; i < 3; i++)
        {
            await client.GetResponseAsync(Question, Rig.Opts(), TestContext.Current.CancellationToken);
        }

        Assert.Equal(["dependency", "dependency released", "dependency", "dependency released"], log); // the provider is still in use here
    }

    // Behind such a provider there is no scope to release them with, so they would pile up until the application stops.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Unregistered_verifier_type_behind_a_wrapped_root_provider_fails_the_build(bool givesKeyedServices)
    {
        ServiceCollection services = Services(setup: false);
        services.AddSingleton(new List<string>());
        services.AddTransient<LoggingDependency>();
        await using ServiceProvider provider = services.BuildServiceProvider(validateScopes: true);
        IServiceProvider wrapper = givesKeyedServices ? new KeyedWrappingRoot(provider, hidesKeyedCheck: false) : new DelegateProvider(provider.GetService);
        ISemdisChatBuilder builder = new SemdisChatBuilder("faq").UseSingleTenantScope("staff", "kb-1").UseHitVerifier<DependentVerifier>();

        InvalidOperationException error = Assert.Throws<InvalidOperationException>(() => builder.Build(wrapper, null, []));

        Assert.Contains("UseHitVerifier", error.Message, StringComparison.Ordinal);
    }

    // A registration that gives nothing must not mean "no verifier", nor quietly hand over to another one.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Registered_verifier_that_resolves_to_null_rejects_the_hit(bool keyed)
    {
        var inner = new CountingChatClient();
        ServiceCollection services = Services();
        services.AddSemdisChat("faq", configure: chat => chat.UseSingleTenantScope("staff", "kb-1"));
        if (keyed)
        {
            services.AddKeyedScoped<IChatHitVerifier>("faq", (_, _) => null!);
            services.AddScoped<IChatHitVerifier, AsyncDisposableVerifier>();
        }
        else
        {
            services.AddScoped<IChatHitVerifier>(_ => null!);
        }

        await using ServiceProvider provider = services.BuildServiceProvider(validateScopes: true);
        using IChatClient client = new ChatClientBuilder(inner).UseSemdis("faq").Build(provider);

        await client.GetResponseAsync(Question, Rig.Opts(), TestContext.Current.CancellationToken);
        await client.GetResponseAsync(Question, Rig.Opts(), TestContext.Current.CancellationToken);

        Assert.Equal(2, inner.Calls);
    }

    // A provider that wraps the container and adds services of its own: the container says that they are not registered, but the provider gives them.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Verifier_that_a_wrapping_provider_adds_is_used(bool scoped)
    {
        var inner = new CountingChatClient();
        await using ServiceProvider provider = Services(setup: false).BuildServiceProvider(validateScopes: true);
        await using AsyncServiceScope scope = provider.CreateAsyncScope();
        ScriptedVerifier verifier = ScriptedVerifier.Rejecting("no");
        var wrapper = new WrappingProvider(scoped ? scope.ServiceProvider : provider, verifier);
        using IChatClient client = new ChatClientBuilder(inner).UseSemdis("faq", InlineSetup).Build(wrapper);

        await client.GetResponseAsync(Question, Rig.Opts(), TestContext.Current.CancellationToken);
        await client.GetResponseAsync(Question, Rig.Opts(), TestContext.Current.CancellationToken);

        Assert.Equal((2, 1), (inner.Calls, verifier.Calls));
    }

    // Falling back to a new instance would use one that the application did not configure.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Registered_type_that_resolves_to_null_is_not_replaced_by_a_new_instance(bool verifier)
    {
        var inner = new CountingChatClient();
        ServiceCollection services = Services();
        services.AddSingleton(new List<string>());
        services.AddTransient<LoggingVerifier>(_ => null!);
        services.AddTransient<LoggingResolver>(_ => null!);
        services.AddSemdisChat("faq", configure: chat => _ = verifier
            ? chat.UseSingleTenantScope("staff", "kb-1").UseHitVerifier<LoggingVerifier>()
            : chat.UseScopeResolver<LoggingResolver>());
        await using ServiceProvider provider = services.BuildServiceProvider(validateScopes: true);
        using IChatClient client = new ChatClientBuilder(inner).UseSemdis("faq").Build(provider);

        await client.GetResponseAsync(Question, Rig.Opts(), TestContext.Current.CancellationToken);
        await client.GetResponseAsync(Question, Rig.Opts(), TestContext.Current.CancellationToken);

        Assert.Equal(2, inner.Calls);
        Assert.Empty(provider.GetRequiredService<List<string>>());
    }

    // Such a provider cannot say what is registered, so the instance it gives when asked is the one that is used.
    [Fact]
    public void Minimal_provider_is_asked_once()
    {
        int asked = 0;
        ScriptedVerifier rejecting = ScriptedVerifier.Rejecting("no");
        var provider = new DelegateProvider(type =>
        {
            if (type != typeof(IChatHitVerifier))
            {
                return null;
            }

            asked++;
            return asked == 1 ? rejecting : ScriptedVerifier.Accepting();
        });

        SemdisChatDependencies built = new SemdisChatBuilder("faq").UseSingleTenantScope("staff", "kb-1").Build(provider, null, []);

        Assert.Same(rejecting, built.Verifier);
        Assert.Equal(1, asked);
    }

    [Fact]
    public async Task Provider_that_hides_the_registration_check_still_gets_a_scope_per_request()
    {
        var inner = new CountingChatClient();
        ServiceCollection services = Services(setup: false);
        services.AddScoped<ISemdisChatScopeResolver>(_ => new ConstructedForTenant());
        await using ServiceProvider provider = services.BuildServiceProvider(validateScopes: true);
        var hiding = new DelegateProvider(type => type == typeof(IServiceProviderIsService) || type == typeof(IServiceProviderIsKeyedService) ? null : provider.GetService(type));
        using IChatClient client = new ChatClientBuilder(inner).UseSemdis("faq", chat => chat.Configure(o => o.Mode = SemdisChatMode.Serve)).Build(hiding);

        await AssertTenantsAreIsolated(client, inner);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Unregistered_types_are_created_and_released_for_every_use_outside_the_root_provider_too(bool scoped)
    {
        var log = new List<string>();
        ServiceCollection services = Services();
        services.AddSingleton(log);
        await using ServiceProvider provider = services.BuildServiceProvider(validateScopes: true);
        await using AsyncServiceScope scope = provider.CreateAsyncScope();
        IServiceProvider given = scoped ? scope.ServiceProvider : new DelegateProvider(type => type == typeof(List<string>) ? log : null);
        SemdisChatDependencies built = new SemdisChatBuilder("faq").UseScopeResolver<LoggingResolver>().UseHitVerifier<LoggingVerifier>().Build(given, null, []);
        var view = new ChatRequestView("faq", [], null, null, false, new SemdisChatOptions());

        Assert.Empty(log);
        for (int i = 0; i < 2; i++)
        {
            await built.ScopeResolver.ResolveAsync(view, TestContext.Current.CancellationToken);
            await built.Verifier!.VerifyAsync(new ChatHitCandidate(view, "q", "a", CacheMatchKind.Exact, 1f), TestContext.Current.CancellationToken);
        }

        string[] one = ["resolver", "resolver released", "verifier", "verifier released"];
        Assert.Equal([.. one, .. one], log);
    }

    // The application chose what its own provider gives. Looking behind it would find a verifier that it hides or replaces.
    [Theory]
    [InlineData(true, false)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    [InlineData(false, true)]
    public async Task Verifier_of_a_wrapping_provider_wins_over_one_of_the_container(bool replaces, bool scoped)
    {
        var inner = new CountingChatClient();
        ScriptedVerifier rejecting = ScriptedVerifier.Rejecting("no");
        ServiceCollection services = Services(setup: false);
        services.AddSingleton<IChatHitVerifier>(replaces ? ScriptedVerifier.Accepting() : rejecting);
        await using ServiceProvider provider = services.BuildServiceProvider(validateScopes: true);
        await using AsyncServiceScope scope = provider.CreateAsyncScope();
        IServiceProvider container = scoped ? scope.ServiceProvider : provider;
        IServiceProvider wrapper = replaces ? new WrappingProvider(container, rejecting) : new DelegateProvider(container.GetService);
        using IChatClient client = new ChatClientBuilder(inner)
            .UseSemdis("faq", InlineSetup)
            .Build(wrapper);

        await client.GetResponseAsync(Question, Rig.Opts(), TestContext.Current.CancellationToken);
        await client.GetResponseAsync(Question, Rig.Opts(), TestContext.Current.CancellationToken);

        Assert.Equal((2, 1), (inner.Calls, rejecting.Calls));
    }

    // It looks like a root provider: it gives itself as the provider and as the scope factory.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Verifier_of_a_wrapping_provider_that_also_creates_scopes_is_used(bool byType)
    {
        var inner = new CountingChatClient();
        var log = new List<string>();
        ServiceCollection services = Services(setup: false);
        services.AddSingleton<IChatHitVerifier, AsyncDisposableVerifier>();
        services.AddSingleton(_ => new DisposableVerifier(log));
        await using ServiceProvider provider = services.BuildServiceProvider(validateScopes: true);
        ScriptedVerifier rejecting = ScriptedVerifier.Rejecting("no");
        var replacement = new DisposableVerifier(log, accept: false);
        using IChatClient client = new ChatClientBuilder(inner)
            .UseSemdis("faq", chat =>
            {
                InlineSetup(chat);
                if (byType)
                {
                    chat.UseHitVerifier<DisposableVerifier>();
                }
            })
            .Build(new WrappingRoot(provider, byType ? replacement : rejecting));

        await client.GetResponseAsync(Question, Rig.Opts(), TestContext.Current.CancellationToken);
        await client.GetResponseAsync(Question, Rig.Opts(), TestContext.Current.CancellationToken);

        Assert.Equal(2, inner.Calls);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Verifier_that_a_wrapping_provider_reports_but_does_not_give_fails_the_build(bool byType)
    {
        await using ServiceProvider provider = Services().BuildServiceProvider(validateScopes: true);
        var wrapper = new WrappingProvider(provider, new Reports(typeof(IChatHitVerifier), typeof(AsyncDisposableVerifier)));
        ISemdisChatBuilder builder = new SemdisChatBuilder("faq").UseSingleTenantScope("staff", "kb-1");
        _ = byType ? builder.UseHitVerifier<AsyncDisposableVerifier>() : builder;

        Assert.Throws<InvalidOperationException>(() => builder.Build(wrapper, null, []));
    }

    // Serve mode comes from the same setup, so it must not apply without the resolver, verifier and selector.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Setup_of_AddSemdisChat_that_the_provider_cannot_give_fails_the_build(bool inlineResolver)
    {
        await using ServiceProvider provider = Services().BuildServiceProvider(validateScopes: true);
        var wrapper = new WrappingProvider(provider, new LoggingResolver([]));
        ChatClientBuilder pipeline = new ChatClientBuilder(new CountingChatClient())
            .UseSemdis("faq", inlineResolver ? chat => chat.UseSingleTenantScope("staff", "kb-1") : null);

        InvalidOperationException error = Assert.Throws<InvalidOperationException>(() => pipeline.Build(wrapper));

        Assert.Contains("AddSemdisChat", error.Message, StringComparison.Ordinal);
    }

    // The registry of names is one way to know about a setup and the keyed registration check is another: either is enough.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Setup_that_only_the_keyed_registration_check_reports_fails_the_build(bool givesKeyedServices)
    {
        await using ServiceProvider provider = Services().BuildServiceProvider(validateScopes: true);
        object? WithoutRegistry(Type type) => type == typeof(ISemdisChatRegistry) ? null : provider.GetService(type);
        IServiceProvider given = givesKeyedServices ? new KeyedNullProvider(WithoutRegistry) : new DelegateProvider(WithoutRegistry);
        ChatClientBuilder pipeline = new ChatClientBuilder(new CountingChatClient()).UseSemdis("faq", chat => chat.UseSingleTenantScope("staff", "kb-1"));

        InvalidOperationException error = Assert.Throws<InvalidOperationException>(() => pipeline.Build(given));

        Assert.Contains("AddSemdisChat", error.Message, StringComparison.Ordinal);
    }

    // The options of a cache may have another name. Those of the cache name are not in use then, and need not be valid.
    [Fact]
    public async Task Options_that_are_not_in_use_are_not_read()
    {
        ServiceCollection services = Services(setup: false);
        services.AddOptions<SemdisChatOptions>("faq").Validate(_ => false, "not in use");
        await using ServiceProvider provider = services.BuildServiceProvider(validateScopes: true);

        using IChatClient client = new ChatClientBuilder(new CountingChatClient())
            .UseSemdis("faq", chat =>
            {
                chat.UseSingleTenantScope("staff", "kb-1");
                ((SemdisChatBuilder)chat).OptionsName = "alt";
            })
            .Build(provider);

        Assert.NotNull(client);
    }

    // The provider reports the verifier but has no way to give it. Without an error, hits would be served unchecked or checked by a verifier that accepts more.
    [Theory]
    [InlineData(false, false, false)]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    [InlineData(true, true, false)]
    [InlineData(false, false, true)]
    [InlineData(false, true, true)]
    public async Task Keyed_verifier_behind_a_provider_without_keyed_services_fails_the_build(bool scoped, bool unkeyedToo, bool hidesKeyedCheck)
    {
        ServiceCollection services = Services(setup: false);
        services.AddKeyedSingleton<IChatHitVerifier>("faq", ScriptedVerifier.Rejecting("no"));
        if (unkeyedToo)
        {
            services.AddSingleton<IChatHitVerifier>(ScriptedVerifier.Accepting());
        }

        await using ServiceProvider provider = services.BuildServiceProvider(validateScopes: true);
        await using AsyncServiceScope scope = provider.CreateAsyncScope();
        IServiceProvider container = scoped ? scope.ServiceProvider : provider;
        var given = new DelegateProvider(type => hidesKeyedCheck && type == typeof(IServiceProviderIsKeyedService) ? null : container.GetService(type));

        InvalidOperationException error = Assert.Throws<InvalidOperationException>(() => new ChatClientBuilder(new CountingChatClient()).UseSemdis("faq", InlineSetup).Build(given));
        using IChatClient explicitly = new ChatClientBuilder(new CountingChatClient())
            .UseSemdis("faq", chat =>
            {
                InlineSetup(chat);
                chat.UseHitVerifier(ScriptedVerifier.Accepting());
            })
            .Build(given);

        Assert.Contains("UseHitVerifier", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Changing_the_builder_later_does_not_change_a_client_that_was_built()
    {
        await using ServiceProvider provider = Services().BuildServiceProvider(validateScopes: true);
        var builder = new SemdisChatBuilder("faq");
        builder.UseScopeResolver((_, _) => Resolve("first")).UseHitVerifier(ScriptedVerifier.Rejecting("first"));
        SemdisChatDependencies built = builder.Build(provider, null, []);

        builder.UseScopeResolver((_, _) => Resolve("second")).UseHitVerifier(ScriptedVerifier.Accepting());

        var view = new ChatRequestView("faq", [], null, null, false, new SemdisChatOptions());
        Assert.Equal("first", (await built.ScopeResolver.ResolveAsync(view, TestContext.Current.CancellationToken)).TenantId);
        var candidate = new ChatHitCandidate(view, "q", "a", CacheMatchKind.Exact, 1f);
        Assert.False((await built.Verifier!.VerifyAsync(candidate, TestContext.Current.CancellationToken)).Accepted);
    }

    // Building a client is synchronous, but a scoped service may be able to release itself only asynchronously.
    [Fact]
    public async Task Resolver_and_verifier_that_are_only_async_disposable_can_be_used()
    {
        var inner = new CountingChatClient();
        ServiceCollection services = Services();
        services.AddScoped<IChatHitVerifier, AsyncDisposableVerifier>();
        services.AddScoped<ISemdisChatScopeResolver, AsyncDisposableResolver>();
        await using ServiceProvider provider = services.BuildServiceProvider(validateScopes: true);
        using IChatClient client = new ChatClientBuilder(inner).UseSemdis("faq").Build(provider);

        await client.GetResponseAsync(Question, Rig.Opts(), TestContext.Current.CancellationToken);
        await client.GetResponseAsync(Question, Rig.Opts(), TestContext.Current.CancellationToken);

        Assert.Equal(1, inner.Calls);
    }

    [Fact]
    public async Task No_registered_verifier_means_none()
    {
        await using ServiceProvider provider = Services().BuildServiceProvider(validateScopes: true);

        Assert.Null(new SemdisChatBuilder("faq").UseSingleTenantScope("staff", "kb-1").Build(provider, null, []).Verifier);
    }

    private static async Task AssertTenantsAreIsolated(IChatClient client, CountingChatClient inner)
    {
        s_currentTenant.Value = "alice-corp";
        ChatResponse alice = await client.GetResponseAsync(Question, Rig.Opts(), TestContext.Current.CancellationToken);
        s_currentTenant.Value = "bob-corp";
        ChatResponse bob = await client.GetResponseAsync(Question, Rig.Opts(), TestContext.Current.CancellationToken);
        ChatResponse bobAgain = await client.GetResponseAsync(Question, Rig.Opts(), TestContext.Current.CancellationToken);

        Assert.Equal("answer 1", alice.Text);
        Assert.Equal("answer 2", bob.Text);
        Assert.Equal("answer 2", bobAgain.Text);
        Assert.Equal(2, inner.Calls);
    }

    // For a provider without keyed services, which cannot give the setup of AddSemdisChat.
    private static void InlineSetup(ISemdisChatBuilder chat) => chat.UseSingleTenantScope("staff", "kb-1").Configure(o => o.Mode = SemdisChatMode.Serve);

    private static ServiceCollection Services(bool setup = true)
    {
        var services = new ServiceCollection();
        services.AddSingleton<IEmbeddingGenerator<string, Embedding<float>>>(new FakeEmbeddingGenerator());
        services.AddSemdis().AddCache("faq", c => c.Configure(o => o.SimilarityThreshold = 0.9f));
        if (setup)
        {
            services.AddSemdisChat("faq", configure: chat => chat.Configure(o => o.Mode = SemdisChatMode.Serve));
        }

        return services;
    }

    private static TextContent Cited() => new("Paris") { Annotations = [new CitationAnnotation { Title = "Atlas" }] };

    private static ChatOptions WithTool(AITool tool)
    {
        ChatOptions options = Rig.Opts();
        options.Tools = [tool];
        return options;
    }

    private static ValueTask<ChatScopeResolution> Resolve(string? tenant) =>
        ValueTask.FromResult(tenant is null ? ChatScopeResolution.Unresolved("no tenant") : ChatScopeResolution.Resolved(tenant, "auth", "rev"));

    private sealed class ConstructedForTenant : ISemdisChatScopeResolver
    {
        private readonly string? _tenant = s_currentTenant.Value;

        public ValueTask<ChatScopeResolution> ResolveAsync(ChatRequestView request, CancellationToken cancellationToken) => Resolve(_tenant);
    }

    public sealed class ConfiguredResolver : ISemdisChatScopeResolver
    {
        public bool ReadsTenant { get; init; }

        public ValueTask<ChatScopeResolution> ResolveAsync(ChatRequestView request, CancellationToken cancellationToken) => Resolve(ReadsTenant ? s_currentTenant.Value : "public");
    }

    public sealed class AliceOnlyVerifier : ChatHitVerifierBase
    {
        private readonly string? _user = s_currentTenant.Value;

        protected override ValueTask<ChatHitVerdict> VerifyCoreAsync(ChatHitCandidate candidate, CancellationToken cancellationToken) =>
            new(string.Equals(_user, "alice-corp", StringComparison.Ordinal) ? Accept() : Reject("not_alice"));
    }

    private sealed class Reports(params Type[] registered) : IServiceProviderIsService
    {
        public bool IsService(Type serviceType) => registered.Contains(serviceType);
    }

    private sealed class DelegateProvider(Func<Type, object?> get) : IServiceProvider
    {
        public object? GetService(Type serviceType) => get(serviceType);
    }

    // Supports keyed services, but has none.
    private sealed class KeyedNullProvider(Func<Type, object?> get) : IKeyedServiceProvider
    {
        public object? GetService(Type serviceType) => get(serviceType);

        public object? GetKeyedService(Type serviceType, object? serviceKey) => null;

        public object GetRequiredKeyedService(Type serviceType, object? serviceKey) => throw new InvalidOperationException("none");
    }

    private sealed class WrappingRoot(IServiceProvider container, params object[] added) : IServiceProvider, IServiceScopeFactory
    {
        public IServiceScope CreateScope() => container.CreateScope();

        public object? GetService(Type serviceType) =>
            serviceType == typeof(IServiceProvider) || serviceType == typeof(IServiceScopeFactory) ? this : Array.Find(added, serviceType.IsInstanceOfType) ?? container.GetService(serviceType);
    }

    private sealed class WrappedScope(IServiceScope scope, bool hidesKeyedCheck) : IServiceScope
    {
        public IServiceProvider ServiceProvider { get; } = new KeyedWrappingRoot(scope.ServiceProvider, hidesKeyedCheck);

        public void Dispose() => scope.Dispose();
    }

    private sealed class KeyedWrappingRoot(IServiceProvider container, bool hidesKeyedCheck, bool wrapsScopes = false, Func<IServiceProvider>? scopesFrom = null) : IKeyedServiceProvider, IServiceScopeFactory, IServiceProviderIsService
    {
        public IServiceScope CreateScope() => wrapsScopes ? new WrappedScope(container.CreateScope(), hidesKeyedCheck) : (scopesFrom?.Invoke() ?? container).CreateScope();

        public bool IsService(Type serviceType) => container.GetRequiredService<IServiceProviderIsService>().IsService(serviceType);

        public object? GetKeyedService(Type serviceType, object? serviceKey) => container.GetKeyedService(serviceType, serviceKey);

        public object GetRequiredKeyedService(Type serviceType, object? serviceKey) => container.GetRequiredKeyedService(serviceType, serviceKey);

        public object? GetService(Type serviceType)
        {
            if (serviceType == typeof(IServiceProvider) || serviceType == typeof(IServiceScopeFactory) || (hidesKeyedCheck && serviceType == typeof(IServiceProviderIsService)))
            {
                return this;
            }

            return hidesKeyedCheck && serviceType == typeof(IServiceProviderIsKeyedService) ? null : container.GetService(serviceType);
        }
    }

    private sealed class WrappingProvider(IServiceProvider container, params object[] added) : IServiceProvider
    {
        public object? GetService(Type serviceType) => Array.Find(added, a => serviceType != typeof(object) && serviceType.IsInstanceOfType(a)) ?? container.GetService(serviceType);
    }

    public sealed class LoggingVerifier : ChatHitVerifierBase, IAsyncDisposable
    {
        private readonly List<string> _log;

        public LoggingVerifier(List<string> log)
        {
            _log = log;
            log.Add("verifier");
        }

        public async ValueTask DisposeAsync()
        {
            await Task.Yield();
            _log.Add("verifier released");
        }

        protected override ValueTask<ChatHitVerdict> VerifyCoreAsync(ChatHitCandidate candidate, CancellationToken cancellationToken) => new(Accept());
    }

    public sealed class LoggingDependency : IAsyncDisposable
    {
        private readonly List<string> _log;

        public LoggingDependency(List<string> log)
        {
            _log = log;
            log.Add("dependency");
        }

        public ValueTask DisposeAsync()
        {
            _log.Add("dependency released");
            return ValueTask.CompletedTask;
        }
    }

    public sealed class DependentVerifier(LoggingDependency dependency) : ChatHitVerifierBase
    {
        protected override ValueTask<ChatHitVerdict> VerifyCoreAsync(ChatHitCandidate candidate, CancellationToken cancellationToken) => new(dependency is null ? Reject("no") : Accept());
    }

    public sealed class LoggingResolver : ISemdisChatScopeResolver, IDisposable
    {
        private readonly List<string> _log;

        public LoggingResolver(List<string> log)
        {
            _log = log;
            log.Add("resolver");
        }

        public void Dispose() => _log.Add("resolver released");

        public ValueTask<ChatScopeResolution> ResolveAsync(ChatRequestView request, CancellationToken cancellationToken) => Resolve("tenant");
    }

    public sealed class AsyncDisposableVerifier : ChatHitVerifierBase, IAsyncDisposable
    {
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;

        protected override ValueTask<ChatHitVerdict> VerifyCoreAsync(ChatHitCandidate candidate, CancellationToken cancellationToken) => new(Accept());
    }

    public sealed class AsyncDisposableResolver : ISemdisChatScopeResolver, IAsyncDisposable
    {
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;

        public ValueTask<ChatScopeResolution> ResolveAsync(ChatRequestView request, CancellationToken cancellationToken) => Resolve("tenant");
    }

    private sealed class DisposableVerifier(List<string> log, bool accept = true) : ChatHitVerifierBase, IDisposable
    {
        public void Dispose() => log.Add("disposed");

        protected override async ValueTask<ChatHitVerdict> VerifyCoreAsync(ChatHitCandidate candidate, CancellationToken cancellationToken)
        {
            await Task.Yield();
            log.Add("checked");
            return accept ? Accept() : Reject("no");
        }
    }

    public sealed class TenantContext
    {
        public string? Tenant { get; set; } = s_currentTenant.Value;
    }

    public sealed class TenantContextResolver(TenantContext context) : ISemdisChatScopeResolver
    {
        public ValueTask<ChatScopeResolution> ResolveAsync(ChatRequestView request, CancellationToken cancellationToken) => Resolve(context.Tenant);
    }
}
