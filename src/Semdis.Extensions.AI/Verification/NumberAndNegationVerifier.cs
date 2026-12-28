using System.Text.RegularExpressions;
using Semdis.Abstractions.Results;
using Semdis.Extensions.AI.Constants;
using Semdis.Extensions.AI.Interfaces;

namespace Semdis.Extensions.AI.Verification;

/// <summary>
/// A hit verifier without a model call. It refuses a semantic hit when the two questions have different numbers ("a plan for 5 users" and "a plan for
/// 50 users") or when only one of them has a negation ("can I" and "can I not"). An embedding model places such pairs very close together.
/// </summary>
/// <remarks>
/// <para>It is not on by default. Register it with <c>UseHitVerifier</c>. An exact hit passes, because it is the same question.</para>
/// <para>
/// It knows little, so passing it does not make a hit right. Digits are compared in every language, but number words and negation are read in English only, and
/// not every number word is known ("one" and "thirteen" are not). It does not see units ("5 mg" and "5 g"), names, dates in words, or opposites
/// ("enable" and "disable").
/// </para>
/// <para>
/// It can refuse a good hit: "1,000" is not "1000", ".5" is not "0.5", and "one" is not "1". That costs one provider call, and the answer then
/// has an entry of its own.
/// </para>
/// </remarks>
public partial class NumberAndNegationVerifier : ChatHitVerifierBase
{
    /// <summary>
    /// Gets the verifier that decides about the hits this one lets pass, or <see langword="null"/> (the default) to accept them. It gets exact hits too.
    /// It is kept as long as this verifier, so it must not hold the user or a service of one request.
    /// </summary>
    public IChatHitVerifier? Next { get; init; }

    /// <inheritdoc/>
    protected override ValueTask<ChatHitVerdict> VerifyCoreAsync(ChatHitCandidate candidate, CancellationToken cancellationToken)
    {
        if (candidate.MatchKind != CacheMatchKind.Exact)
        {
            (List<string> numbers, bool negated) = Read(candidate.Request.Question);
            (List<string> cachedNumbers, bool cachedNegated) = Read(candidate.CachedQuestion);

            // The order counts: "from 5 to 10" is not "from 10 to 5".
            if (!numbers.SequenceEqual(cachedNumbers, StringComparer.Ordinal))
            {
                return new ValueTask<ChatHitVerdict>(Reject(ChatConstants.Codes.Serve.NumbersDiffer));
            }

            if (negated != cachedNegated)
            {
                return new ValueTask<ChatHitVerdict>(Reject(ChatConstants.Codes.Serve.NegationDiffers));
            }
        }

        return Next is { } next ? next.VerifyAsync(candidate, cancellationToken) : new ValueTask<ChatHitVerdict>(Accept());
    }

    private static (List<string> Numbers, bool Negated) Read(string? question)
    {
        List<string> numbers = [];
        bool negated = false;
        foreach (Match match in Tokens().Matches(question ?? string.Empty))
        {
            string token = match.Value.Replace(ChatConstants.QuestionWords.CurlyApostrophe, ChatConstants.QuestionWords.Apostrophe);
            if (!char.IsLetter(token[0]))
            {
                numbers.Add(token.Replace(ChatConstants.QuestionWords.MinusSign, ChatConstants.QuestionWords.Minus));
            }
            else if (ChatConstants.QuestionWords.Numbers.TryGetValue(token, out string? number))
            {
                numbers.Add(number);
            }
            else
            {
                negated |= ChatConstants.QuestionWords.Negations.Contains(token) || token.EndsWith(ChatConstants.QuestionWords.NegationEnding, StringComparison.OrdinalIgnoreCase);
            }
        }

        return (numbers, negated);
    }

    [GeneratedRegex(ChatConstants.QuestionWords.TokenPattern, RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, ChatConstants.QuestionWords.TokenTimeoutMilliseconds)]
    private static partial Regex Tokens();
}
