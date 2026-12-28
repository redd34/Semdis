using System.Globalization;
using System.Text.Json;
using Microsoft.Extensions.AI;

namespace Semdis.Extensions.AI.Tests;

public sealed class ChatFingerprintTests
{
    private static readonly EmbedderIdentity s_embedder = new("fake-8d", 8);

    public static TheoryData<string> Sensitive =>
    [
        "provider", "endpoint_host", "endpoint_port", "endpoint_path", "model_option", "model_default", "instructions", "system_message",
        "system_added", "developer_message", "format_json", "format_text", "format_schema", "schema_changed", "temperature", "topP", "topK",
        "maxTokens", "frequency", "presence", "seed", "stop", "trusted_value", "contributor_value", "salt", "provider_override", "user_author",
        "schema_name", "tools_present",
    ];

    public static TheoryData<string> Insensitive => ["stop_order", "schema_key_order", "endpoint_query", "endpoint_userinfo", "question_text", "conversation_id", "endpoint_host_case"];

    [Fact]
    public void Golden_vector_stable()
    {
        // These literals pin the canonical encoding across restarts, machines and operating systems. A change here means the fingerprint version must change.
        Context two = Baseline();
        two.Options.Instructions = "Answer briefly.";
        two.Messages.Insert(0, new ChatMessage(ChatRole.System, "You are a helpful assistant."));
        Context three = Baseline();
        three.Options.ResponseFormat = ChatResponseFormat.ForJsonSchema(JsonDocument.Parse("""{"type":"object","properties":{"a":{"type":"string"}}}""").RootElement, "answer", "An answer");
        three.Options.StopSequences = ["END", "STOP"];
        three.Options.Seed = 7;
        Assert.Equal("chatctx-v2:c0402d395dbb3783e44e852b64606278bae941cbf81a45a63162a5b8d1f1dfb3", Compute(Baseline()));
        Assert.Equal("chatctx-v2:456bd0f66bfc5d107d0a0ac974cb9d2c3a15d060b75baa9fa359e5c33f3956ed", Compute(two));
        Assert.Equal("chatctx-v2:9429855131f5c60b9e8550075f10e768d7faa8346c658a97022a70e7748f04dc", Compute(three));
    }

    [Fact]
    public void Message_position_of_a_system_message_changes_the_fingerprint()
    {
        Context first = Baseline();
        first.Messages.Insert(0, new ChatMessage(ChatRole.System, "Be brief."));
        Context last = Baseline();
        last.Messages.Add(new ChatMessage(ChatRole.System, "Be brief."));
        Context both = Baseline();
        both.Messages.Insert(0, new ChatMessage(ChatRole.System, "Be brief."));
        both.Messages.Insert(0, new ChatMessage(ChatRole.System, "Be kind."));
        Context around = Baseline();
        around.Messages.Insert(0, new ChatMessage(ChatRole.System, "Be kind."));
        around.Messages.Add(new ChatMessage(ChatRole.System, "Be brief."));

        Assert.NotEqual(Compute(first), Compute(last));
        Assert.NotEqual(Compute(both), Compute(around));
    }

    [Fact]
    public void Value_is_prefixed_hex_and_deterministic()
    {
        string value = Compute(Baseline());
        Assert.Matches("^chatctx-v2:[0-9a-f]{64}$", value);
        Assert.Equal(value, Compute(Baseline()));
    }

    [Fact]
    public void Culture_invariant()
    {
        Context reference = Baseline();
        reference.Options.Temperature = 0.25f;
        reference.Options.TopP = 0.95f;
        string expected = Compute(reference);
        CultureInfo original = CultureInfo.CurrentCulture;
        try
        {
            foreach (string culture in new[] { "tr-TR", "de-DE" })
            {
                CultureInfo.CurrentCulture = new CultureInfo(culture);
                Context context = Baseline();
                context.Options.Temperature = 0.25f;
                context.Options.TopP = 0.95f;
                Assert.Equal(expected, Compute(context));
            }
        }
        finally
        {
            CultureInfo.CurrentCulture = original;
        }
    }

    [Theory]
    [MemberData(nameof(Sensitive))]
    public void Each_input_changes_the_fingerprint(string key)
    {
        string baseline = Compute(Baseline());
        Context context = Baseline();
        Mutate(key, context);
        Assert.NotEqual(baseline, Compute(context));
    }

