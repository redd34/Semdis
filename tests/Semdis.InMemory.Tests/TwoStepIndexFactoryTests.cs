namespace Semdis.InMemory.Tests;

/// <summary>When the factory uses two steps, how it splits vectors, and which settings it rejects.</summary>
public sealed class TwoStepIndexFactoryTests
{
    [Theory]
    [InlineData(true, 384, true)]
    [InlineData(false, 384, false)]
    [InlineData(true, 191, false)] // too short to gain anything
    public void Two_Steps_Are_Used_Only_Where_They_Help(bool enabled, int dimensions, bool expected)
    {
        Assert.SkipUnless(TwoStepVectorIndexFactory.IsHardwareSupported, "This processor always uses the flat scan.");
        var factory = new TwoStepVectorIndexFactory(new TwoStepIndexOptions { Enabled = enabled });

        Assert.Equal(expected, factory.Create(dimensions) is TwoStepVectorIndex);
        Assert.Equal(expected, factory.EstimateBytesPerVector(dimensions) > 0);
    }

    [Theory]
    [InlineData(384, null, 128, 256)]
    [InlineData(768, null, 256, 512)]
    [InlineData(1024, null, 320, 704)]
    [InlineData(1000, null, 320, 704)] // 680 dimensions, padded
    [InlineData(384, 192, 192, 192)]
    [InlineData(384, 384, 128, 256)] // leaves no rest, so it is ignored
    public void Vectors_Are_Split_At_A_Multiple_Of_64(int dimensions, int? wanted, int slice, int rest)
    {
        Assert.True(TwoStepLayout.TryCreate(dimensions, wanted, out TwoStepLayout layout));
        Assert.Equal((slice, rest), (layout.SliceLength, layout.RestLength));
    }

    [Theory]
    [InlineData(127, null, "MinEntries")]
    [InlineData(256, 0, "SliceDimensions")]
    [InlineData(256, 100, "SliceDimensions")]
    public void Invalid_Settings_Are_Rejected(int minEntries, int? slice, string setting)
    {
        var options = new TwoStepIndexOptions { MinEntries = minEntries, SliceDimensions = slice };

        ArgumentException error = Assert.Throws<ArgumentException>(() => new TwoStepVectorIndexFactory(options));

        Assert.Contains(setting, error.Message, StringComparison.Ordinal);
    }
}
