using Microsoft.Extensions.AI;

namespace Semdis.Extensions.AI.Tests;

/// <summary>An adapter can vouch for options properties Semdis does not know. Anything it does not vouch for still bypasses.</summary>
public sealed class VouchedOptionsTests
{
    [Theory]
    [InlineData(true, true, true, 1)]
    [InlineData(true, true, false, 2)] // one of the two set properties has no voucher
    [InlineData(false, true, true, 2)] // the adapter is for another client
    public async Task Unknown_options_are_cached_only_when_an_adapter_vouches_for_each(bool applies, bool vouchesPersona, bool vouchesDepth, int providerCalls)
    {
        var adapter = new Voucher(applies, [.. vouchesPersona ? ["Persona"] : Array.Empty<string>(), .. vouchesDepth ? ["Depth"] : Array.Empty<string>()]);
        using var rig = Rig.Serve(builder: b => b.AddProviderAdapter(adapter));
        var options = new ExtendedOptions { Temperature = 0f, Persona = "pirate", Depth = 2 };

        await rig.SendAsync("how do i return an item", options);
        await rig.SendAsync("how do i return an item", options);

        Assert.Equal(providerCalls, rig.Inner.Calls);
    }

    private sealed class Voucher(bool applies, string[] names) : IChatProviderAdapter
    {
        public string Name => "voucher";

        public bool AppliesTo(ChatClientMetadata? metadata) => applies;

        public bool TrustsAdditionalProperty(string key) => false;

        public bool TrustsRawRepresentationFactory(ChatOptions options) => false;

        public bool TrustsOptionsProperty(ChatOptions options, string propertyName) => names.Contains(propertyName);

        public void Contribute(ChatRequestView request, IFingerprintWriter writer)
        {
            var options = (ExtendedOptions)request.Options!;
            writer.WriteString("persona", options.Persona);
            writer.WriteInt64("depth", options.Depth);
        }
    }
}
