using Microsoft.Extensions.AI;

namespace Semdis.Extensions.AI.Tests;

public sealed class BypassZeroWorkTests
{
    private const string Q = "how do i return an item";

    public static TheoryData<string> Rows =>
    [
        "tools", "tool_mode_auto", "tool_mode_required", "non_text_image", "non_text_uri", "non_text_call", "conversation_id",
        "multi_turn_assistant", "multi_turn_two_users", "multi_turn_tool_role", "unsupported_role", "temperature", "temperature_unset",
        "raw_representation", "unknown_option_property", "unknown_message_property", "background_response", "continuation_token",
        "empty_question", "question_too_long", "provider_unknown", "fingerprint_unavailable",
    ];

    public static TheoryData<string> ScopeRows => ["scope_unresolved", "scope_error", "scope_blank_component", "scope_timeout"];

    [Theory]
    [MemberData(nameof(Rows))]
    public async Task Bypass_performs_zero_cache_embedding_and_resolver_work(string row)
    {
        using var rig = Rig.Create();
        (IList<ChatMessage> messages, ChatOptions options, string code) = Build(row, rig);
        var cts = TestContext.Current.CancellationToken;

        ChatResponse response = await rig.Client.GetResponseAsync(messages, options, cts);

        Assert.Equal(1, rig.Inner.Calls);
        Assert.Same(rig.Inner.LastResponse, response);
        Assert.Same(messages, rig.Inner.LastMessages);
        Assert.Same(options, rig.Inner.LastOptions);
        Assert.Equal(0, rig.Store.TotalCalls);
        Assert.Equal(0, rig.Embedder.Calls);
        Assert.Equal(0, rig.Resolver.Calls);
        ChatCacheOutcome outcome = rig.Observer.Single;
        Assert.Equal(ChatOutcomeKind.Bypassed, outcome.Kind);
        Assert.Equal(code, outcome.BypassReason?.Code);
        Assert.Equal(1.0, rig.Metrics.Sum("semdis.chat.requests", (ChatTags.BypassReason, code)));
    }

    [Theory]
    [MemberData(nameof(ScopeRows))]
    public async Task Scope_bypass_never_touches_store_or_embedder(string row)
    {
        using var rig = Rig.Create();
        string code = row switch
        {
            "scope_unresolved" => "scope_unresolved",
            "scope_error" => "scope_error",
            "scope_blank_component" => "scope_unresolved",
            _ => "scope_timeout",
        };
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        rig.Resolver.Resolve = row switch
        {
            "scope_unresolved" => (_, _) => new ValueTask<ChatScopeResolution>(ChatScopeResolution.Unresolved("anonymous")),
            "scope_error" => (_, _) => throw new InvalidOperationException("resolver exploded"),
            "scope_blank_component" => (_, _) => new ValueTask<ChatScopeResolution>(ChatScopeResolution.Resolved("tenant", " ", "rev")),
            _ => async (_, ct) =>
            {
                entered.SetResult();
                await Task.Delay(Timeout.InfiniteTimeSpan, ct);
                return default;
            }
            ,
        };

        Task<ChatResponse> request = rig.SendAsync(Q);
        if (row == "scope_timeout")
        {
            await entered.Task;
            rig.Time.Advance(TimeSpan.FromMilliseconds(60));
        }

        ChatResponse response = await request;

        Assert.Same(rig.Inner.LastResponse, response);
        Assert.Equal(1, rig.Inner.Calls);
        Assert.Equal(1, rig.Resolver.Calls);
        Assert.Equal(0, rig.Store.TotalCalls);
        Assert.Equal(0, rig.Embedder.Calls);
        ChatCacheOutcome outcome = rig.Observer.Single;
        Assert.Equal(ChatOutcomeKind.Bypassed, outcome.Kind);
        Assert.Equal(code, outcome.BypassReason?.Code);
        Assert.Equal(1.0, rig.Metrics.Sum("semdis.chat.requests", (ChatTags.BypassReason, code)));
    }

