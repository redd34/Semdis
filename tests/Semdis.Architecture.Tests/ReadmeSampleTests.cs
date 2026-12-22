namespace Semdis.Architecture.Tests;

/// <summary>
/// The README quickstart is what a new user copies, so it must be code that the build compiles: the block is the
/// whole <c>Program.cs</c> of the quickstart sample.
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
}
