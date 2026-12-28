using Semdis.Abstractions.Matching;

namespace Semdis.Testing.Constants;

/// <summary>Every constant of the Semdis.Testing package: thresholds, scope values, test vectors, limits and messages.</summary>
internal static class SemdisTestingConstants
{
    /// <summary>The cache that the kit creates.</summary>
    internal static class Cache
    {
        /// <summary>The base of the cache names given to the factory.</summary>
        internal const string Name = "conformance";

        /// <summary>Joins the base cache name and the store number.</summary>
        internal const string NameSeparator = "_";

        /// <summary>The embedding model id given to the factory.</summary>
        internal const string Model = "kit-embedding-8d";

        /// <summary>The length of every test vector.</summary>
        internal const int Dimensions = 8;

        /// <summary>The default similarity threshold of the store under test.</summary>
        internal const float Threshold = 0.9f;

        /// <summary>How exact lookups compare text in the store under test.</summary>
        internal const ExactMatchMode ExactMatch = ExactMatchMode.Normalized;
    }

    /// <summary>The values that build a cache scope.</summary>
    internal static class Scopes
    {
        /// <summary>The first tenant.</summary>
        internal const string TenantA = "contoso";

        /// <summary>A tenant that never stored anything.</summary>
        internal const string UnknownTenant = "nobody";

        /// <summary>The second tenant.</summary>
        internal const string TenantB = "fabrikam";

        /// <summary>The start of the numbered tenants that fill other scopes.</summary>
        internal const string NumberedTenant = "tenant-";

        /// <summary>The authorization scope.</summary>
        internal const string Authorization = "role:customer";

        /// <summary>The other authorization scope.</summary>
        internal const string OtherAuthorization = "role:admin";

        /// <summary>The knowledge revision.</summary>
        internal const string Revision = "kb-1";

        /// <summary>The other knowledge revision.</summary>
        internal const string OtherRevision = "kb-2";

        /// <summary>The request context.</summary>
        internal const string Context = "kit:v1";

        /// <summary>The other request context.</summary>
        internal const string OtherContext = "kit:v2";

        /// <summary>The other embedding model id.</summary>
        internal const string OtherModel = "kit-embedding-other";
    }

    /// <summary>Questions, answers and tags.</summary>
    internal static class Texts
    {
        /// <summary>The id of the first source.</summary>
        internal const string SourceId = "kb/returns.md";

        /// <summary>The id of the second source: not ASCII, with a quote and a backslash.</summary>
        internal const string SecondSourceId = "d:\\Rück\"gabe\\返品.pdf";

        /// <summary>The link of a source.</summary>
        internal const string SourceUri = "https://example.com/kb/returns?lang=de&v=2#start";

        /// <summary>The title of a source.</summary>
        internal const string SourceTitle = "Returns <and> refunds 😀";

        /// <summary>The version of a source.</summary>
        internal const string SourceVersion = "W/\"3f8a\"";

        /// <summary>The passage of a source, with a line break, a tab and a zero character.</summary>
        internal const string SourcePassage = "Items can be returned\n\twithin 30 days.\0";

        /// <summary>The metadata of a source, as JSON: nested, with a number that a double does not hold.</summary>
        internal const string SourceMetadata = """{"page":4,"id":9007199254740993,"price":1.10,"tags":["a",null],"nested":{"deep":{"er":true}},"none":null,"text":"ü\u0000"}""";

        /// <summary>The first question.</summary>
        internal const string Question = "How do I return an item?";

        /// <summary>The first question with extra white space, which normalized matching treats as the same.</summary>
        internal const string QuestionPadded = "  How do   I return an item?  ";

        /// <summary>A question that was never stored.</summary>
        internal const string UnknownQuestion = "What time does the store open?";

        /// <summary>The second question.</summary>
        internal const string SecondQuestion = "Where is my order?";

        /// <summary>The third question.</summary>
        internal const string ThirdQuestion = "Can I change my address?";

        /// <summary>The first answer.</summary>
        internal const string Answer = "Start a return from the Orders page.";

        /// <summary>The second answer.</summary>
        internal const string SecondAnswer = "Open the Orders page and select Track.";

        /// <summary>A tag.</summary>
        internal const string TagRefunds = "refunds";

        /// <summary>A second tag.</summary>
        internal const string TagShipping = "shipping";

        /// <summary>The first tag with different letter case.</summary>
        internal const string TagRefundsUpper = "Refunds";

        /// <summary>A tag that no entry has.</summary>
        internal const string TagUnknown = "unknown";

        /// <summary>A tag with leading white space, which is invalid.</summary>
        internal const string TagWithSpace = " bad";

        /// <summary>The end of the first of two long questions.</summary>
        internal const string LongQuestionFirstEnd = " first?";

        /// <summary>The end of the second of two long questions.</summary>
        internal const string LongQuestionSecondEnd = " second?";

        /// <summary>The character a long question repeats.</summary>
        internal const char LongQuestionFiller = 'q';