    [Fact]
    public async Task Mode_bypass_is_a_transparent_pass_through()
    {
        using var rig = Rig.Create(o => o.Mode = SemdisChatMode.Bypass);

        await rig.SendAsync(Q);

        Assert.Equal(1, rig.Inner.Calls);
        Assert.Equal(0, rig.Store.TotalCalls);
        Assert.Equal(0, rig.Embedder.Calls);
        Assert.Equal(0, rig.Resolver.Calls);
        Assert.Empty(rig.Observer.Outcomes);
        Assert.DoesNotContain(rig.Logs.GetSnapshot(), r => r.Id.Id is >= 2001 and <= 2013);
        Assert.Equal(1.0, rig.Metrics.Sum("semdis.chat.requests", (ChatTags.BypassReason, "mode_bypass"), (ChatTags.Mode, "bypass")));
    }

    [Fact]
    public async Task Mode_bypass_streaming_is_a_pass_through_too()
    {
        using var rig = Rig.Create(o => o.Mode = SemdisChatMode.Bypass);

        await rig.StreamAsync(Q);

        Assert.Equal(1, rig.Inner.Calls);
        Assert.Equal(0, rig.Store.TotalCalls);
    }

    [Fact]
    public async Task Bypass_allocates_under_256_bytes_per_request()
    {
        using var rig = Rig.Create(o => o.Mode = SemdisChatMode.Bypass);
        IReadOnlyList<ChatMessage> messages = [new ChatMessage(ChatRole.User, Q)];
        ChatOptions options = Rig.Opts();
        using var client = new SemdisChatClient(new ConstantChatClient(), rig.Cache, new SemdisChatDependenciesBuilder(rig).Create());
        rig.Metrics.Dispose(); // a listener allocates for every measurement; the guard measures the middleware itself
        for (int i = 0; i < 50; i++)
        {
            await client.GetResponseAsync(messages, options, TestContext.Current.CancellationToken);
        }

        long before = GC.GetAllocatedBytesForCurrentThread();
        Task<ChatResponse> task = client.GetResponseAsync(messages, options, TestContext.Current.CancellationToken);
        long after = GC.GetAllocatedBytesForCurrentThread();
        await task;

        Assert.True(after - before < 256, $"allocated {after - before} bytes");
    }

    [Fact]
    public async Task Trusted_additional_property_is_eligible_and_changes_fingerprint()
    {
        using var rig = Rig.Create(o => o.TrustedAdditionalProperties.Add("tier"));
        ChatOptions a = Rig.Opts();
        a.AdditionalProperties = new AdditionalPropertiesDictionary { ["tier"] = "gold" };
        ChatOptions b = Rig.Opts();
        b.AdditionalProperties = new AdditionalPropertiesDictionary { ["tier"] = "silver" };

        await rig.SendAsync(Q, a);
        await rig.SendAsync(Q, b);

        Assert.Equal(ChatOutcomeKind.WouldMiss, rig.Observer.Outcomes[0].Kind);
        Assert.Equal(ChatOutcomeKind.WouldMiss, rig.Observer.Outcomes[1].Kind); // a different trusted value is a different partition
    }

    [Fact]
    public async Task Trusted_adapter_allows_raw_representation_and_feeds_fingerprint()
    {
        var adapter = new TestAdapter();
        using var rig = Rig.Create(builder: b => b.AddProviderAdapter(adapter));
        ChatOptions options = Rig.Opts();
        options.RawRepresentationFactory = _ => new object();

        await rig.SendAsync(Q, options);

        Assert.Equal(ChatOutcomeKind.WouldMiss, rig.Observer.Single.Kind);
        Assert.True(adapter.Contributed > 0);
    }