    [Theory]
    [MemberData(nameof(Insensitive))]
    public void Irrelevant_inputs_do_not_change_the_fingerprint(string key)
    {
        Context a = Baseline();
        Context b = Baseline();
        if (key is "stop_order")
        {
            a.Options.StopSequences = ["a", "b"];
            b.Options.StopSequences = ["b", "a"];
        }
        else if (key is "schema_key_order")
        {
            a.Options.ResponseFormat = ChatResponseFormat.ForJsonSchema(JsonDocument.Parse("""{"type":"object","properties":{"a":1,"b":2}}""").RootElement, "n");
            b.Options.ResponseFormat = ChatResponseFormat.ForJsonSchema(JsonDocument.Parse("""{"properties":{"b":2,"a":1},"type":"object"}""").RootElement, "n");
        }
        else
        {
            Mutate(key, b);
        }

        Assert.Equal(Compute(a), Compute(b));
    }

    [Fact]
    public void Field_boundaries_cannot_collide()
    {
        Context a = Baseline();
        a.Options.StopSequences = ["ab", "c"];
        Context b = Baseline();
        b.Options.StopSequences = ["a", "bc"];
        Assert.NotEqual(Compute(a), Compute(b));

        Context c = Baseline();
        c.Options.Instructions = "ab";
        c.Settings.FingerprintSalt = "c";
        Context d = Baseline();
        d.Options.Instructions = "a";
        d.Settings.FingerprintSalt = "bc";
        Assert.NotEqual(Compute(c), Compute(d));
    }

    [Fact]
    public void Null_vs_empty_vs_zero_distinct()
    {
        Context none = Baseline();
        none.Options.Instructions = null;
        Context empty = Baseline();
        empty.Options.Instructions = string.Empty;
        Assert.NotEqual(Compute(none), Compute(empty));

        Context unset = Baseline();
        unset.Options.Temperature = null;
        Context zero = Baseline();
        zero.Options.Temperature = 0f;
        Assert.NotEqual(Compute(unset), Compute(zero));
    }

    [Fact]
    public void Negative_zero_equals_zero()
    {
        Context a = Baseline();
        a.Options.Temperature = 0f;
        Context b = Baseline();
        b.Options.Temperature = -0f;
        Assert.Equal(Compute(a), Compute(b));
    }

    [Theory]
    [InlineData("nan")]
    [InlineData("infinity")]
    [InlineData("surrogate")]
    [InlineData("surrogate_question_irrelevant_but_system")]
    public void Non_finite_numbers_and_unpaired_surrogates_make_the_fingerprint_unavailable(string kind)
    {
        Context context = Baseline();
        switch (kind)
        {
            case "nan":
                context.Options.TopP = float.NaN;
                break;
            case "infinity":
                context.Options.FrequencyPenalty = float.PositiveInfinity;
                break;
            case "surrogate":
                context.Options.Instructions = "bad\uD800";
                break;
            default:
                context.Messages.Insert(0, new ChatMessage(ChatRole.System, "x\uDC00"));
                break;
        }

        Assert.False(Try(context, out _));
    }

    [Fact]
    public void Each_reasoning_setting_has_its_own_fingerprint()
    {
        ReasoningOptions?[] settings =
        [
            null,
            new ReasoningOptions(),
            new ReasoningOptions { Effort = ReasoningEffort.Low },
            new ReasoningOptions { Effort = ReasoningEffort.High },
            new ReasoningOptions { Effort = ReasoningEffort.Low, Output = ReasoningOutput.Summary },
        ];

        string[] fingerprints = [.. settings.Select(reasoning =>
        {
            Context context = Baseline();
            context.Options.Reasoning = reasoning;
            return Compute(context);
        })];

        Assert.Equal(settings.Length, fingerprints.Distinct(StringComparer.Ordinal).Count());
    }

