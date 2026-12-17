namespace Semdis.InMemory.Tests;

public sealed class QuestionNormalizerBaseTests
{
    [Fact]
    public void Default_Canonicalize_Returns_The_Same_Instance_When_Already_Canonical()
    {
        var normalizer = new RepeatingNormalizer(1);
        string text = "ALREADY CANONICAL";

        Assert.Same(text, normalizer.Canonicalize(text));
        Assert.Equal(0, normalizer.Attempts);
    }

    [Fact]
    public void Default_Canonicalize_Writes_The_Canonical_Form_When_It_Fits_First_Time()
    {
        var normalizer = new RepeatingNormalizer(1);

        Assert.Equal("HELLO WORLD", normalizer.Canonicalize("hello world"));
        Assert.Equal(1, normalizer.Attempts);
    }

    [Fact]
    public void Default_Canonicalize_Grows_The_Buffer_When_The_Canonical_Form_Is_Longer()
    {
        var normalizer = new RepeatingNormalizer(3);

        Assert.Equal("HHHEEELLLLLLOOO" + new string('X', 45), normalizer.Canonicalize("hello" + new string('x', 15)));
        Assert.Equal(3, normalizer.Attempts);
    }

    [Fact]
    public void Default_Canonicalize_Handles_Empty_Text()
    {
        var normalizer = new RepeatingNormalizer(1);

        Assert.Equal(string.Empty, normalizer.Canonicalize(string.Empty));
    }

    [Fact]
    public void Default_Canonicalize_Throws_When_The_Form_Never_Fits()
    {
        var normalizer = new RepeatingNormalizer(1) { NeverFits = true };

        Assert.Throws<InvalidOperationException>(() => normalizer.Canonicalize("hello"));
    }

    [Fact]
    public void Default_Canonicalize_Rejects_Null()
    {
        var normalizer = new RepeatingNormalizer(1);

        Assert.Throws<ArgumentNullException>(() => normalizer.Canonicalize(null!));
    }

    /// <summary>Upper-cases the text and repeats each character <c>factor</c> times; a buffer that is too short yields -1.</summary>
    private sealed class RepeatingNormalizer(int factor) : QuestionNormalizerBase
    {
        public int Attempts { get; private set; }

        public bool NeverFits { get; init; }

        public override StringComparer KeyComparer => StringComparer.Ordinal;

        public override bool IsCanonical(ReadOnlySpan<char> text)
        {
            foreach (char c in text)
            {
                if (char.ToUpperInvariant(c) != c)
                {
                    return false;
                }
            }

            return factor == 1;
        }

        public override int CanonicalizeInto(ReadOnlySpan<char> text, Span<char> destination)
        {
            Attempts++;
            if (NeverFits || destination.Length < text.Length * factor)
            {
                return -1;
            }

            int written = 0;
            foreach (char c in text)
            {
                for (int i = 0; i < factor; i++)
                {
                    destination[written++] = char.ToUpperInvariant(c);
                }
            }

            return written;
        }
    }
}
