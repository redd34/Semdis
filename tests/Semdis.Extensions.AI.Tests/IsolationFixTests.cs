using Microsoft.Extensions.AI;

namespace Semdis.Extensions.AI.Tests;

public sealed class IsolationFixTests
{
    private static readonly EmbedderIdentity s_embedder = new("fake-8d", 8);

    [Fact]
    public void Message_raw_representation_bypasses()
    {
        var message = new ChatMessage(ChatRole.User, "q") { RawRepresentation = new object() };
        Assert.Equal(BypassReason.RawRepresentation, Evaluate([message]));
    }

    [Fact]
    public void Content_raw_representation_bypasses()
    {
        var message = new ChatMessage(ChatRole.User, [new TextContent("q") { RawRepresentation = new object() }]);
        Assert.Equal(BypassReason.RawRepresentation, Evaluate([message]));
    }

    [Fact]
    public void Content_additional_properties_bypass_unless_trusted()
    {
        var content = new TextContent("q") { AdditionalProperties = new AdditionalPropertiesDictionary { ["cache_control"] = "x" } };
        var messages = new List<ChatMessage> { new(ChatRole.User, [content]) };
        Assert.Equal(BypassReason.UnknownProperties, Evaluate(messages));
        var settings = new SemdisChatOptions();
        settings.TrustedAdditionalProperties.Add("cache_control");
        Assert.Null(Evaluate(messages, settings));
    }

    [Fact]
    public void Trusting_adapter_vouches_for_raw_representation()
    {
        var message = new ChatMessage(ChatRole.User, "q") { RawRepresentation = "native" };
        var view = new ChatRequestView("c", [message], new ChatOptions { Temperature = 0f }, new ChatClientMetadata("p", null, "m"), false, new SemdisChatOptions());
        Assert.Equal(BypassReason.RawRepresentation, new DefaultChatEligibilityPolicy().Evaluate(view, view.Settings));
        var policy = new DefaultChatEligibilityPolicy(adapters: [new RawAdapter()]);
        Assert.Null(policy.Evaluate(view, view.Settings));
    }

    [Fact]
    public void Content_level_trusted_value_is_hashed()
    {
        string a = Compute(Ctx(settings => settings.TrustedAdditionalProperties.Add("k"), [Msg("q", ("k", "1"))]));
        string b = Compute(Ctx(settings => settings.TrustedAdditionalProperties.Add("k"), [Msg("q", ("k", "2"))]));
        Assert.NotEqual(a, b);
    }

    [Fact]
    public void Conversation_id_isolates_when_toggle_disabled()
    {
        string a = Compute(Ctx(s => s.Bypass.ConversationId = false, [new ChatMessage(ChatRole.User, "q")], new ChatOptions { Temperature = 0f, ConversationId = "t1" }));
        string b = Compute(Ctx(s => s.Bypass.ConversationId = false, [new ChatMessage(ChatRole.User, "q")], new ChatOptions { Temperature = 0f, ConversationId = "t2" }));
        string none = Compute(Ctx(s => s.Bypass.ConversationId = false, [new ChatMessage(ChatRole.User, "q")]));
        Assert.NotEqual(a, b);
        Assert.NotEqual(a, none);
    }

    [Fact]
    public void Background_and_continuation_isolate_when_toggle_disabled()
    {
        static string With(Action<ChatOptions> mutate)
        {
            var options = new ChatOptions { Temperature = 0f };
            mutate(options);
            return Compute(Ctx(s => s.Bypass.BackgroundResponses = false, [new ChatMessage(ChatRole.User, "q")], options));
        }

        string plain = With(_ => { });
        string background = With(o => o.AllowBackgroundResponses = true);
        string tokenA = With(o => o.ContinuationToken = new Token([1]));
        string tokenB = With(o => o.ContinuationToken = new Token([2]));
        Assert.Equal(4, new[] { plain, background, tokenA, tokenB }.Distinct().Count());
    }

