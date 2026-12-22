using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.Arm;
using System.Runtime.Intrinsics.X86;

namespace Semdis.InMemory.Indexing;

/// <summary>
/// The dot products of one compressed query with consecutive rows of compressed values, with the best instructions the processor has.
/// Every version returns the same exact integers. The JIT resolves the <c>IsSupported</c> checks, so the choice costs nothing at run time.
/// </summary>
/// <remarks>
/// The query and each row have the same length, a multiple of <see cref="Constants.InMemoryConstants.TwoStepIndex.CodeAlignment"/>, so no version needs a tail loop.
/// Values stay within -127 to 127: the AVX-VNNI version takes absolute values, and -128 has none.
/// The sums are 32 bits wide, which is exact up to 133,144 values per row; <see cref="TwoStepLayout.TryCreate"/> keeps rows far shorter.
/// </remarks>
internal static class SignedByteDotProduct
{
    /// <summary>Gets a value indicating whether this processor has a fast version. Without one, a plain scan over the original vectors is the better choice.</summary>
    public static bool IsAccelerated => Dp.IsSupported || AvxVnni.IsSupported || Avx512BW.IsSupported || Avx2.IsSupported;

    /// <summary>Computes one dot product per row with the best version for this processor.</summary>
    /// <param name="query">The codes of the query.</param>
    /// <param name="rows">The codes of the rows, one after the other.</param>
    /// <param name="products">Receives one product per row; its length is the number of rows.</param>
    public static void Compute(ReadOnlySpan<sbyte> query, ReadOnlySpan<sbyte> rows, Span<int> products)
    {
        if (Dp.IsSupported)
        {
            ComputeArm(query, rows, products);
        }
        else if (AvxVnni.IsSupported)
        {
            ComputeAvxVnni(query, rows, products);
        }
        else if (Avx512BW.IsSupported)
        {
            ComputeAvx512(query, rows, products);
        }
        else if (Avx2.IsSupported)
        {
            ComputeAvx2(query, rows, products);
        }
        else
        {
            ComputeScalar(query, rows, products);
        }
    }

    /// <summary>ARM with the dot product extension.</summary>
    internal static void ComputeArm(ReadOnlySpan<sbyte> query, ReadOnlySpan<sbyte> rows, Span<int> products)
    {
        ReadOnlySpan<Vector128<sbyte>> a = MemoryMarshal.Cast<sbyte, Vector128<sbyte>>(query);
        ReadOnlySpan<Vector128<sbyte>> all = MemoryMarshal.Cast<sbyte, Vector128<sbyte>>(rows);
        for (int row = 0; row < products.Length; row++)
        {
            ReadOnlySpan<Vector128<sbyte>> b = all.Slice(row * a.Length, a.Length);
            Vector128<int> sum0 = Vector128<int>.Zero;
            Vector128<int> sum1 = Vector128<int>.Zero;
            Vector128<int> sum2 = Vector128<int>.Zero;
            Vector128<int> sum3 = Vector128<int>.Zero;
            for (int i = 0; i <= a.Length - 4; i += 4)
            {
                sum0 = Dp.DotProduct(sum0, a[i], b[i]);
                sum1 = Dp.DotProduct(sum1, a[i + 1], b[i + 1]);
                sum2 = Dp.DotProduct(sum2, a[i + 2], b[i + 2]);
                sum3 = Dp.DotProduct(sum3, a[i + 3], b[i + 3]);
            }

            products[row] = Vector128.Sum(sum0 + sum1 + sum2 + sum3);
        }
    }

