using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;

namespace Semdis.Extensions.AI.Tests;

public sealed class ApiHardeningTests
{
    private static readonly SemdisChatOptions s_options = new();

    [Fact]
    public void Extension_methods_reject_null_arguments()
    {
        var builder = new ChatClientBuilder(new CountingChatClient());
        new Obs().OnOutcome(default);
        ISemdisCache cache = SemdisCache.Create("hard", b => b.Configure(o => o.SimilarityThreshold = 0.9f).UseEmbeddingGenerator(new FakeEmbeddingGenerator()));

        Assert.Throws<ArgumentNullException>(() => SemdisChatClientBuilderExtensions.UseSemdis(null!));
        Assert.Throws<ArgumentNullException>(() => SemdisChatClientBuilderExtensions.UseSemdis(null!, "x"));
        Assert.ThrowsAny<ArgumentException>(() => builder.UseSemdis((string)null!));
        Assert.ThrowsAny<ArgumentException>(() => builder.UseSemdis(" "));
        Assert.Throws<ArgumentNullException>(() => builder.UseSemdis((ISemdisCache)null!, _ => { }));
        Assert.Throws<ArgumentNullException>(() => builder.UseSemdis(cache, null!));
        Assert.Throws<ArgumentNullException>(() => SemdisChatServiceCollectionExtensions.AddSemdisChat(null!, "x"));
        Assert.ThrowsAny<ArgumentException>(() => new ServiceCollection().AddSemdisChat(null!));
        Assert.Throws<ArgumentNullException>(() => SemdisChatServiceCollectionExtensions.AddSemdisOutcomeObserver<Obs>(null!));
    }

    [Fact]
    public void Builder_methods_reject_null_arguments()
    {
        var b = new SemdisChatBuilder("c");

        Assert.ThrowsAny<ArgumentException>(() => new SemdisChatBuilder(" "));
        Assert.Throws<ArgumentNullException>(() => b.Configure(null!));
        Assert.Throws<ArgumentNullException>(() => b.UseScopeResolver((ISemdisChatScopeResolver)null!));
        Assert.Throws<ArgumentNullException>(() => b.UseScopeResolver((Func<IServiceProvider, ISemdisChatScopeResolver>)null!));
        Assert.Throws<ArgumentNullException>(() => b.UseScopeResolver((Func<ChatRequestView, CancellationToken, ValueTask<ChatScopeResolution>>)null!));
        Assert.Throws<ArgumentNullException>(() => b.AddBypassRule(null!));
        Assert.Throws<ArgumentNullException>(() => b.ReplaceEligibilityPolicy(null!));
        Assert.Throws<ArgumentNullException>(() => b.AddProviderAdapter(null!));
        Assert.Throws<ArgumentNullException>(() => b.UseFingerprinter(null!));
        Assert.Throws<ArgumentNullException>(() => b.AddFingerprintContributor(null!));
        Assert.Throws<ArgumentNullException>(() => b.UseAdmissionPolicy(null!));
        Assert.Throws<ArgumentNullException>(() => b.AddObserver(null!));
        Assert.Throws<ArgumentNullException>(() => b.UseTimeProvider(null!));
        Assert.ThrowsAny<ArgumentException>(() => b.UseSingleTenantScope(" ", "r"));
        Assert.ThrowsAny<ArgumentException>(() => b.UseSingleTenantScope("a", ""));
        Assert.ThrowsAny<ArgumentException>(() => b.OptionsName = " ");
    }

    [Fact]
    public async Task Core_types_reject_null_arguments()
    {
        var view = new ChatRequestView("c", [new ChatMessage(ChatRole.User, "q")], null, null, false, s_options);
        var policy = new DefaultChatEligibilityPolicy();
        var fingerprinter = new Sha256ChatRequestFingerprinter();

        Assert.Throws<ArgumentNullException>(() => policy.Evaluate(null!, s_options));
        Assert.Throws<ArgumentNullException>(() => policy.Evaluate(view, null!));
        Assert.Throws<ArgumentNullException>(() => fingerprinter.TryCompute(null!, default, out _));
        Assert.Throws<ArgumentNullException>(() => DefaultChatAdmissionPolicy.Instance.Evaluate(default, null!));
        Assert.Throws<ArgumentNullException>(() => new ChatRequestView(null!, [], null, null, false, s_options));
        Assert.Throws<ArgumentNullException>(() => new ChatRequestView("c", null!, null, null, false, s_options));
        Assert.Throws<ArgumentNullException>(() => new ChatRequestView("c", [], null, null, false, null!));
        Assert.Throws<ArgumentNullException>(() => new SemdisChatOptionsValidator().Validate("c", null!));
        Assert.ThrowsAny<ArgumentException>(() => new SingleTenantScopeResolver("", "r"));

        using var rig = Rig.Create();
        await Assert.ThrowsAsync<ArgumentNullException>(() => rig.Client.GetResponseAsync(null!, null, TestContext.Current.CancellationToken));
        Assert.Throws<ArgumentNullException>(() => rig.Client.GetStreamingResponseAsync(null!, null, TestContext.Current.CancellationToken));
        Assert.Throws<ArgumentNullException>(() => new SemdisChatClient(new CountingChatClient(), null!, new SemdisChatDependenciesBuilder(rig).Create()));
        Assert.Throws<ArgumentNullException>(() => new SemdisChatClient(new CountingChatClient(), rig.Cache, null!));
    }

    [Fact]
    public void Reasons_and_resolutions_have_sane_defaults()
    {
        Assert.False(default(ChatScopeResolution).IsResolved);
        Assert.Equal("mode_bypass", BypassReason.ModeBypass.ToString());
        Assert.Equal("anonymous", ChatScopeResolution.Unresolved("anonymous").UnresolvedReason);
        Assert.True(ChatScopeResolution.Resolved("t", "a", "r").IsResolved);
        Assert.False(ChatAdmissionDecision.Reject("x").Admit);
        Assert.True(ChatAdmissionDecision.Allow.Admit);
    }

    private sealed class Obs : ISemdisChatObserver
    {
        public void OnOutcome(in ChatCacheOutcome outcome)
        {
        }
    }
}
