using System.Globalization;
using System.Text;

namespace Semdis.InMemory.Tests;

/// <summary>
/// The storage key lets a store that compares keys with plain equality (a database column with <c>=</c>) match exactly the questions the
/// in-memory store matches: two questions get the same key if and only if the normalizer's comparer says their canonical forms are equal.
/// </summary>
public sealed class StorageKeyTests
{
    // Code points chosen for awkward case behaviour, plus whole blocks with case pairs.
    private static readonly int[] s_special =
    [
        0x017F, 0x0130, 0x0131, 0x0049, 0x0069, 0x0053, 0x0073, 0x00DF, 0x1E9E, 0x00B5, 0x039C, 0x03BC,
        0x03A3, 0x03C3, 0x03C2, 0x0345, 0x0399, 0x03B9, 0x1FBE, 0x212A, 0x004B, 0x006B, 0x212B, 0x00C5, 0x00E5,
        0x01C4, 0x01C5, 0x01C6, 0x01F1, 0x01F2, 0x01F3, 0x03F4, 0x03B8, 0x0398, 0x03D1, 0x1E9B, 0x2126, 0x03A9, 0x03C9,
        0x10400, 0x10428, 0x10427, 0x1044F, 0x104B0, 0x104D8, 0x1E900, 0x1E922, 0x16E40, 0x16E60, 0x1F600,
    ];

    private static IEnumerable<int> Corpus()
    {
        IEnumerable<int> blocks = Enumerable.Range(0x20, 0x250 - 0x20) // ASCII, Latin-1, Latin Extended-A and B
            .Concat(Enumerable.Range(0x370, 0x530 - 0x370)) // Greek, Cyrillic
            .Concat(Enumerable.Range(0x531, 0x40)) // Armenian
            .Concat(Enumerable.Range(0x10A0, 0x60)) // Georgian
            .Concat(Enumerable.Range(0x13A0, 0x60)) // Cherokee
            .Concat(Enumerable.Range(0x1E00, 0x200)) // Latin Extended Additional, Greek Extended
            .Concat(Enumerable.Range(0x2C00, 0x100)) // Glagolitic, Latin Extended-C, Coptic
            .Concat(Enumerable.Range(0xFF21, 0x40)); // full-width Latin
        return blocks.Concat(s_special).Where(c => c is < 0xD800 or > 0xDFFF).Distinct();
    }

    private static string Text(int codePoint) => char.ConvertFromUtf32(codePoint);

    [Theory]
    [InlineData(ExactMatchMode.Normalized)]
    [InlineData(ExactMatchMode.NormalizedIgnoreCase)]
    [InlineData(ExactMatchMode.Ordinal)]
    public void Keys_Are_Equal_Exactly_When_The_Comparer_Says_The_Canonical_Forms_Are_Equal(ExactMatchMode mode)
    {
        IQuestionNormalizer normalizer = new QuestionNormalizerFactory().Create(mode);
        string[] texts = [.. Corpus().Select(Text), .. s_questions];
        string[] canonical = [.. texts.Select(normalizer.Canonicalize)];
        string[] keys = [.. texts.Select(normalizer.GetStorageKey)];

        var mismatches = new List<string>();
        for (int i = 0; i < texts.Length; i++)
        {
            for (int j = i; j < texts.Length; j++)
            {
                bool comparerEqual = normalizer.KeyComparer.Equals(canonical[i], canonical[j]);
                bool keysEqual = string.Equals(keys[i], keys[j], StringComparison.Ordinal);
                if (comparerEqual != keysEqual && mismatches.Count < 20)
                {
                    mismatches.Add(Describe(texts[i]) + " vs " + Describe(texts[j]) + $": comparer {comparerEqual}, keys {keysEqual}");
                }
            }
        }

        Assert.True(mismatches.Count == 0, string.Join(Environment.NewLine, mismatches));
    }

    [Fact]
    public void Ignore_Case_Key_Agrees_With_The_Comparer_For_Every_Code_Point_And_Its_Case_Variants()
    {
        IQuestionNormalizer normalizer = new QuestionNormalizerFactory().Create(ExactMatchMode.NormalizedIgnoreCase);
        var mismatches = new List<string>();
        for (int cp = 0x21; cp <= 0x10FFFF; cp++)
        {
            if (cp is >= 0xD800 and <= 0xDFFF || !Rune.IsValid(cp))
            {
                continue;
            }

            var rune = new Rune(cp);
            string text = rune.ToString();
            foreach (string other in new[] { Rune.ToUpperInvariant(rune).ToString(), Rune.ToLowerInvariant(rune).ToString(), text.ToUpperInvariant(), text.ToLowerInvariant() })
            {
                bool comparerEqual = normalizer.KeyComparer.Equals(normalizer.Canonicalize(text), normalizer.Canonicalize(other));
                bool keysEqual = string.Equals(normalizer.GetStorageKey(text), normalizer.GetStorageKey(other), StringComparison.Ordinal);
                if (comparerEqual != keysEqual && mismatches.Count < 20)
                {
                    mismatches.Add(Describe(text) + " vs " + Describe(other) + $": comparer {comparerEqual}, keys {keysEqual}");
                }
            }
        }

        Assert.True(mismatches.Count == 0, string.Join(Environment.NewLine, mismatches));
    }

