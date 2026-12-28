using System.Text;

namespace Semdis.Abstractions.Constants;

/// <summary>Constants shared by the Semdis.Abstractions package.</summary>
internal static class AbstractionsConstants
{
    /// <summary>Limits on cache entry options.</summary>
    internal static class Limits
    {
        /// <summary>The most tags one entry may carry.</summary>
        internal const int MaxTags = 16;

        /// <summary>The longest tag allowed, in characters.</summary>
        internal const int MaxTagLength = 128;

        /// <summary>The most sources one entry may have, and so the most source tags it may carry beside its own tags.</summary>
        internal const int MaxSources = 64;

        /// <summary>The longest id of a source, in characters.</summary>
        internal const int MaxSourceIdLength = 512;

        /// <summary>The longest link of a source, in characters.</summary>
        internal const int MaxSourceUriLength = 2048;

        /// <summary>The longest title of a source, in characters.</summary>
        internal const int MaxSourceTitleLength = 512;

        /// <summary>The longest version of a source, in characters.</summary>
        internal const int MaxSourceVersionLength = 128;

        /// <summary>The expiry of a stored record that never expires, in microseconds since 1970: 2^53 - 1.</summary>
        internal const long NeverExpires = 9007199254740991;
    }

    /// <summary>The stored form of the sources of an entry.</summary>
    internal static class Sources
    {
        /// <summary>The start of the tag an entry carries for each source; the hash of the source's id follows.</summary>
        internal const string TagPrefix = "semdis:source:";

        /// <summary>The property for the format number.</summary>
        internal const string FormatProperty = "v";

        /// <summary>The format. A reader that does not know the number reports a miss, so any change to what a source can say takes a new one.</summary>
        internal const int Format = 1;

        /// <summary>The deepest nesting of one metadata value.</summary>
        internal const int MaxMetadataDepth = 64;

        /// <summary>The deepest nesting that is read back: a metadata value inside the list of sources.</summary>
        internal const int MaxDepth = MaxMetadataDepth + 8;

        /// <summary>The property for the list of sources.</summary>
        internal const string ListProperty = "s";

        /// <summary>The property for a source's id.</summary>
        internal const string IdProperty = "id";

        /// <summary>The property for a source's link.</summary>
        internal const string UriProperty = "uri";

        /// <summary>The property for a source's title.</summary>
        internal const string TitleProperty = "title";

        /// <summary>The property for a source's version.</summary>
        internal const string VersionProperty = "version";

        /// <summary>The property for a source's passage.</summary>
        internal const string PassageProperty = "passage";

        /// <summary>The property for the parts of the answer that cite a source.</summary>
        internal const string CitationsProperty = "at";

        /// <summary>The property for a source's other fields.</summary>
        internal const string MetadataProperty = "meta";
    }

    /// <summary>The stored form of the token usage of an entry.</summary>
    internal static class Usage
    {
        /// <summary>Between two numbers.</summary>
        internal const char Separator = ',';
    }

    /// <summary>The protocol of the store base class.</summary>
    internal static class Store
    {
        /// <summary>The most times one invalidation tries to write the scope state.</summary>
        internal const int MaxInvalidationAttempts = 100;

        /// <summary>The number of attempts of one invalidation that follow a lost one at once, before a random wait is added.</summary>
        internal const int ImmediateInvalidationAttempts = 8;

        /// <summary>The longest random wait after a lost attempt: 1 millisecond at first, doubled each time up to this.</summary>
        internal const int MaxInvalidationDelayMilliseconds = 1000;

        /// <summary>The most times that first millisecond is doubled, which keeps the shift in range.</summary>
        internal const int MaxDelayDoublings = 10;

        /// <summary>How many of the latest state writes a scope state remembers, so a writer can tell that its write was applied.</summary>
        internal const int RecentWrites = 16;

        /// <summary>The format of the id of one state write.</summary>
        internal const string WriteIdFormat = "N";

