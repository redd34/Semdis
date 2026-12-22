using System.Numerics.Tensors;
using System.Runtime.Intrinsics.Arm;
using System.Runtime.Intrinsics.X86;

namespace Semdis.InMemory.Tests;

/// <summary>The two pieces the guarantee rests on: a maximum that is never too low, and byte arithmetic that is exact on every processor.</summary>
public sealed class TwoStepIndexPartsTests
{
    public static TheoryData<string> DotProductVersions => ["arm", "vnni", "avx512", "avx2", "scalar", "chosen"];

    [Theory]
    [MemberData(nameof(DotProductVersions))]
    public void Every_Dot_Product_Version_Is_Exact(string version)
    {
        Assert.SkipUnless(IsSupported(version), "This processor lacks the instructions.");
        var random = new Random(5);
        foreach (int length in new[] { 0, 64, 128, 192, 1024, 4096, 24_960 })
        {
            foreach (Func<int, int> value in new Func<int, int>[] { _ => 127, i => i % 2 == 0 ? 127 : -127, _ => random.Next(-127, 128) })
            {
                sbyte[] query = [.. Enumerable.Range(0, length).Select(i => (sbyte)value(i))];
                sbyte[] rows = [.. Enumerable.Range(0, 3 * length).Select(i => (sbyte)-value(i))];
                int[] expected = [.. Enumerable.Range(0, 3).Select(row => query.Zip(rows.Skip(row * length), (a, b) => a * b).Sum())];

                Assert.Equal(expected, Compute(version, query, rows));
            }
        }
    }

    /// <summary>
    /// The tightest case there is: one vector compresses without error and points exactly along the other's compression error. Leaving out either
    /// error term, or losing it to underflow in a very short query, puts the maximum below the score. Random vectors never come close.
    /// </summary>
    [Theory]
    [InlineData(384, 1f)]
    [InlineData(3072, 1.2e-19f)] // about the shortest valid query: in its own units every squared error is zero
    [InlineData(384, 1e17f)]
    public void The_Maximum_Covers_A_Score_Made_Of_Compression_Error(int dimensions, float queryLength)
    {
        Assert.True(TwoStepLayout.TryCreate(dimensions, null, out TwoStepLayout layout));
        float[] uneven = Shape("noise", new Random(4), dimensions);
        TensorPrimitives.Divide(uneven, TensorPrimitives.Norm(uneven), uneven);
        float[] alongError = SignsOfCompressionError(layout, uneven);

        foreach ((float[] direction, float[] stored) in new[] { (uneven, alongError), (alongError, uneven) })
        {
            float[] query = new float[dimensions];
            TensorPrimitives.Multiply(direction, queryLength, query);

            AssertNeverRuledOut(layout, query, stored);
        }
    }

    [Theory]
    [InlineData("noise")]
    [InlineData("equal")]
    [InlineData("two levels")] // compresses without error, so rounding is all the margin has to cover
    [InlineData("one large value")]
    [InlineData("empty slice")]
    [InlineData("tiny slice")]
    [InlineData("near identical")]
    public void The_Maximum_Is_Never_Below_The_Score(string shape)
    {
        var random = new Random(9);
        foreach (int dimensions in new[] { 192, 384, 3072, 4096 })
        {
            Assert.True(TwoStepLayout.TryCreate(dimensions, null, out TwoStepLayout layout));
            for (int round = 0; round < 200; round++)
            {
                float[] query = Shape(shape, random, dimensions);
                float[] stored = round % 2 == 0 ? Shape(shape, random, dimensions) : Shape("noise", random, dimensions);
                if (shape == "near identical")
                {
                    query.CopyTo(stored, 0);
                    stored[round % dimensions] *= 1.001f;
                }

                TensorPrimitives.Divide(stored, TensorPrimitives.Norm(stored), stored);

                AssertNeverRuledOut(layout, query, stored);
            }
        }
    }

    /// <summary>With the limit exactly at the pair's own score, neither step may skip the stored vector.</summary>
    private static void AssertNeverRuledOut(TwoStepLayout layout, float[] query, float[] stored)
    {
        float norm = TensorPrimitives.Norm(query);
        float limit = (CosineUnitScorer.Score(query, stored) / norm) - layout.Margin;
        var block = new CompressedVectors.Block(layout);
        block.Write(0, stored);
        var compressed = new CompressedQuery(layout, query, norm, new sbyte[layout.CodeLength]);
        float[] sliceMaximums = new float[layout.RowsPerBlock];

        ulong possible = block.FindPossible(compressed, limit, sliceMaximums);
        float most = sliceMaximums[0] + block.RestMaximum(compressed, 0);

        Assert.True((possible & 1) == 1, $"Step 1 skips a score of {limit + layout.Margin} ({layout.Dimensions} dimensions).");
        Assert.True(most >= limit, $"Step 2 finds at most {most} for a score of {limit + layout.Margin} ({layout.Dimensions} dimensions).");
    }

    /// <summary>A unit vector of equal-sized components, which compresses exactly, with the signs of what <paramref name="vector"/> loses to compression.</summary>
    private static float[] SignsOfCompressionError(TwoStepLayout layout, float[] vector)
    {
        float[] signs = new float[vector.Length];
        foreach (Range range in new[] { ..layout.SliceLength, layout.SliceLength.. })
        {
            ReadOnlySpan<float> part = vector.AsSpan(range);
            sbyte[] codes = new sbyte[layout.RestLength];
            CompressedPart measured = CompressedPart.Compress(part, 1f, codes);
            Span<float> target = signs.AsSpan(range);
            for (int i = 0; i < part.Length; i++)
            {
                target[i] = MathF.CopySign(1f / MathF.Sqrt(vector.Length), part[i] - (codes[i] * measured.Step));
            }
        }

        return signs;
    }

    private static float[] Shape(string shape, Random random, int dimensions)
    {
        float[] vector = [.. Enumerable.Range(0, dimensions).Select(_ => random.NextSingle() - 0.5f)];
        Span<float> slice = vector.AsSpan(0, 64);
        switch (shape)
        {
            case "equal":
                Array.Fill(vector, 0.25f);
                break;
            case "two levels":
                for (int i = 0; i < dimensions; i++)
                {
                    vector[i] = vector[i] > 0 ? 127f : 126f;
                }

                break;
            case "one large value":
                vector[random.Next(dimensions)] = 1000f;
                break;
            case "empty slice":
                vector.AsSpan(0, dimensions / 2).Clear();
                break;
            case "tiny slice":
                TensorPrimitives.Multiply(slice, 1e-30f, slice);
                break;
        }

        return vector;
    }

    private static bool IsSupported(string version) => version switch
    {
        "arm" => Dp.IsSupported,
        "vnni" => AvxVnni.IsSupported,
        "avx512" => Avx512BW.IsSupported,
        "avx2" => Avx2.IsSupported,
        _ => true,
    };

    private static int[] Compute(string version, sbyte[] query, sbyte[] rows)
    {
        int[] products = new int[3];
        switch (version)
        {
            case "arm":
                SignedByteDotProduct.ComputeArm(query, rows, products);
                break;
            case "vnni":
                SignedByteDotProduct.ComputeAvxVnni(query, rows, products);
                break;
            case "avx512":
                SignedByteDotProduct.ComputeAvx512(query, rows, products);
                break;
            case "avx2":
                SignedByteDotProduct.ComputeAvx2(query, rows, products);
                break;
            case "scalar":
                SignedByteDotProduct.ComputeScalar(query, rows, products);
                break;
            default:
                SignedByteDotProduct.Compute(query, rows, products);
                break;
        }

        return products;
    }
}
