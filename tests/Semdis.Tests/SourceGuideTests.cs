using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Semdis.Tests;

/// <summary>The settings shown in the guide <c>docs/guides/source-caching.md</c> do what it says about them.</summary>
public sealed partial class SourceGuideTests
{
    [Theory]
    [InlineData("Ids", "returns.md 7 - - - 0 []")]
    [InlineData("References", "returns.md 7 https://kb.test/returns Returns - 1 [page]")]
    [InlineData("Passages", "returns.md 7 https://kb.test/returns Returns Portal 1 [page]")]
    [InlineData("None", "nothing")]
    public async Task Example_Saves_What_The_Guide_Says(string save, string expected)
    {
        var settings = new Dictionary<string, string?>(StringComparer.Ordinal);
        using JsonDocument example = JsonDocument.Parse(Examples().Single(json => json.Contains($"\"Save\": \"{save}\"", StringComparison.Ordinal)));
        Flatten(example.RootElement, string.Empty, settings);
        using ServiceProvider services = CoverageHelpers.Build(s =>
        {
            s.AddSingleton<IEmbeddingGenerator<string, Embedding<float>>>(new FakeEmbeddingGenerator());
            s.AddSemdis(new ConfigurationBuilder().AddInMemoryCollection(settings).Build().GetSection("Semdis")).AddCache("support");
        });
        ISemdisScopedCache cache = services.GetRequiredKeyedService<ISemdisCache>("support").ForScope(new SemdisScope { TenantId = "t", AuthorizationScope = "a", KnowledgeRevision = "1", RequestContext = "c" });
        JsonElement value = JsonSerializer.SerializeToElement(1);
        var source = new CachedSource("returns.md")
        {
            Version = "7",
            Uri = "https://kb.test/returns",
            Title = "Returns",
            Passage = "Portal",
            Citations = [new CachedSourceSpan(0, 3)],
            Metadata = new Dictionary<string, JsonElement> { ["page"] = value, ["salary"] = value },
        };

        await cache.SetAsync("q", new CachedResponse("answer", [source]), cancellationToken: TestContext.Current.CancellationToken);

        CachedSource? saved = (await cache.GetAsync("q", TestContext.Current.CancellationToken)).Entry!.Response.Sources.SingleOrDefault();
        Assert.Equal(expected, saved is null ? "nothing" : $"{saved.Id} {saved.Version} {saved.Uri ?? "-"} {saved.Title ?? "-"} {saved.Passage ?? "-"} {saved.Citations.Count} [{string.Join(",", saved.Metadata.Keys)}]");
    }

    private static IEnumerable<string> Examples()
    {
        string? root = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(root!, "Semdis.slnx")))
        {
            root = Path.GetDirectoryName(root);
        }

        return JsonBlock().Matches(File.ReadAllText(Path.Combine(root!, "docs", "guides", "source-caching.md")).ReplaceLineEndings("\n")).Select(match => match.Groups["json"].Value);
    }

    private static void Flatten(JsonElement element, string path, Dictionary<string, string?> into)
    {
        IEnumerable<(string Key, JsonElement Value)> children = element.ValueKind switch
        {
            JsonValueKind.Object => element.EnumerateObject().Select(property => (property.Name, property.Value)),
            JsonValueKind.Array => element.EnumerateArray().Select((item, index) => (index.ToString(System.Globalization.CultureInfo.InvariantCulture), item)),
            _ => [],
        };
        if (element.ValueKind is not (JsonValueKind.Object or JsonValueKind.Array))
        {
            into[path] = element.ToString();
        }

        foreach ((string key, JsonElement value) in children)
        {
            Flatten(value, path.Length == 0 ? key : path + ":" + key, into);
        }
    }

    [GeneratedRegex("```json\n(?<json>.*?)```", RegexOptions.Singleline | RegexOptions.ExplicitCapture, matchTimeoutMilliseconds: 1000)]
    private static partial Regex JsonBlock();
}
