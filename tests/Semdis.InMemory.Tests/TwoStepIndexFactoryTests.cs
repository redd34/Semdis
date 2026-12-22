namespace Semdis.InMemory.Tests;

/// <summary>When the factory uses two steps, how it splits vectors, and which settings it rejects.</summary>
public sealed class TwoStepIndexFactoryTests
{
    [Theory]
    [InlineData(true, 384, true)]
    [InlineData(false, 384, false)]
    [InlineData(true, 191, false)] // too short to gain anything
    [InlineData(true, 24_960, true)]
    [InlineData(true, 30_000, false)] // even four rows would make a large block, and far longer parts would overflow the byte comparison
    public void Two_Steps_Are_Used_Only_Where_They_Help(bool enabled, int dimensions, bool expected)
    {
        Assert.SkipUnless(TwoStepVectorIndexFactory.IsHardwareSupported, "This processor always uses the flat scan.");
        var factory = new TwoStepVectorIndexFactory(new TwoStepIndexOptions { Enabled = enabled });

        Assert.Equal(expected, factory.Create(dimensions) is TwoStepVectorIndex);
        Assert.Equal(expected, factory.EstimateBytesPerVector(dimensions) > 0);
    }

    [Theory]
    [InlineData(384, null, 128, 256, 64)]
    [InlineData(768, null, 256, 512, 64)]
    [InlineData(1000, null, 320, 704, 64)] // 680 dimensions, padded
    [InlineData(3072, null, 1024, 2048, 32)] // 64 rows would put an array on the large object heap
    [InlineData(4096, null, 1344, 2752, 16)]
    [InlineData(2432, 1216, 1216, 1216, 32)] // each array would fit, but both together would not
    [InlineData(384, 192, 192, 192, 64)]
    [InlineData(384, 384, 128, 256, 64)] // leaves no rest, so it is ignored
    public void Vectors_Are_Split_At_A_Multiple_Of_64_And_Blocks_Stay_Small(int dimensions, int? wanted, int slice, int rest, int rows)
    {
        Assert.True(TwoStepLayout.TryCreate(dimensions, wanted, out TwoStepLayout layout));
        Assert.Equal((slice, rest, rows), (layout.SliceLength, layout.RestLength, layout.RowsPerBlock));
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
