using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Testing;

namespace Semdis.Extensions.AI.Tests;

/// <summary>A setup that never caches says so once, with the remedy, at a level people see.</summary>
public sealed class NothingCachedWarningTests
{
    [Fact]
    public async Task Unset_temperature_warns_once_with_the_remedy()
    {
        using var rig = Rig.Create();

        await rig.SendAsync("q one", Rig.Opts(temperature: null));
        await rig.SendAsync("q two", Rig.Opts(temperature: null));

        FakeLogRecord warning = Assert.Single(rig.Logs.GetSnapshot(), r => r.Level == LogLevel.Warning);
        Assert.Contains("temperature_unset", warning.Message, StringComparison.Ordinal);
        Assert.Contains("ChatOptions.Temperature", warning.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Conversation_id_in_the_response_warns_once_with_the_remedy()
    {
        using var rig = Rig.Create();
        rig.Inner.Respond = _ => new ChatResponse(new ChatMessage(ChatRole.Assistant, "a")) { FinishReason = ChatFinishReason.Stop, ConversationId = "c" };

        await rig.SendAsync("q one");
        await rig.SendAsync("q two");

        FakeLogRecord warning = Assert.Single(rig.Logs.GetSnapshot(), r => r.Level == LogLevel.Warning);
        Assert.Contains("conversation_id", warning.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Bypass_by_design_does_not_warn()
    {
        using var rig = Rig.Create();
        ChatOptions options = Rig.Opts();
        options.Tools = [new HostedWebSearchTool()];

        await rig.SendAsync("q one", options);
        ChatOptions stateful = Rig.Opts();
        stateful.ConversationId = "c";
        await rig.SendAsync("q two", stateful);

        Assert.DoesNotContain(rig.Logs.GetSnapshot(), r => r.Level == LogLevel.Warning);
    }
}