    [Theory]
    [InlineData("Tools")]
    [InlineData("NonTextContent")]
    [InlineData("ConversationId")]
    [InlineData("MultiTurn")]
    [InlineData("Temperature")]
    [InlineData("RawRepresentation")]
    [InlineData("UnknownAdditionalProperties")]
    [InlineData("BackgroundResponses")]
    public async Task Disabling_toggle_makes_input_eligible_and_logs_2003_once(string toggle)
    {
        using var rig = Rig.Create(o =>
        {
            typeof(SemdisChatBypassToggles).GetProperty(toggle)!.SetValue(o.Bypass, false);
        });
        IList<ChatMessage> messages = Rig.Ask(Q);
        ChatOptions options = Rig.Opts();
        switch (toggle)
        {
            case "Tools":
                options.Tools = [AIFunctionFactory.Create(() => 1, "f")];
                break;
            case "NonTextContent":
                messages[0].Contents.Add(new DataContent(new byte[] { 1, 2 }, "image/png"));
                break;
            case "ConversationId":
                options.ConversationId = "c1";
                break;
            case "MultiTurn":
                messages = [new ChatMessage(ChatRole.User, "hello"), new ChatMessage(ChatRole.Assistant, "hi"), new ChatMessage(ChatRole.User, Q)];
                break;
            case "Temperature":
                options.Temperature = 0.9f;
                break;
            case "RawRepresentation":
                options.RawRepresentationFactory = _ => new object();
                break;
            case "UnknownAdditionalProperties":
                options.AdditionalProperties = new AdditionalPropertiesDictionary { ["x"] = 1 };
                break;
            case "BackgroundResponses":
                options.AllowBackgroundResponses = true;
                break;
        }

        await rig.Client.GetResponseAsync(messages, options, TestContext.Current.CancellationToken);

        Assert.NotEqual(ChatOutcomeKind.Bypassed, rig.Observer.Single.Kind);
        Assert.Single(rig.Logs.GetSnapshot(), r => r.Id.Id == 2003 && r.Message.Contains(toggle, StringComparison.Ordinal));
    }

    [Fact]
    public async Task UnsetTemperature_Allow_is_eligible()
    {
        using var rig = Rig.Create(o => o.UnsetTemperature = UnsetTemperaturePolicy.Allow);

        await rig.SendAsync(Q, Rig.Opts(temperature: null));

        Assert.Equal(ChatOutcomeKind.WouldMiss, rig.Observer.Single.Kind);
    }

    [Fact]
    public async Task Temperature_at_max_is_eligible()
    {
        using var rig = Rig.Create();

        await rig.SendAsync(Q, Rig.Opts(temperature: 0.2f));

        Assert.Equal(ChatOutcomeKind.WouldMiss, rig.Observer.Single.Kind);
    }

    [Fact]
    public async Task Custom_rule_can_add_bypass_cannot_disable_builtin()
    {
        using var rig = Rig.Create(builder: b => b.AddBypassRule(new DelegateRule(r => r.Question!.Contains("secret", StringComparison.Ordinal) ? new BypassReason("custom_secret") : null)));

        await rig.SendAsync("tell me a secret");
        await rig.SendAsync(Q, Rig.Opts(temperature: 0.9f)); // built-in rule still wins

        Assert.Equal("custom_secret", rig.Observer.Outcomes[0].BypassReason?.Code);
        Assert.Equal("temperature", rig.Observer.Outcomes[1].BypassReason?.Code);
    }

    [Fact]
    public async Task ReplaceEligibilityPolicy_is_used()
    {
        using var rig = Rig.Create(deps: d => d.Eligibility = new DelegatePolicy((_, _) => new BypassReason("replaced")));

        await rig.SendAsync(Q);

        Assert.Equal("replaced", rig.Observer.Single.BypassReason?.Code);
    }

    [Fact]
    public void Missing_resolver_throws_at_pipeline_build_naming_cache()
    {
        var builder = new SemdisChatBuilder("faq-cache");

        InvalidOperationException ex = Assert.Throws<InvalidOperationException>(() => builder.Build(services: null, monitor: null, []));

        Assert.Contains("faq-cache", ex.Message, StringComparison.Ordinal);
    }

