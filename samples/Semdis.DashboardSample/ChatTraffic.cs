using Microsoft.Extensions.AI;
using Semdis.DashboardSample.Constants;

namespace Semdis.DashboardSample;

/// <summary>Sends made-up questions through the chat client, which answers repeated ones from the cache.</summary>
public class ChatTraffic(IChatClient client) : BackgroundService
{
    private static readonly ChatOptions s_options = new() { Temperature = 0 }; // without a temperature, Semdis does not cache a request

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            await client.GetResponseAsync(MadeUpQuestions.Next(), s_options, stoppingToken).ConfigureAwait(false);
            await Task.Delay(MadeUpQuestions.Between(0, SampleConstants.Traffic.ChatDelayMilliseconds), stoppingToken).ConfigureAwait(false);
        }
    }
}