        /// <summary>The most marks a scope state holds before the oldest are folded into its floor.</summary>
        internal const int MaxMarks = 128;

        /// <summary>The number of marks left after that.</summary>
        internal const int KeptMarks = 64;

        /// <summary>The most records one delete call is given.</summary>
        internal const int DeleteBatch = 100;

        /// <summary>The most records the first search of a semantic lookup asks for, so that a huge count never reaches the database.</summary>
        internal const int MaxFirstSearchLimit = 64;

        /// <summary>The factor the number grows by when the search found too few that can be read.</summary>
        internal const int SearchLimitGrowth = 8;

        /// <summary>How far below the threshold a database's lowest score may be while the lookup still asks for more records.</summary>
        internal const float SearchScoreSlack = 1e-4f;

        /// <summary>Semantic scores at least this large are reported as exactly 1.</summary>
        internal const float RoundsToOne = 1f - 1e-5f;

        /// <summary>The mark of one exact-match key: this prefix, then the key.</summary>
        internal const string KeyMarkPrefix = "k:";

        /// <summary>The mark of one tag: this prefix, then the tag's hash.</summary>
        internal const string TagMarkPrefix = "t:";

        /// <summary>Between the exact-match mode and the storage key in the text that is hashed to a record key.</summary>
        internal const char ModeSeparator = ':';

        /// <summary>The format of the details of a record, which is their first part. Details of another format hide the record once its tenant was removed.</summary>
        internal const string DetailsFormat = "1";

        /// <summary>Between two parts of the details of a record.</summary>
        internal const char DetailsSeparator = ':';

        /// <summary>The state property for the format of the state.</summary>
        internal const string FormatProperty = "format";

        /// <summary>The format of the state. Any change to what a state can say takes a new number.</summary>
        internal const int StateFormat = 1;

        /// <summary>The state property for the version below which every record is invalidated.</summary>
        internal const string FloorProperty = "floor";

        /// <summary>The state property for the marks.</summary>
        internal const string MarksProperty = "marks";

        /// <summary>The state property for the latest write ids.</summary>
        internal const string WritesProperty = "writes";
    }

    /// <summary>The parts of an entry id that hold the time it was created.</summary>
    internal static class EntryId
    {
        /// <summary>The UUID version that starts with a time.</summary>
        internal const int TimeOrderedVersion = 7;

        /// <summary>The number of bytes in an id.</summary>
        internal const int ByteCount = 16;

        /// <summary>The number of bits that follow the time in the first 64 bits of the id. The time takes 48, as milliseconds since 1970.</summary>
        internal const int BitsAfterTime = 16;
    }

    /// <summary>Values used to fingerprint a cache scope.</summary>
    internal static class Fingerprint
    {
        /// <summary>The domain separator written before the scope fields.</summary>
        internal const string Domain = "Semdis.CacheScope\0v1\0";

        /// <summary>The version prefix of the fingerprint text.</summary>
        internal const string Prefix = "v1:";

        /// <summary>The domain separator written before a tenant id.</summary>
        internal const string TenantDomain = "Semdis.Tenant\0v1\0";

        /// <summary>The version prefix of the fingerprint text of a tenant. It differs from <see cref="Prefix"/>, so a store can keep both kinds as keys in one place.</summary>
        internal const string TenantPrefix = "t1:";

        /// <summary>The number of bytes in a little-endian 32-bit integer.</summary>
        internal const int Int32ByteCount = 4;
    }

    /// <summary>Fixed exception and validation messages.</summary>
    internal static class Messages
    {
        /// <summary>Message for text that contains an unpaired surrogate.</summary>
        internal const string UnpairedSurrogate = "The value contains an unpaired surrogate character.";

        /// <summary>Composite format for a part of a source that is too long: the most characters allowed.</summary>
        internal const string SourceTextTooLongFormat = "The value must be at most {0} characters.";

        /// <summary>The parsed form of <see cref="SourceTextTooLongFormat"/>, cached for repeated use.</summary>
        internal static readonly CompositeFormat SourceTextTooLong = CompositeFormat.Parse(SourceTextTooLongFormat);

