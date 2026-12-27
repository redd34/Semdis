namespace Semdis.Architecture.Tests;

/// <summary>
/// What a new user copies from the docs must be code that the build compiles: the README quickstart is the whole <c>Program.cs</c> of the
/// quickstart sample, and the source policy of the guide is a file of the general sample.
/// </summary>
public sealed class ReadmeSampleTests
{
    [Fact]
    public void Readme_Quickstart_Is_The_Compiled_Sample()
    {
        string root = DocumentationLinkTests.FindRepositoryRoot();
        string readme = File.ReadAllText(Path.Combine(root, "README.md")).ReplaceLineEndings("\n");
        string sample = File.ReadAllText(Path.Combine(root, "samples", "Semdis.Quickstart", "Program.cs")).ReplaceLineEndings("\n");

        int heading = readme.IndexOf("## Quickstart", StringComparison.Ordinal);
        Assert.True(heading >= 0, "README.md has no Quickstart section.");
        const string open = "```csharp\n";
        int start = readme.IndexOf(open, heading, StringComparison.Ordinal) + open.Length;
        int end = readme.IndexOf("```", start, StringComparison.Ordinal);

        Assert.Equal(sample, readme[start..end]);
    }

    [Fact]
    public void Source_Policy_In_The_Guide_Is_The_Compiled_Sample()
    {
        string root = DocumentationLinkTests.FindRepositoryRoot();
        string guide = File.ReadAllText(Path.Combine(root, "docs", "guides", "source-caching.md")).ReplaceLineEndings("\n");
        string sample = File.ReadAllText(Path.Combine(root, "samples", "Semdis.Sample", "TrustedSourcesOnly.cs")).ReplaceLineEndings("\n");

        Assert.Contains("```csharp\n" + sample[sample.IndexOf("public class", StringComparison.Ordinal)..] + "```", guide, StringComparison.Ordinal);
    }
}
