using Microsoft.Extensions.AI;

namespace Semdis.Extensions.AI.Tests;

/// <summary>A wrong cached answer can be removed through the handle on the outcome.</summary>
public sealed class EntryRemovalTests
{
    private const string Q = "how long do refunds take";

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(false, true, false)]
    [InlineData(false, false, true)]
    [InlineData(true, false, false)]
    [InlineData(true, true, false)]
    [InlineData(true, false, true)]
    public async Task Removing_an_answer_through_its_handle_makes_the_next_request_fresh(bool removeAfterHit, bool streaming, bool degraded)
    {
        using var rig = Rig.Create(o => o.Mode = SemdisChatMode.Serve, opaque: degraded);

        async Task<string> Ask() => streaming
            ? (await rig.StreamAsync(Q)).ToChatResponse().Text
            : (await rig.SendAsync(Q)).Text;

        Assert.Equal("answer 1", await Ask()); // the wrong answer
        ChatEntryHandle stored = Assert.IsType<ChatEntryHandle>(rig.Observer.Outcomes[0].StoredEntry);
        Assert.Null(rig.Observer.Outcomes[0].MatchedEntry);
        ChatEntryHandle handle = stored;
        if (removeAfterHit)
        {
            Assert.Equal("answer 1", await Ask());
            ChatCacheOutcome hit = rig.Observer.Outcomes[1];
            handle = Assert.IsType<ChatEntryHandle>(hit.MatchedEntry);
            Assert.Equal(hit.MatchedEntryId, handle.EntryId);
            Assert.Equal(stored.EntryId, handle.EntryId);
            Assert.Null(hit.StoredEntry);
        }

        Assert.True(await handle.RemoveAsync(TestContext.Current.CancellationToken));

        Assert.Equal("answer 2", await Ask());
        Assert.False(await handle.RemoveAsync(TestContext.Current.CancellationToken));
    }
}