        /// <summary>Text with U+0000 in the middle, and text with an unpaired surrogate in the middle.</summary>
        internal static readonly string[] Unusual = ["before\0after", "before\uD800after"];
    }

    /// <summary>Cosine similarities against the axis vector.</summary>
    internal static class Cosines
    {
        /// <summary>Above the default threshold.</summary>
        internal const float Close = 0.95f;

        /// <summary>The closest of the candidates.</summary>
        internal const float Closest = 0.98f;

        /// <summary>The exact threshold boundary.</summary>
        internal const float Boundary = 0.9f;

        /// <summary>Below the default threshold.</summary>
        internal const float Far = 0.85f;

        /// <summary>The lowered per-call threshold.</summary>
        internal const float LoweredThreshold = 0.8f;

        /// <summary>A threshold that the search must reject.</summary>
        internal const float InvalidLow = 0f;

        /// <summary>A threshold above 1, which the search must reject.</summary>
        internal const float InvalidHigh = 1.5f;

        /// <summary>The scores the boundary test measures with.</summary>
        internal const float MeasureThreshold = 0.5f;
    }

    /// <summary>Time and size limits.</summary>
    internal static class Limits
    {
        /// <summary>The default time to live used in expiry tests.</summary>
        internal static readonly TimeSpan TimeToLive = TimeSpan.FromMinutes(5);

        /// <summary>A longer per-entry time to live.</summary>
        internal static readonly TimeSpan LongTimeToLive = TimeSpan.FromHours(1);

        /// <summary>A zero time to live, which is invalid.</summary>
        internal static readonly TimeSpan NoTime = TimeSpan.Zero;

        /// <summary>The smallest clock step.</summary>
        internal static readonly TimeSpan OneTick = TimeSpan.FromTicks(1);

        /// <summary>A very long time that moves past every time to live.</summary>
        internal static readonly TimeSpan Forever = TimeSpan.FromDays(3650);

        /// <summary>The candidates a test asks for: more than it stores.</summary>
        internal const int Candidates = 5;

        /// <summary>The input tokens of the usage test: more than 32 bits hold.</summary>
        internal const long InputTokens = 5_000_000_000;

        /// <summary>The entry-count limit of the eviction test.</summary>
        internal const int MaxEntries = 2;

        /// <summary>The number of entries the eviction test stores.</summary>
        internal const int EntriesToStore = 5;

        /// <summary>A per-entry byte limit that no entry fits.</summary>
        internal const long MaxEntryBytes = 1;

        /// <summary>More tags than one entry may have.</summary>
        internal const int TooManyTags = 17;

        /// <summary>A tag longer than allowed.</summary>
        internal const int TooLongTag = 129;

        /// <summary>The rounds of the late-write stress test.</summary>
        internal const int StressRounds = 20;

        /// <summary>The writes that start before or while one invalidation runs, in each round of the stress test; one more starts after it.</summary>
        internal const int StressWriters = 8;

        /// <summary>The entries of one scope in the large removal test: more than a delete batch or a result page usually holds.</summary>
        internal const int ManyEntries = 250;

        /// <summary>The other scopes that hold the query's own vector in the crowding test.</summary>
        internal const int CrowdScopes = 200;

        /// <summary>How many calls run at once when a test fills or checks many entries.</summary>
        internal const int Parallelism = 16;

        /// <summary>The length of the shared start of the two long questions.</summary>
        internal const int LongQuestionLength = 10_000;

        /// <summary>The writes of one question that run at once.</summary>
        internal const int ConcurrentWriters = 8;

        /// <summary>The rounds of the test where late writes race a removal by tag or by id.</summary>
        internal const int RemovalRaceRounds = 10;

        /// <summary>The rounds of the test where two calls remove one entry.</summary>
        internal const int DoubleRemoveRounds = 10;

        /// <summary>The removals by tag that run at once on one scope.</summary>
        internal const int ConcurrentInvalidations = 8;

        /// <summary>The rounds of the test where removals by tag run at once.</summary>
        internal const int ConcurrentInvalidationRounds = 10;
    }

    /// <summary>The values of the tests that call a <c>SemdisStoreBase</c> provider's own operations.</summary>
    internal static class Records
    {
        /// <summary>Writes a number as a record key: 64 hexadecimal digits, as the base's keys are.</summary>
        internal const string KeyFormat = "x64";

        /// <summary>The time a search is made at, in microseconds.</summary>
        internal const long Now = 1_000_000;

        /// <summary>A scope state text, which a provider must return unchanged.</summary>
        internal const string StateData = "kit  state 1 \"\u00E9\"";

        /// <summary>The text of the next scope state.</summary>
        internal const string NextStateData = "kit  state 2";

        /// <summary>The text of a state that must not be written.</summary>
        internal const string RefusedStateData = "kit  state refused";

        /// <summary>The details of a record, which a provider must return unchanged.</summary>
        internal const string Details = "kit:details:1,2";