        /// <summary>Message for a citation that is not a part of a text.</summary>
        internal const string SourceSpanInvalid = "A citation must not start before the answer or end before it starts.";

        /// <summary>Composite format for a metadata value that cannot be kept: the deepest nesting allowed.</summary>
        internal const string SourceMetadataInvalidFormat = "A metadata value must be a JSON value with well-formed text, nested at most {0} levels deep.";

        /// <summary>The parsed form of <see cref="SourceMetadataInvalidFormat"/>, cached for repeated use.</summary>
        internal static readonly CompositeFormat SourceMetadataInvalid = CompositeFormat.Parse(SourceMetadataInvalidFormat);

        /// <summary>Message for a list of sources given to a store whose cache keeps none.</summary>
        internal const string SourcesNotKept = "The response has no answer, only sources, and the cache saves none.";

        /// <summary>Message for a list of sources with a null in it.</summary>
        internal const string SourceNull = "A source is null.";

        /// <summary>Message for a response with neither an answer nor a source.</summary>
        internal const string NoAnswerAndNoSources = "A response without an answer must have at least one source.";

        /// <summary>Message for a canonical form that never fit the growing buffer.</summary>
        internal const string CanonicalFormTooLong = "The canonical form did not fit the buffer after repeated growth.";

        /// <summary>Message for a normalizer whose comparer has no matching storage key.</summary>
        internal const string StorageKeyNotSupported = "GetStorageKey only supports the Ordinal and OrdinalIgnoreCase comparers. Override it to supply a key that matches KeyComparer.";

        /// <summary>Composite format for the entry-too-large message: estimated bytes, then limit bytes.</summary>
        internal const string EntryTooLargeFormat = "The entry's estimated size of {0} bytes exceeds the cache's limit of {1} bytes.";

        /// <summary>The parsed form of <see cref="EntryTooLargeFormat"/>, cached for repeated use.</summary>
        internal static readonly CompositeFormat EntryTooLarge = CompositeFormat.Parse(EntryTooLargeFormat);

        /// <summary>Composite format for the message of a store factory that returned no store: factory type name, then cache name.</summary>
        internal const string StoreFactoryReturnedNullFormat = "Store factory '{0}' returned no store for cache '{1}'.";

        /// <summary>The parsed form of <see cref="StoreFactoryReturnedNullFormat"/>, cached for repeated use.</summary>
        internal static readonly CompositeFormat StoreFactoryReturnedNull = CompositeFormat.Parse(StoreFactoryReturnedNullFormat);

        /// <summary>Composite format for an invalid tag: the longest tag allowed. Same text as the in-memory store's message.</summary>
        internal const string TagInvalidFormat = "Each tag must be 1 to {0} characters with no leading or trailing white space.";

        /// <summary>The parsed form of <see cref="TagInvalidFormat"/>, cached for repeated use.</summary>
        internal static readonly CompositeFormat TagInvalid = CompositeFormat.Parse(TagInvalidFormat);

        /// <summary>Composite format for too many distinct tags: the most tags allowed. Same text as the in-memory store's message.</summary>
        internal const string TooManyTagsFormat = "An entry may have at most {0} tags.";

        /// <summary>The parsed form of <see cref="TooManyTagsFormat"/>, cached for repeated use.</summary>
        internal static readonly CompositeFormat TooManyTags = CompositeFormat.Parse(TooManyTagsFormat);

        /// <summary>Message for a time to live that is neither positive nor infinite. Same text as the in-memory store's message.</summary>
        internal const string TimeToLiveInvalid = "The time to live must be positive or infinite.";

        /// <summary>Message for an embedding with NaN, infinite or overflowing values.</summary>
        internal const string EmbeddingNotFinite = "The embedding contains NaN or infinite values, or its magnitude is too large.";

        /// <summary>Message for a zero or vanishingly small embedding.</summary>
        internal const string EmbeddingZeroOrTooSmall = "The embedding is a zero vector or its magnitude is too small.";

