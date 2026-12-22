using System.Globalization;
using System.Text;
using Semdis.DashboardSample.Constants;

namespace Semdis.DashboardSample;

/// <summary>Picks questions the way people ask them: a few very often, most of them rarely, and some in other words.</summary>
internal static class MadeUpQuestions
{
#pragma warning disable CA5394, S2245 // Made-up traffic needs no secure random numbers.
    internal static string Next()
    {
        int topic = (int)(Math.Pow(Random.Shared.NextDouble(), SampleConstants.Traffic.Skew) * SampleConstants.Traffic.Topics);
        CompositeFormat format = Random.Shared.NextDouble() < SampleConstants.Traffic.RewordedShare ? SampleConstants.Traffic.Reworded : SampleConstants.Traffic.Question;
        return string.Format(CultureInfo.InvariantCulture, format, topic);
    }

    internal static TimeSpan Between(int minMilliseconds, int maxMilliseconds) => TimeSpan.FromMilliseconds(Random.Shared.Next(minMilliseconds, maxMilliseconds));

    internal static bool OneIn(int chances) => Random.Shared.Next(chances) == 0;
#pragma warning restore CA5394, S2245

    internal static string Answer(string question) =>
        string.Format(CultureInfo.InvariantCulture, SampleConstants.Traffic.Answer, string.Concat(question.Where(char.IsAsciiDigit)));
}