        /// <summary>The name of the base method that reads a state.</summary>
        internal const string ReadState = "ReadStateAsync";

        /// <summary>The name of the base method that writes a state.</summary>
        internal const string TryWriteState = "TryWriteStateAsync";

        /// <summary>The name of the base method that reads a record.</summary>
        internal const string ReadRecord = "ReadRecordAsync";

        /// <summary>The name of the base method that writes a record.</summary>
        internal const string WriteRecord = "WriteRecordAsync";

        /// <summary>The name of the base method that deletes records.</summary>
        internal const string DeleteRecords = "DeleteRecordsAsync";

        /// <summary>The name of the base method that searches records.</summary>
        internal const string SearchRecords = "SearchRecordsAsync";
    }

    /// <summary>
    /// Pairs of questions, stored then asked, where a store that builds its own exact-match key (with a database collation, <c>lower()</c>,
    /// NFKC or its own white-space rule) can disagree with the shared normalizer.
    /// </summary>
    internal static class Unicode
    {
        /// <summary>The pairs: composed and decomposed accents, full-width letters, accented capitals, the long s, the Kelvin sign, the sharp s, non-ASCII spaces, and text on several lines (joined, indented differently, and with other line endings).</summary>
        internal static readonly (string Stored, string Asked)[] Pairs =
        [
            ("Caf\u00E9 hours?", "Cafe\u0301 hours?"),
            ("\uFF21\uFF22\uFF23 plan?", "ABC plan?"),
            ("\u00C9t\u00E9 sale?", "\u00E9t\u00E9 sale?"),
            ("\u017Fize chart?", "Size chart?"),
            ("\u212A rating?", "k rating?"),
            ("Stra\u00DFe address?", "STRASSE address?"),
            ("Where\u00A0is\u3000it?", "Where is it?"),
            ("if x:\n    y()\nz()", "if x: y() z()"),
            ("if x:\n    y()\nz()", "if x:\n    y()\n    z()"),
            ("if x:\n    y()\nz()", "\nif x: \r\n    y()\r\nz()\r\n"),
        ];
    }

    /// <summary>The vector axes the tests use.</summary>
    internal static class Vectors
    {
        /// <summary>The factor that makes a test vector longer than unit length.</summary>
        internal const float Scale = 10f;

        /// <summary>A vector with no direction.</summary>
        internal static readonly float[] Zero = new float[Cache.Dimensions];

        /// <summary>A vector with a NaN component.</summary>
        internal static readonly float[] NotANumber = [float.NaN, 0f, 0f, 0f, 0f, 0f, 0f, 0f];

        /// <summary>A vector of the wrong length.</summary>
        internal static readonly float[] WrongLength = [1f, 0f, 0f];
    }

    /// <summary>Skip reasons.</summary>
    internal static class Skips
    {
        /// <summary>The store does not report tags.</summary>
        internal const string NoTags = "The store does not report StoreCapabilities.Tags.";

        /// <summary>The store does not report sources.</summary>
        internal const string NoSources = "The store does not report StoreCapabilities.Sources.";

        /// <summary>The store does not report the removal of a tenant.</summary>
        internal const string NoTenantRemoval = "The store does not report StoreCapabilities.TenantRemoval.";

        /// <summary>The store reports the removal of a tenant, so the refusal test does not apply.</summary>
        internal const string HasTenantRemoval = "The store reports StoreCapabilities.TenantRemoval, so it need not refuse to remove a tenant.";

        /// <summary>The store does not report time to live.</summary>
        internal const string NoTimeToLive = "The store does not report StoreCapabilities.TimeToLive.";

        /// <summary>The store does not report size limits.</summary>
        internal const string NoSizeLimits = "The store does not report StoreCapabilities.SizeLimits.";

        /// <summary>The store reports tags, so the refusal test does not apply.</summary>
        internal const string HasTags = "The store reports StoreCapabilities.Tags, so it need not refuse tags.";

        /// <summary>The store reports time to live, so the refusal test does not apply.</summary>
        internal const string HasTimeToLive = "The store reports StoreCapabilities.TimeToLive, so it need not refuse a time to live.";

        /// <summary>The store is not built on the store base class.</summary>
        internal const string NotAStoreBase = "The store does not derive from SemdisStoreBase.";

        /// <summary>The suite does not say that two stores of one cache share data.</summary>
        internal const string NoSharedData = "The suite does not set SharesDataBetweenStores.";

        /// <summary>The suite does not say that the store finds several candidates.</summary>
        internal const string OneCandidate = "The suite does not set FindsSeveralCandidates.";
    }

    /// <summary>Assertion messages.</summary>
    internal static class Messages
    {
        /// <summary>The store omitted the baseline.</summary>
        internal const string BaselineMissing = "A store factory must report StoreCapabilities.Baseline (exact lookup, semantic lookup and scope versions).";

        /// <summary>A second store was asked for before a first one.</summary>
        internal const string NoStoreYet = "OpenSameCache needs a store: call CreateStore first.";
    }
}