    [Fact]
    public void ReasoningOptions_has_only_the_properties_the_fingerprint_writes()
    {
        // A new property makes requests that set it bypass. Write it into the fingerprint, then list it here.
        Assert.Equal(["Effort", "Output"], typeof(ReasoningOptions).GetProperties().Select(p => p.Name).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task A_request_with_reasoning_hits_only_an_answer_of_the_same_effort()
    {
        using var rig = Rig.Create();

        foreach (ReasoningEffort effort in new[] { ReasoningEffort.High, ReasoningEffort.High, ReasoningEffort.Low })
        {
            await rig.SendAsync("how do i return an item", new ChatOptions { Temperature = 0f, Reasoning = new ReasoningOptions { Effort = effort } });
        }

        Assert.Equal([ChatOutcomeKind.WouldMiss, ChatOutcomeKind.WouldHitExact, ChatOutcomeKind.WouldMiss], rig.Observer.Outcomes.Select(o => o.Kind));
    }

    [Fact]
    public void ChatOptions_public_property_list_matches_known_list()
    {
        // A new ChatOptions property in a Microsoft.Extensions.AI bump must be a conscious fingerprint decision: hash it, or bypass on it, then list it here.
        string[] known =
        [
            "AdditionalProperties", "AllowBackgroundResponses", "AllowMultipleToolCalls", "ContinuationToken", "ConversationId", "FrequencyPenalty", "Instructions",
            "MaxOutputTokens", "ModelId", "PresencePenalty", "RawRepresentationFactory", "Reasoning", "ResponseFormat", "Seed", "StopSequences", "Temperature", "ToolMode", "Tools", "TopK", "TopP",
        ];
        string[] actual = [.. typeof(ChatOptions).GetProperties().Select(p => p.Name).Order(StringComparer.Ordinal)];
        Assert.Equal(known.Order(StringComparer.Ordinal), actual);
        Assert.Equal(known.Order(StringComparer.Ordinal), ChatOptionsProperties.Default.Known.Order(StringComparer.Ordinal));
    }

    [Fact]
    public void Options_property_unknown_to_semdis_bypasses_when_set()
    {
        var options = new ExtendedOptions { Temperature = 0f, Persona = "x" };
        var view = new ChatRequestView("c", [new ChatMessage(ChatRole.User, "q")], options, new ChatClientMetadata("p", null, "m"), false, new SemdisChatOptions());
        Assert.Equal(BypassReason.UnknownOptions, new DefaultChatEligibilityPolicy().Evaluate(view, view.Settings));
    }

    [Fact]
    public void Embedder_identity_is_part_of_the_scope_not_the_hash()
    {
        string value = Compute(Baseline());
        var scope = new SemdisScope { TenantId = "t", AuthorizationScope = "a", KnowledgeRevision = "r", RequestContext = value };
        Assert.NotEqual(scope.Bind(new EmbedderIdentity("model-a", 8)), scope.Bind(new EmbedderIdentity("model-b", 8)));
        Assert.NotEqual(scope.Bind(new EmbedderIdentity("model-a", 8)), scope.Bind(new EmbedderIdentity("model-a", 16)));
    }

    [Fact]
    public void Duplicate_contributor_names_are_rejected()
    {
        Assert.Throws<ArgumentException>(() => new Sha256ChatRequestFingerprinter([new Contributor("a", "1"), new Contributor("a", "2")]));
    }

    [Fact]
    public void A_contributor_writing_a_tag_twice_fails_safe()
    {
        Context context = Baseline();
        context.Contributors.Add(new DoubleWriter());
        Assert.Throws<InvalidOperationException>(() => Try(context, out _));
    }

    private static string Compute(Context context)
    {
        Assert.True(Try(context, out ChatFingerprint fingerprint));
        return fingerprint.Value;
    }

    private static bool Try(Context context, out ChatFingerprint fingerprint)
    {
        var view = new ChatRequestView("c", context.Messages, context.Options, context.Meta, isStreaming: false, context.Settings);
        return new Sha256ChatRequestFingerprinter(context.Contributors).TryCompute(view, s_embedder, out fingerprint);
    }

    private static Context Baseline() => new()
    {
        Messages = [new ChatMessage(ChatRole.User, "how do i return an item")],
        Options = new ChatOptions { Temperature = 0f },
        Meta = new ChatClientMetadata("provider-a", new Uri("https://api.example.test:443/v1/chat"), "model-a"),
        Settings = new SemdisChatOptions(),
        Contributors = [new Contributor("c1", "v1")],
    };

    private static void Mutate(string key, Context c)
    {
        switch (key)
        {
            case "provider":
                c.Meta = new ChatClientMetadata("provider-b", c.Meta!.ProviderUri, c.Meta.DefaultModelId);
                break;
            case "provider_override":
                c.Settings.ProviderIdentityOverride = "override";
                break;
            case "endpoint_host":
                c.Meta = new ChatClientMetadata("provider-a", new Uri("https://other.example.test:443/v1/chat"), "model-a");
                break;
            case "endpoint_host_case":
                c.Meta = new ChatClientMetadata("provider-a", new Uri("https://API.Example.Test:443/v1/chat"), "model-a");
                break;
            case "endpoint_port":
                c.Meta = new ChatClientMetadata("provider-a", new Uri("https://api.example.test:8443/v1/chat"), "model-a");
                break;
            case "endpoint_path":
                c.Meta = new ChatClientMetadata("provider-a", new Uri("https://api.example.test:443/v2/chat"), "model-a");
                break;
            case "endpoint_query":
                c.Meta = new ChatClientMetadata("provider-a", new Uri("https://api.example.test:443/v1/chat?api-version=2025"), "model-a");
                break;
            case "endpoint_userinfo":
                c.Meta = new ChatClientMetadata("provider-a", new Uri("https://user:secret@api.example.test:443/v1/chat"), "model-a");
                break;
            case "model_option":
                c.Options.ModelId = "model-z";
                break;
            case "model_default":
                c.Meta = new ChatClientMetadata("provider-a", c.Meta!.ProviderUri, "model-b");
                break;
            case "instructions":
                c.Options.Instructions = "Be terse.";
                break;
            case "system_message":
                c.Messages.Insert(0, new ChatMessage(ChatRole.System, "A"));
                break;
            case "system_added":
                c.Messages.Insert(0, new ChatMessage(ChatRole.System, "A"));
                c.Messages.Insert(0, new ChatMessage(ChatRole.System, "B"));
                break;
            case "developer_message":
                c.Messages.Insert(0, new ChatMessage(new ChatRole("developer"), "A"));
                break;
            case "format_json":
                c.Options.ResponseFormat = ChatResponseFormat.Json;
                break;
            case "format_text":
                c.Options.ResponseFormat = ChatResponseFormat.Text;
                break;
            case "format_schema":
                c.Options.ResponseFormat = ChatResponseFormat.ForJsonSchema(JsonDocument.Parse("""{"type":"object"}""").RootElement, "n");
                break;
            case "schema_changed":
                c.Options.ResponseFormat = ChatResponseFormat.ForJsonSchema(JsonDocument.Parse("""{"type":"array"}""").RootElement, "n");
                break;
            case "schema_name":
                c.Options.ResponseFormat = ChatResponseFormat.ForJsonSchema(JsonDocument.Parse("""{"type":"object"}""").RootElement, "other");
                break;
            case "temperature":
                c.Options.Temperature = 0.1f;
                break;
            case "topP":
                c.Options.TopP = 0.9f;
                break;
            case "topK":
                c.Options.TopK = 5;
                break;
            case "maxTokens":
                c.Options.MaxOutputTokens = 100;
                break;
            case "frequency":
                c.Options.FrequencyPenalty = 0.5f;
                break;
            case "presence":
                c.Options.PresencePenalty = 0.5f;
                break;
            case "seed":
                c.Options.Seed = 42;
                break;
            case "stop":
                c.Options.StopSequences = ["END"];
                break;
            case "trusted_value":
                c.Settings.TrustedAdditionalProperties.Add("tier");
                c.Options.AdditionalProperties = new AdditionalPropertiesDictionary { ["tier"] = "gold" };
                break;
            case "contributor_value":
                c.Contributors[0] = new Contributor("c1", "v2");
                break;
            case "salt":
                c.Settings.FingerprintSalt = "prompt-v2";
                break;
            case "user_author":
                c.Messages[^1].AuthorName = "alice";
                break;
            case "tools_present":
                c.Options.Tools = [AIFunctionFactory.Create(() => 1, "f")];
                break;
            case "question_text":
                c.Messages[^1] = new ChatMessage(ChatRole.User, "a completely different question");
                break;
            case "conversation_id":
                c.Options.ConversationId = "conv";
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(key), key, null);
        }
    }

    private sealed class Context
    {
        public required List<ChatMessage> Messages { get; init; }

        public required ChatOptions Options { get; init; }

        public ChatClientMetadata? Meta { get; set; }

        public required SemdisChatOptions Settings { get; init; }

        public required List<IFingerprintContributor> Contributors { get; init; }
    }

    private sealed class Contributor(string name, string value) : IFingerprintContributor
    {
        public string Name => name;

        public void Contribute(ChatRequestView request, IFingerprintWriter writer) => writer.WriteString("v", value);
    }

    private sealed class DoubleWriter : IFingerprintContributor
    {
        public string Name => "double";

        public void Contribute(ChatRequestView request, IFingerprintWriter writer)
        {
            writer.WriteString("v", "1");
            writer.WriteString("v", "2");
        }
    }
}