    private static (IList<ChatMessage> Messages, ChatOptions Options, string Code) Build(string row, Rig rig)
    {
        IList<ChatMessage> messages = Rig.Ask(Q);
        ChatOptions options = Rig.Opts();
        string code;
        switch (row)
        {
            case "tools":
                options.Tools = [AIFunctionFactory.Create(() => 1, "f")];
                code = "tools";
                break;
            case "tool_mode_auto":
                options.ToolMode = ChatToolMode.Auto;
                code = "tool_mode";
                break;
            case "tool_mode_required":
                options.ToolMode = ChatToolMode.RequireAny;
                code = "tool_mode";
                break;
            case "non_text_image":
                messages[0].Contents.Add(new DataContent(new byte[] { 1 }, "image/png"));
                code = "non_text";
                break;
            case "non_text_uri":
                messages[0].Contents.Add(new UriContent("https://example.test/a.png", "image/png"));
                code = "non_text";
                break;
            case "non_text_call":
                messages[0].Contents.Add(new FunctionCallContent("1", "f"));
                code = "non_text";
                break;
            case "conversation_id":
                options.ConversationId = "conv-1";
                code = "conversation_id";
                break;
            case "multi_turn_assistant":
                messages = [new ChatMessage(ChatRole.User, "hi"), new ChatMessage(ChatRole.Assistant, "hello"), new ChatMessage(ChatRole.User, Q)];
                code = "multi_turn";
                break;
            case "multi_turn_two_users":
                messages = [new ChatMessage(ChatRole.User, "hi"), new ChatMessage(ChatRole.User, Q)];
                code = "multi_turn";
                break;
            case "multi_turn_tool_role":
                messages = [new ChatMessage(ChatRole.User, Q), new ChatMessage(ChatRole.Tool, "result")];
                code = "multi_turn";
                break;
            case "unsupported_role":
                messages = [new ChatMessage(new ChatRole("moderator"), "x"), new ChatMessage(ChatRole.User, Q)];
                code = "unsupported_role";
                break;
            case "temperature":
                options.Temperature = 0.7f;
                code = "temperature";
                break;
            case "temperature_unset":
                options.Temperature = null;
                code = "temperature_unset";
                break;
            case "raw_representation":
                options.RawRepresentationFactory = _ => new object();
                code = "raw_representation";
                break;
            case "unknown_option_property":
                options.AdditionalProperties = new AdditionalPropertiesDictionary { ["vendor_knob"] = 1 };
                code = "unknown_properties";
                break;
            case "unknown_message_property":
                messages[0].AdditionalProperties = new AdditionalPropertiesDictionary { ["vendor_knob"] = 1 };
                code = "unknown_properties";
                break;
            case "background_response":
                options.AllowBackgroundResponses = true;
                code = "background_response";
                break;
            case "continuation_token":
                options.ContinuationToken = new Token();
                code = "continuation_token";
                break;
            case "empty_question":
                messages = Rig.Ask("   ");
                code = "empty_question";
                break;
            case "question_too_long":
                messages = Rig.Ask(new string('q', 5000));
                code = "question_too_long";
                break;
            case "provider_unknown":
                rig.Inner.Metadata = null;
                code = "provider_unknown";
                break;
            case "fingerprint_unavailable":
                options.TopP = float.NaN;
                code = "fingerprint_unavailable";
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(row), row, null);
        }

        return (messages, options, code);
    }

    private sealed class ConstantChatClient : IChatClient
    {
        private readonly Task<ChatResponse> _response = Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, "x")));

        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) => _response;

        public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public object? GetService(Type serviceType, object? serviceKey = null) => null;

        public void Dispose()
        {
        }
    }

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Major Code Smell", "S2094:Classes should not be empty", Justification = "Minimal ResponseContinuationToken subclass; the base type needs no members.")]
    private sealed class Token : ResponseContinuationToken;

    private sealed class DelegateRule(Func<ChatRequestView, BypassReason?> evaluate) : IChatBypassRule
    {
        public string Name => "delegate";

        public BypassReason? Evaluate(ChatRequestView request, SemdisChatOptions options) => evaluate(request);
    }

    private sealed class DelegatePolicy(Func<ChatRequestView, SemdisChatOptions, BypassReason?> evaluate) : IChatEligibilityPolicy
    {
        public BypassReason? Evaluate(ChatRequestView request, SemdisChatOptions options) => evaluate(request, options);
    }

    private sealed class TestAdapter : IChatProviderAdapter
    {
        public int Contributed { get; private set; }

        public string Name => "test-adapter";

        public bool AppliesTo(ChatClientMetadata? metadata) => metadata?.ProviderName == "test-provider";

        public bool TrustsAdditionalProperty(string key) => false;

        public bool TrustsRawRepresentationFactory(ChatOptions options) => true;

        public void Contribute(ChatRequestView request, IFingerprintWriter writer)
        {
            Contributed++;
            writer.WriteString("raw", "trusted");
        }
    }
}