    [Fact]
    public void Default_single_turn_encoding_is_unchanged_by_the_new_fields()
    {
        // The golden vectors in ChatFingerprintTests still pass: nothing new is written for a default request.
        string a = Compute(Ctx(_ => { }, [new ChatMessage(ChatRole.User, "q")]));
        string b = Compute(Ctx(s => { s.Bypass.ConversationId = false; s.Bypass.BackgroundResponses = false; }, [new ChatMessage(ChatRole.User, "q")]));
        Assert.Equal(a, b);
    }

    [Fact]
    public void History_is_injective_for_separator_characters()
    {
        string a = Compute(History(new ChatMessage(ChatRole.Assistant, "x\u0002t:y"), new ChatMessage(ChatRole.User, "q")));
        List<ChatMessage> split = [new(ChatRole.Assistant, "x"), new(ChatRole.Assistant, "y"), new(ChatRole.User, "q")];
        string b = Compute(Ctx(MultiTurnOff, split));
        Assert.NotEqual(a, b);
        string c = Compute(History(new ChatMessage(ChatRole.Assistant, "a\u0001b"), new ChatMessage(ChatRole.User, "q")));
        string d = Compute(History(new ChatMessage(ChatRole.Assistant, "a\u0001b") { AuthorName = "z" }, new ChatMessage(ChatRole.User, "q")));
        Assert.NotEqual(c, d);
    }

    [Fact]
    public void History_hashes_tool_arguments_results_and_file_ids()
    {
        static ChatMessage Call(string arg) => new(ChatRole.Assistant, [new FunctionCallContent("id", "f", new Dictionary<string, object?> { ["a"] = arg })]);
        static ChatMessage Result(string value) => new(ChatRole.Tool, [new FunctionResultContent("id", value)]);
        static ChatMessage File(string id) => new(ChatRole.User, [new HostedFileContent(id)]);
        Assert.NotEqual(Compute(History(Call("1"), new ChatMessage(ChatRole.User, "q"))), Compute(History(Call("2"), new ChatMessage(ChatRole.User, "q"))));
        Assert.NotEqual(Compute(History(Result("1"), new ChatMessage(ChatRole.User, "q"))), Compute(History(Result("2"), new ChatMessage(ChatRole.User, "q"))));
        Assert.NotEqual(Compute(History(File("f1"), new ChatMessage(ChatRole.User, "q"))), Compute(History(File("f2"), new ChatMessage(ChatRole.User, "q"))));
    }

    [Fact]
    public void History_roles_are_part_of_the_hash()
    {
        Assert.NotEqual(
            Compute(History(new ChatMessage(ChatRole.Assistant, "a"), new ChatMessage(ChatRole.User, "q"))),
            Compute(History(new ChatMessage(ChatRole.User, "a"), new ChatMessage(ChatRole.User, "q"))));
    }

    [Fact]
    public void System_non_text_content_is_hashed_and_unknown_content_is_unavailable()
    {
        static Context Sys(string id) => Ctx(s => s.Bypass.NonTextContent = false, [new ChatMessage(ChatRole.System, [new HostedFileContent(id)]), new ChatMessage(ChatRole.User, "q")]);
        Assert.NotEqual(Compute(Sys("a")), Compute(Sys("b")));
        Context unknown = Ctx(s => s.Bypass.NonTextContent = false, [new ChatMessage(ChatRole.User, [new TextContent("q"), new UsageContent()])]);
        Assert.False(Try(unknown, out _));
    }

    [Fact]
    public void Tool_schemas_are_hashed_when_tools_toggle_disabled()
    {
        static Context WithTool(string schema)
        {
            var options = new ChatOptions { Temperature = 0f, Tools = [new SchemaTool(schema)] };
            return Ctx(s => s.Bypass.Tools = false, [new ChatMessage(ChatRole.User, "q")], options);
        }

        Assert.NotEqual(Compute(WithTool("""{"type":"object","properties":{"a":{"type":"string"}}}""")), Compute(WithTool("""{"type":"object","properties":{"b":{"type":"string"}}}""")));
    }

