namespace Semdis.InMemory.Tests;

/// <summary>When the factory uses a graph, and which settings it rejects.</summary>
public sealed class HnswIndexFactoryTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Switched_Off_It_Uses_The_Flat_Scan(bool enabled)
    {
        var factory = new HnswVectorIndexFactory(new HnswIndexOptions { Enabled = enabled });

        Assert.Equal(enabled, factory.Create(8) is HnswVectorIndex);
        Assert.Equal(enabled, factory.EstimateBytesPerVector(8) > 0);
    }

    [Fact]
    public void Later_Changes_To_The_Options_Have_No_Effect()
    {
        var options = new HnswIndexOptions();
        var factory = new HnswVectorIndexFactory(options);

        options.Enabled = false;

        Assert.IsType<HnswVectorIndex>(factory.Create(8));
    }

    [Theory]
    [InlineData(127, 16, 100, 64, "MinEntries")]
    [InlineData(128, 7, 100, 64, "MaxLinks")]
    [InlineData(128, 33, 100, 64, "MaxLinks")]
    [InlineData(128, 16, 15, 64, "BuildCandidates")]
    [InlineData(128, 16, 1001, 64, "BuildCandidates")]
    [InlineData(128, 16, 100, 0, "SearchCandidates")]
    [InlineData(128, 16, 100, 1001, "SearchCandidates")]
    public void Invalid_Settings_Are_Rejected(int minEntries, int maxLinks, int buildCandidates, int searchCandidates, string setting)
    {
        var options = new HnswIndexOptions { MinEntries = minEntries, MaxLinks = maxLinks, BuildCandidates = buildCandidates, SearchCandidates = searchCandidates };

        ArgumentException error = Assert.Throws<ArgumentException>(() => new HnswVectorIndexFactory(options));

        Assert.StartsWith(setting, error.Message, StringComparison.Ordinal);
    }
}