    /// <summary>x64 with AVX-VNNI. The instruction multiplies unsigned by signed bytes, so the sign of the query value moves to the row value.</summary>
    internal static void ComputeAvxVnni(ReadOnlySpan<sbyte> query, ReadOnlySpan<sbyte> rows, Span<int> products)
    {
        ReadOnlySpan<Vector256<sbyte>> a = MemoryMarshal.Cast<sbyte, Vector256<sbyte>>(query);
        ReadOnlySpan<Vector256<sbyte>> all = MemoryMarshal.Cast<sbyte, Vector256<sbyte>>(rows);
        for (int row = 0; row < products.Length; row++)
        {
            ReadOnlySpan<Vector256<sbyte>> b = all.Slice(row * a.Length, a.Length);
            Vector256<int> sum0 = Vector256<int>.Zero;
            Vector256<int> sum1 = Vector256<int>.Zero;
            for (int i = 0; i <= a.Length - 2; i += 2)
            {
                sum0 = AvxVnni.MultiplyWideningAndAdd(sum0, Avx2.Abs(a[i]), Avx2.Sign(b[i], a[i]));
                sum1 = AvxVnni.MultiplyWideningAndAdd(sum1, Avx2.Abs(a[i + 1]), Avx2.Sign(b[i + 1], a[i + 1]));
            }

            products[row] = Vector256.Sum(sum0 + sum1);
        }
    }

    /// <summary>x64 with AVX-512. Widens to 16 bits first, so no pair of products can overflow.</summary>
    internal static void ComputeAvx512(ReadOnlySpan<sbyte> query, ReadOnlySpan<sbyte> rows, Span<int> products)
    {
        ReadOnlySpan<Vector256<sbyte>> a = MemoryMarshal.Cast<sbyte, Vector256<sbyte>>(query);
        ReadOnlySpan<Vector256<sbyte>> all = MemoryMarshal.Cast<sbyte, Vector256<sbyte>>(rows);
        for (int row = 0; row < products.Length; row++)
        {
            ReadOnlySpan<Vector256<sbyte>> b = all.Slice(row * a.Length, a.Length);
            Vector512<int> sum0 = Vector512<int>.Zero;
            Vector512<int> sum1 = Vector512<int>.Zero;
            for (int i = 0; i <= a.Length - 2; i += 2)
            {
                sum0 += Avx512BW.MultiplyAddAdjacent(Avx512BW.ConvertToVector512Int16(a[i]), Avx512BW.ConvertToVector512Int16(b[i]));
                sum1 += Avx512BW.MultiplyAddAdjacent(Avx512BW.ConvertToVector512Int16(a[i + 1]), Avx512BW.ConvertToVector512Int16(b[i + 1]));
            }

            products[row] = Vector512.Sum(sum0 + sum1);
        }
    }

    /// <summary>x64 with AVX2. Widens to 16 bits first, so no pair of products can overflow.</summary>
    internal static void ComputeAvx2(ReadOnlySpan<sbyte> query, ReadOnlySpan<sbyte> rows, Span<int> products)
    {
        ReadOnlySpan<Vector128<sbyte>> a = MemoryMarshal.Cast<sbyte, Vector128<sbyte>>(query);
        ReadOnlySpan<Vector128<sbyte>> all = MemoryMarshal.Cast<sbyte, Vector128<sbyte>>(rows);
        for (int row = 0; row < products.Length; row++)
        {
            ReadOnlySpan<Vector128<sbyte>> b = all.Slice(row * a.Length, a.Length);
            Vector256<int> sum0 = Vector256<int>.Zero;
            Vector256<int> sum1 = Vector256<int>.Zero;
            for (int i = 0; i <= a.Length - 2; i += 2)
            {
                sum0 += Avx2.MultiplyAddAdjacent(Avx2.ConvertToVector256Int16(a[i]), Avx2.ConvertToVector256Int16(b[i]));
                sum1 += Avx2.MultiplyAddAdjacent(Avx2.ConvertToVector256Int16(a[i + 1]), Avx2.ConvertToVector256Int16(b[i + 1]));
            }

            products[row] = Vector256.Sum(sum0 + sum1);
        }
    }

    /// <summary>The plain loop the other versions must agree with.</summary>
    internal static void ComputeScalar(ReadOnlySpan<sbyte> query, ReadOnlySpan<sbyte> rows, Span<int> products)
    {
        for (int row = 0; row < products.Length; row++)
        {
            ReadOnlySpan<sbyte> codes = rows.Slice(row * query.Length, query.Length);
            int sum = 0;
            for (int i = 0; i < query.Length; i++)
            {
                sum += query[i] * codes[i];
            }

            products[row] = sum;
        }
    }
}