        /// <summary>Message for a version token given to the store method that cannot report a stale scope.</summary>
        internal const string StoreCannotReportStaleScope = "StoreAsync cannot report a stale scope. Use TryStoreAsync with ExpectedScopeVersion.";

        /// <summary>Message for a question that has no storage key.</summary>
        internal const string QuestionOnlyWhiteSpace = "The question is only white space.";

        /// <summary>Message for a similarity threshold outside its range.</summary>
        internal const string SimilarityThreshold = "The similarity threshold must be greater than 0 and at most 1.";

        /// <summary>Message for a scope state that another format of this package wrote.</summary>
        internal const string UnknownStateFormat = "The scope state has a format that this version of Semdis.Abstractions does not know. Upgrade every instance that uses this database.";

        /// <summary>Composite format for a store or cache that cannot remove a tenant: its type name.</summary>
        internal const string TenantRemovalNotSupportedFormat = "'{0}' does not support RemoveTenantAsync. Nothing was removed. A store that supports it reports StoreCapabilities.TenantRemoval, and a store decorator or a cache of your own must pass the call on.";

        /// <summary>The parsed form of <see cref="TenantRemovalNotSupportedFormat"/>, cached for repeated use.</summary>
        internal static readonly CompositeFormat TenantRemovalNotSupported = CompositeFormat.Parse(TenantRemovalNotSupportedFormat);

        /// <summary>Message for an invalidation whose state write never succeeded.</summary>
        internal const string InvalidationNotCommitted = "The invalidation could not be confirmed: the scope state was not written after many attempts.";
    }

    /// <summary>Text characters used when canonicalizing questions.</summary>
    internal static class Text
    {
        /// <summary>A single space.</summary>
        internal const char Space = ' ';

        /// <summary>Two consecutive spaces.</summary>
        internal const string DoubleSpace = "  ";

        /// <summary>The line break of canonical text.</summary>
        internal const char LineFeed = '\n';

        /// <summary>A carriage return; followed by a line feed it is one line break.</summary>
        internal const char CarriageReturn = '\r';

        /// <summary>The line breaks that canonical text writes as a line feed: CR, next line, line separator and paragraph separator.</summary>
        internal const string OtherLineBreaks = "\r\u0085\u2028\u2029";

        /// <summary>Every line break: the line feed and <see cref="OtherLineBreaks"/>.</summary>
        internal const string LineBreaks = "\n" + OtherLineBreaks;
    }

    /// <summary>Unicode ranges.</summary>
    internal static class Unicode
    {
        /// <summary>The first character of the Hangul Jamo block.</summary>
        internal const int HangulJamoStart = 0x1100;

        /// <summary>The last character of the Hangul Jamo block.</summary>
        internal const int HangulJamoEnd = 0x11FF;
    }

    /// <summary>Limits for the default canonicalization buffer growth.</summary>
    internal static class Buffers
    {
        /// <summary>The most times the default canonicalization buffer is doubled before giving up.</summary>
        internal const int MaxGrowthAttempts = 8;

        /// <summary>The smallest buffer the default canonicalization starts with, in characters.</summary>
        internal const int MinimumLength = 16;

        /// <summary>The factor the default canonicalization buffer grows by on each attempt.</summary>
        internal const int GrowthFactor = 2;

        /// <summary>The most UTF-16 code units one Unicode scalar value takes (a surrogate pair).</summary>
        internal const int MaxUtf16PerRune = 2;
    }

    /// <summary>Default values.</summary>
    internal static class Defaults
    {
        /// <summary>The similarity reported for an exact hit.</summary>
        internal const float ExactMatchSimilarity = 1f;
    }

    /// <summary>Diagnostic identifiers.</summary>
    internal static class Diagnostics
    {
        /// <summary>The diagnostic id of the experimental extension interfaces.</summary>
        internal const string ExperimentalId = "SEMDIS001";
    }
}