    [Theory]
    [InlineData("\u017F", "S")] // long s: Unicode uppercases it to S, ordinal ignore case does not
    [InlineData("\u0131", "I")] // dotless i
    [InlineData("\u0130", "i")] // dotted capital I
    [InlineData("\u03C2", "\u03A3")] // final sigma and capital sigma
    [InlineData("\u212A", "k")] // Kelvin sign: NFC turns it into K first
    [InlineData("\uD801\uDC00", "\uD801\uDC28")] // Deseret capital and small long I (a surrogate pair)
    [InlineData("\uD800", "\uD800")] // an unpaired surrogate is kept as it is
    [InlineData("How do I return an item?", "  HOW DO I RETURN AN ITEM?  ")]
    [InlineData("Straße", "STRASSE")] // no full case folding: ß is not SS
    public void Ignore_Case_Key_Matches_The_Comparer_On_Known_Edge_Cases(string a, string b)
    {
        IQuestionNormalizer normalizer = new QuestionNormalizerFactory().Create(ExactMatchMode.NormalizedIgnoreCase);

        Assert.Equal(
            normalizer.KeyComparer.Equals(normalizer.Canonicalize(a), normalizer.Canonicalize(b)),
            string.Equals(normalizer.GetStorageKey(a), normalizer.GetStorageKey(b), StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(ExactMatchMode.Normalized)]
    [InlineData(ExactMatchMode.NormalizedIgnoreCase)]
    [InlineData(ExactMatchMode.Ordinal)]
    public void Key_Of_A_Stored_Question_Equals_The_Key_Of_Every_Question_That_Finds_It(ExactMatchMode mode)
    {
        IQuestionNormalizer normalizer = new QuestionNormalizerFactory().Create(mode);
        InMemoryStore cache = TestData.Cache(exactMatch: mode);
        CacheScope scope = TestData.Scope();
        cache.Store(scope, s_questions[0], TestData.ReturnAnswer, TestData.ReturnVector);

        foreach (string question in s_questions)
        {
            bool hit = cache.FindExact(scope, question).IsHit;
            Assert.Equal(hit, string.Equals(normalizer.GetStorageKey(s_questions[0]), normalizer.GetStorageKey(question), StringComparison.Ordinal));
        }
    }

    [Fact]
    public void Key_Is_Empty_For_A_Question_Without_Content_In_Normalized_Modes()
    {
        Assert.Equal(string.Empty, new QuestionNormalizerFactory().Create(ExactMatchMode.Normalized).GetStorageKey(" \t "));
        Assert.Equal(string.Empty, new QuestionNormalizerFactory().Create(ExactMatchMode.NormalizedIgnoreCase).GetStorageKey(" \t "));
    }

    [Fact]
    public void A_Normalizer_With_Another_Comparer_Must_Supply_Its_Own_Key()
    {
        var normalizer = new CultureComparerNormalizer();

        Assert.Throws<NotSupportedException>(() => normalizer.GetStorageKey("question"));
        Assert.Throws<ArgumentNullException>(() => new QuestionNormalizerFactory().Create(ExactMatchMode.Normalized).GetStorageKey(null!));
    }

    private static string Describe(string text) =>
        string.Join(' ', text.EnumerateRunes().Select(r => "U+" + r.Value.ToString("X4", CultureInfo.InvariantCulture)));

    private static readonly string[] s_questions =
    [
        "How do I return an item?",
        "  How do I return an item?",
        "How   do  I   return an   item?",
        "How\tdo I return\tan item?",
        "How do I\r\nreturn an item?",
        "how do i return an item?",
        "HOW DO I RETURN AN ITEM?",
        "How do I return an item",
        "café au lait",
        "cafe\u0301 au  lait",
        "CAFÉ AU LAIT",
        "\u212Aelvin",
        "Kelvin",
        "Stra\u00DFe",
        "STRASSE",
        "\u03A3\u03BF\u03C6\u03AF\u03B1",
        "\u03C3\u03BF\u03C6\u03AF\u03B1",
        "\u03C2\u03BF\u03C6\u03AF\u03B1",
        "\uD801\uDC00\uD801\uDC01",
        "\uD801\uDC28\uD801\uDC29",
        "\u017Fome",
        "some",
        "SOME",
        "\u0131tem",
        "item",
        "ITEM",
        "\u0130TEM",
    ];

    private sealed class CultureComparerNormalizer : QuestionNormalizerBase
    {
        public override StringComparer KeyComparer => StringComparer.InvariantCultureIgnoreCase;

        public override bool IsCanonical(ReadOnlySpan<char> text) => true;

        public override int CanonicalizeInto(ReadOnlySpan<char> text, Span<char> destination)
        {
            text.CopyTo(destination);
            return text.Length;
        }
    }
}
