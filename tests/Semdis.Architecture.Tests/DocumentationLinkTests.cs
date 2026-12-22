using System.Text.RegularExpressions;

namespace Semdis.Architecture.Tests;

/// <summary>
/// The docs and the root project files link to each other a lot. These tests fail when a relative link points at a file that does not exist,
/// and when a file that the release and contributor process depend on is missing.
/// </summary>
public sealed partial class DocumentationLinkTests
{
    private static readonly string[] s_requiredFiles =
    [
        "README.md",
        "CONTRIBUTING.md",
        "SECURITY.md",
        "CHANGELOG.md",
        "STABILITY.md",
        ".github/ISSUE_TEMPLATE/bug_report.yml",
        ".github/ISSUE_TEMPLATE/feature_request.yml",
        ".github/ISSUE_TEMPLATE/config.yml",
        ".github/pull_request_template.md",
        ".github/workflows/release.yml",
        "docs/roadmap.md",
        "docs/guides/privacy-and-isolation.md",
        "docs/engineering/releasing.md",
        "docs/engineering/benchmarks.md",
    ];

    [Fact]
    public void Required_Project_Files_Exist()
    {
        string root = FindRepositoryRoot();
        string[] missing = [.. s_requiredFiles.Where(file => !File.Exists(Path.Combine(root, file)))];
        Assert.True(missing.Length == 0, "Missing files: " + string.Join(", ", missing));
    }

    [Fact]
    public void Relative_Links_In_Markdown_And_Html_Point_At_Existing_Files()
    {
        string root = FindRepositoryRoot();
        var broken = new List<string>();
        foreach (string file in FilesToCheck(root))
        {
            string text = File.ReadAllText(file);
            string directory = Path.GetDirectoryName(file)!;
            foreach (string target in LinkTargets(file, text))
            {
                string path = CleanTarget(target);
                // Links with <placeholders> are examples in the diagram style guide, not real links.
                if (path.Length == 0 || IsExternal(path) || path.Contains('<', StringComparison.Ordinal))
                {
                    continue;
                }

                string resolved = Path.GetFullPath(Path.Combine(directory, path));
                if (!File.Exists(resolved) && !Directory.Exists(resolved))
                {
                    broken.Add($"{Path.GetRelativePath(root, file)} -> {target}");
                }
            }
        }

        Assert.True(broken.Count == 0, "Broken links:" + Environment.NewLine + string.Join(Environment.NewLine, broken));
    }

    private static IEnumerable<string> FilesToCheck(string root)
    {
        foreach (string file in Directory.EnumerateFiles(root, "*.md", SearchOption.TopDirectoryOnly))
        {
            yield return file;
        }

        string docs = Path.Combine(root, "docs");
        foreach (string file in Directory.EnumerateFiles(docs, "*.*", SearchOption.AllDirectories))
        {
            string extension = Path.GetExtension(file);
            // The _templates folder holds example links on purpose.
            if ((extension is ".md" or ".html") && !file.Contains(Path.DirectorySeparatorChar + "_templates" + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            {
                yield return file;
            }
        }
    }

    private static IEnumerable<string> LinkTargets(string file, string text)
    {
        Regex pattern = Path.GetExtension(file) == ".md" ? MarkdownLink() : HtmlLink();
        foreach (Match match in pattern.Matches(text))
        {
            yield return match.Groups["target"].Value;
        }
    }

    private static string CleanTarget(string target)
    {
        int cut = target.IndexOfAny(['#', '?']);
        string path = cut >= 0 ? target[..cut] : target;
        return path.Trim();
    }

    private static bool IsExternal(string path) =>
        path.Contains("://", StringComparison.Ordinal) || path.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase);

    internal static string FindRepositoryRoot()
    {
        string? directory = AppContext.BaseDirectory;
        while (directory is not null && !File.Exists(Path.Combine(directory, "Semdis.slnx")))
        {
            directory = Path.GetDirectoryName(directory);
        }

        return directory ?? throw new InvalidOperationException("Could not find Semdis.slnx above " + AppContext.BaseDirectory);
    }

    // Markdown links: [text](target) and images. Code fences are not removed: examples there must not contain relative links.
    [GeneratedRegex(@"\]\((?<target>[^)\s]+)\)", RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, matchTimeoutMilliseconds: 2000)]
    private static partial Regex MarkdownLink();

    [GeneratedRegex(@"(?:href|src)=""(?<target>[^""]+)""", RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, matchTimeoutMilliseconds: 2000)]
    private static partial Regex HtmlLink();
}