    [Fact]
    public void Trusted_message_properties_keep_which_message_carried_which_value()
    {
        static Context Two(string first, string second) => Ctx(MultiTurnOff, [Msg("a", ("k", first), role: ChatRole.Assistant), Msg("q", ("k", second))]);
        Assert.NotEqual(Compute(Two("1", "2")), Compute(Two("2", "1")));
        Context onlyLast = Ctx(MultiTurnOff, [new ChatMessage(ChatRole.Assistant, "a"), Msg("q", ("k", "2"))]);
        onlyLast.Settings.TrustedAdditionalProperties.Add("k");
        Assert.NotEqual(Compute(Two("2", "2")), Compute(onlyLast));
    }

    private static void MultiTurnOff(SemdisChatOptions settings)
    {
        settings.Bypass.MultiTurn = false;
        settings.TrustedAdditionalProperties.Add("k");
    }

    private static Context History(params ChatMessage[] messages) => Ctx(MultiTurnOff, [.. messages]);

    private static ChatMessage Msg(string text, (string, string) property, ChatRole? role = null)
    {
        var message = new ChatMessage(role ?? ChatRole.User, [new TextContent(text) { AdditionalProperties = new AdditionalPropertiesDictionary { [property.Item1] = property.Item2 } }]);
        message.AdditionalProperties = new AdditionalPropertiesDictionary { [property.Item1] = property.Item2 };

        return message;
    }

    private static Context Ctx(Action<SemdisChatOptions> configure, List<ChatMessage> messages, ChatOptions? options = null)
    {
        var settings = new SemdisChatOptions();
        configure(settings);
        return new Context(messages, options ?? new ChatOptions { Temperature = 0f }, settings);
    }

    private static BypassReason? Evaluate(List<ChatMessage> messages, SemdisChatOptions? settings = null)
    {
        settings ??= new SemdisChatOptions();
        var view = new ChatRequestView("c", messages, new ChatOptions { Temperature = 0f }, new ChatClientMetadata("p", null, "m"), false, settings);
        return new DefaultChatEligibilityPolicy().Evaluate(view, settings);
    }

    private static string Compute(Context context)
    {
        Assert.True(Try(context, out ChatFingerprint fingerprint));
        return fingerprint.Value;
    }

    private static bool Try(Context context, out ChatFingerprint fingerprint)
    {
        var view = new ChatRequestView("c", context.Messages, context.Options, new ChatClientMetadata("p", new Uri("https://x.test/"), "m"), false, context.Settings);
        return new Sha256ChatRequestFingerprinter().TryCompute(view, s_embedder, out fingerprint);
    }

    private sealed record Context(List<ChatMessage> Messages, ChatOptions Options, SemdisChatOptions Settings);

    private sealed class Token(byte[] bytes) : ResponseContinuationToken
    {
        public override ReadOnlyMemory<byte> ToBytes() => bytes;
    }

    private sealed class SchemaTool(string schema) : AIFunctionDeclaration
    {
        public override string Name => "tool";

        public override string Description => "desc";

        public override System.Text.Json.JsonElement JsonSchema { get; } = System.Text.Json.JsonDocument.Parse(schema).RootElement;
    }

    private sealed class RawAdapter : IChatProviderAdapter
    {
        public string Name => "raw";

        public void Contribute(ChatRequestView request, IFingerprintWriter writer) => writer.WriteString("raw", "native");

        public bool AppliesTo(ChatClientMetadata? metadata) => true;

        public bool TrustsAdditionalProperty(string key) => false;

        public bool TrustsRawRepresentationFactory(ChatOptions options) => false;

        public bool TrustsRawRepresentation(object rawRepresentation) => rawRepresentation is string;
    }
}
