using Semdis.Abstractions.Matching;

namespace Semdis.InMemory.Constants;

/// <summary>Constants shared by the Semdis.InMemory package.</summary>
internal static class InMemoryConstants
{
    /// <summary>Default option values.</summary>
    internal static class Defaults
    {
        /// <summary>The default exact match mode. Mirrors the default of the Semdis package, which cannot see this class.</summary>
        internal const ExactMatchMode ExactMatch = ExactMatchMode.Normalized;
    }

    /// <summary>Tuning values of the store.</summary>
    internal static class Store
    {
        /// <summary>Expired entries a single write removes before returning.</summary>
        internal const int DrainPerWrite = 64;

        /// <summary>How long a removal by tag keeps lookups of the scope waiting before it lets them run. Its last entry can take a little longer.</summary>
        internal static readonly TimeSpan MaxRemovalHold = TimeSpan.FromMilliseconds(5);

        /// <summary>Empty partitions tolerated beyond the entry count before a write sweeps them.</summary>
        internal const int EmptyPartitionSlack = 1024;

        /// <summary>
        /// The most scopes without a partition whose last version the store remembers individually. Past it the store
        /// raises its cache-wide version floor instead and forgets them, so memory stays bounded.
        /// </summary>
        internal const int AbsentScopeVersionCap = 1024;

        /// <summary>Extra reprieves the eviction loop grants on top of the live entry count.</summary>
        internal const int EvictionReprieveSlack = 16;

        /// <summary>Slack added to the futile-victim limit of the eviction loop.</summary>
        internal const int FutileSlack = 1024;
    }

    /// <summary>Buffer sizes.</summary>
    internal static class Buffers
    {
        /// <summary>Questions up to this length are canonicalized on the stack during lookups.</summary>
        internal const int StackBufferLength = 512;
    }

    /// <summary>Byte costs used by the default size estimator.</summary>
    internal static class SizeEstimator
    {
        /// <summary>
        /// Fixed per-entry cost: entry object 96, response object 32, partition dictionary entry 40,
        /// dense list slot 8, id index node 48, eviction queue slot 8.
        /// </summary>
        internal const long FixedOverhead = 232;

        /// <summary>The expiry heap node of an entry with a time to live.</summary>
        internal const long ExpiryNodeBytes = 24;

        /// <summary>The tag array header (24) plus the read-only wrapper callers see (24).</summary>
        internal const long TagArrayBytes = 48;

        /// <summary>Each tag's array slot.</summary>
        internal const long TagSlotBytes = 8;

        /// <summary>
        /// Each tag's place in the tag index. The real cost is about 35 to 80 bytes, or about 115 when exactly two entries share the tag; an
        /// entry is measured before the index knows which, so this charges the usual upper end.
        /// </summary>
        internal const long TagIndexBytes = 80;

        /// <summary>The token usage of an answer: its object (48) and the reference to it (8).</summary>
        internal const long UsageBytes = 56;

        /// <summary>The list of an answer's sources: array header (24) and read-only wrapper (24).</summary>
        internal const long SourceListBytes = 48;

        /// <summary>One source: its object (72) and its list slot (8).</summary>
        internal const long SourceBytes = 80;

        /// <summary>The citations of a source: array header (24) and read-only wrapper (24).</summary>
        internal const long CitationListBytes = 48;

        /// <summary>One citation.</summary>
        internal const long CitationBytes = 8;

        /// <summary>The dictionary of a source's metadata: its object (80), its bucket and entry array headers (48) and the read-only wrapper (40).</summary>
        internal const long MetadataBytes = 168;

        /// <summary>One metadata value: its dictionary entry (40) with its bucket (4), and the parsed document it holds, without its text (about 200).</summary>
        internal const long MetadataValueBytes = 244;

        /// <summary>The fixed part of a string: 8 header, 8 method table, 4 length, 2 terminator.</summary>
        internal const long StringHeaderBytes = 22;

        /// <summary>The bytes of one character.</summary>
        internal const long CharBytes = 2;

        /// <summary>The fixed part of a float array: 16 header, 8 length and padding.</summary>
        internal const long ArrayHeaderBytes = 24;

        /// <summary>The bytes of one float.</summary>
        internal const long FloatBytes = 4;

        /// <summary>The mask that rounds a size up to a multiple of 8.</summary>
        internal const long AlignmentMask = 7;
    }

    /// <summary>Similarity scoring values.</summary>
    internal static class Scoring
    {
        /// <summary>Scores this close to 1 are reported as exactly 1 (absorbs float rounding).</summary>
        internal const float NearIdenticalTolerance = 1e-5f;
    }

    /// <summary>Values of the flat vector index.</summary>
    internal static class FlatIndex
    {
        /// <summary>The initial number of vector slots.</summary>
        internal const int InitialCapacity = 4;
    }

    /// <summary>Values of the two-step vector index.</summary>
    internal static class TwoStepIndex
    {
        /// <summary>The default scope size at which compressed copies start.</summary>
        internal const int DefaultMinEntries = 256;

        /// <summary>The smallest scope size at which compressed copies may start. Two of the largest blocks, so a scope that has copies always fills at least one.</summary>
        internal const int LowestMinEntries = 2 * MaxRowsPerBlock;

        /// <summary>Vectors shorter than this stay on the flat scan.</summary>
        internal const int MinDimensions = 192;

        /// <summary>The slice is the vector length divided by this, rounded to <see cref="CodeAlignment"/>.</summary>
        internal const int SliceDivisor = 3;

        /// <summary>Compressed rows are a multiple of this many bytes, so the byte comparison needs no tail loop.</summary>
        internal const int CodeAlignment = 64;

        /// <summary>
        /// The most vectors in one block of compressed copies: one bit each in a 64-bit mask. Small, because a scope can leave most of one block unused,
        /// which the size estimate does not see, and a cache can hold thousands of scopes.
        /// </summary>
        internal const int MaxRowsPerBlock = 64;

        /// <summary>The fewest vectors in one block: the first step compares four at a time.</summary>
        internal const int MinRowsPerBlock = 4;

        /// <summary>Blocks of long vectors get fewer rows, so no array reaches the large object heap (85,000 bytes), which only a full collection cleans up.</summary>
        internal const int MaxArrayBytes = 80_000;

        /// <summary>
        /// The most code bytes in one block, which bounds what a scope can leave unused. Vectors too long for even <see cref="MinRowsPerBlock"/> rows
        /// stay on the flat scan. That also keeps every part far below the 133,144 bytes at which a 32-bit sum of code products could overflow.
        /// </summary>
        internal const int MaxBlockBytes = 100_000;

        /// <summary>The list of blocks gives memory back only while it has room for more than this many.</summary>
        internal const int SmallBlockList = 16;

        /// <summary>The measurements kept for each vector: step, error and length, as floats, for the slice and the rest.</summary>
        internal const long MeasurementBytes = 24;

        /// <summary>
        /// The objects around one block: the block itself 96, eight array headers 192, and up to four slots in the list 32. The list object and the
        /// slots of a list of up to <see cref="SmallBlockList"/> are not counted: about 200 bytes for each scope, like the scope's other bookkeeping.
        /// </summary>
        internal const long BlockOverheadBytes = 320;

        /// <summary>The largest code. Never 128, whose absolute value does not fit a signed byte.</summary>
        internal const float MaxCode = 127f;

        /// <summary>A part whose largest value is below this share of the vector's length is treated as zero; the margin is far larger.</summary>
        internal const float NegligiblePeak = 1e-10f;

        /// <summary>The rounding margin for each dimension: four times the unit roundoff of a float (2^-24).</summary>
        internal const float MarginPerDimension = 4f / (1 << 24);

        /// <summary>
        /// How far the squared length of a vector may be from 1. The rounding margin assumes length 1; anything further off, whatever
        /// the reason, gets the full comparison.
        /// </summary>
        internal const float UnitLengthTolerance = 0.01f;

        /// <summary>The error and length recorded for a part of a vector that must never be ruled out: far above every score, and safe to multiply.</summary>
        internal const float Unbounded = 1e30f;

        /// <summary>Compressed queries up to this many bytes live on the stack during lookups; longer ones use a pooled array.</summary>
        internal const int StackCodeLength = 4096;
    }

    /// <summary>Values of the HNSW vector index.</summary>
    internal static class HnswIndex
    {
        /// <summary>The default scope size at which the graph starts.</summary>
        internal const int DefaultMinEntries = 10_000;

        /// <summary>The smallest scope size at which the graph may start.</summary>
        internal const int LowestMinEntries = 128;

        /// <summary>The default number of links a new node gets on each level.</summary>
        internal const int DefaultMaxLinks = 16;

        /// <summary>The fewest links a new node may get. With fewer, lookups miss matches that are far above the threshold, and spare links are hard to find.</summary>
        internal const int LowestMaxLinks = 8;

        /// <summary>The most links a new node may get. It bounds the stack a removal uses, which grows with its square: about 16 KB here.</summary>
        internal const int HighestMaxLinks = 32;

        /// <summary>The default number of near nodes the links of a new node are chosen from.</summary>
        internal const int DefaultBuildCandidates = 100;

        /// <summary>The default number of live nodes a lookup collects.</summary>
        internal const int DefaultSearchCandidates = 64;

        /// <summary>The most nodes a write or a lookup may be told to collect. Far beyond any gain, it only stops a mistake from making every call slow.</summary>
        internal const int HighestCandidates = 1000;

        /// <summary>
        /// How many vectors one write links while the graph is behind. More than one, or the graph would never catch up with new entries; few,
        /// so the write stays short.
        /// </summary>
        internal const int LinkedPerWrite = 4;

        /// <summary>
        /// How often a link may be handed on to find a node with a spare link or room. With the fewest links allowed, 200,000 nodes over their limit needed
        /// 8 at most, and each further step was about three times rarer. The limit keeps the time of a write bounded; past it the farthest link is dropped.
        /// </summary>
        internal const int MaxHandovers = 32;

        /// <summary>
        /// A lookup gives up on the graph and scans when it has met more than one expired node for this many slots. A node in the graph takes about as
        /// long as 7 vectors in a scan, so by then the walk has taken about as long as the scan will.
        /// </summary>
        internal const int SlotsPerExpiredNode = 8;

        /// <summary>The room for nodes still to be looked at when a search starts. It grows when many expired entries are in the way.</summary>
        internal const int InitialOpenNodes = 1024;

        /// <summary>The start of the sequence that levels are drawn from; any value but 0 works.</summary>
        internal const uint LevelSeed = 2_463_534_242;

        /// <summary>
        /// The places of one vector in the lists of the graph: a node takes 12 bytes and a slot 12, twice, because lists that grow by doubling can be
        /// half empty.
        /// </summary>
        internal const long ListBytes = 48;
    }

    /// <summary>Values of partition storage.</summary>
    internal static class PartitionStorage
    {
        /// <summary>The initial number of expiry timestamp slots.</summary>
        internal const int InitialExpiryCapacity = 4;

        /// <summary>The longest a run of short writes waits for queued lookups to start. New ones can keep coming, so the wait needs an end.</summary>
        internal static readonly TimeSpan MaxReaderHandover = TimeSpan.FromMilliseconds(1);
    }

    /// <summary>Values of the expiry heap.</summary>
    internal static class ExpiryHeap
    {
        /// <summary>Slack added to twice the live count before the heap is rebuilt.</summary>
        internal const int HeapSlack = 1024;
    }

    /// <summary>Values of the eviction queue.</summary>
    internal static class EvictionQueue
    {
        /// <summary>Slack added to twice the live count before the queue is rebuilt.</summary>
        internal const int QueueSlack = 1024;

        /// <summary>The same slack for the queue of one tenant. Small, because there can be thousands of tenants and no limit counts these slots.</summary>
        internal const int TenantQueueSlack = 16;

        /// <summary>Decimals kept of a tenant's share before it is rounded down: enough for any real share, too few for the error of a double.</summary>
        internal const int TenantShareDecimals = 6;
    }

    /// <summary>Fixed exception and validation messages.</summary>
    internal static class Messages
    {
        /// <summary>Message for a similarity threshold outside (0, 1].</summary>
        internal const string SimilarityThreshold = "The similarity threshold must be greater than 0 and at most 1.";

        /// <summary>Message for an undefined exact match mode.</summary>
        internal const string UnknownExactMatchMode = "Unknown exact match mode.";

        /// <summary>Message for a non-positive time to live.</summary>
        internal const string TimeToLiveInvalid = "The time to live must be positive or infinite.";

        /// <summary>Message for a non-positive entry limit.</summary>
        internal const string MaxEntriesPositive = "MaxEntries must be positive.";

        /// <summary>Message for a non-positive byte limit.</summary>
        internal const string MaxBytesPositive = "MaxBytes must be positive.";

        /// <summary>Message for a non-positive single-entry byte limit.</summary>
        internal const string MaxEntryBytesPositive = "MaxEntryBytes must be positive.";

        /// <summary>Message for a single-entry limit above the total limit.</summary>
        internal const string MaxEntryBytesExceedsMaxBytes = "MaxEntryBytes must not exceed MaxBytes.";

        /// <summary>Message for a tenant share outside (0, 1].</summary>
        internal const string MaxTenantShareRange = "MaxTenantShare must be greater than 0 and at most 1.";

        /// <summary>Message for a tenant share without a limit to take it of.</summary>
        internal const string MaxTenantShareNeedsLimit = "MaxTenantShare is a share of MaxEntries and MaxBytes. Set at least one of them.";

        /// <summary>Message for a tenant share that leaves no room for an entry.</summary>
        internal const string MaxTenantShareBelowOneEntry = "MaxTenantShare of MaxEntries must be at least one entry.";

        /// <summary>Message for tenant accounting that disagrees with the entries.</summary>
        internal const string TenantUsageDrifted = "The accounting of tenants disagrees with the linked entries.";

        /// <summary>Message for a two-step index that starts at too small a scope.</summary>
        internal const string TwoStepMinEntries = "MinEntries of the two-step index must be at least 128.";

        /// <summary>Message for a two-step index with an unusable slice.</summary>
        internal const string TwoStepSliceDimensions = "SliceDimensions of the two-step index must be a positive multiple of 64, or unset.";

        /// <summary>Message for an HNSW index that starts at too small a scope.</summary>
        internal const string HnswMinEntries = "MinEntries of the HNSW index must be at least 128.";

        /// <summary>Message for an HNSW index with too few or too many links.</summary>
        internal const string HnswMaxLinks = "MaxLinks of the HNSW index must be from 8 to 32.";

        /// <summary>Message for an HNSW index that chooses links from too few or too many candidates.</summary>
        internal const string HnswBuildCandidates = "BuildCandidates of the HNSW index must be from MaxLinks to 1000.";

        /// <summary>Message for an HNSW index whose lookups collect too few or too many candidates.</summary>
        internal const string HnswSearchCandidates = "SearchCandidates of the HNSW index must be from 1 to 1000.";

        /// <summary>A vector or a query given to an index has the wrong length.</summary>
        internal const string IndexVectorLength = "The vector must have as many components as the index has dimensions.";

        /// <summary>Message for a stale scope reported to a plain store call.</summary>
        internal const string StoreCannotReportStaleScope = "Store cannot report a stale scope. Use TryStore with ExpectedScopeVersion.";

        /// <summary>Message for a question without content.</summary>
        internal const string WhiteSpaceQuestion = "The question must contain a non-white-space character.";

        /// <summary>Message for index and entry list sizes that differ.</summary>
        internal const string IndexAndEntrySizesDiffer = "Index and entry list sizes differ.";

        /// <summary>Message for a linked entry that disagrees with the indexes.</summary>
        internal const string LinkedEntryInconsistent = "A linked entry is inconsistent with the indexes.";

        /// <summary>Message for an absent-scope version record that grew past its cap.</summary>
        internal const string AbsentVersionsOverCap = "The absent-scope version record holds more scopes than its cap.";

        /// <summary>Message for an absent-scope version record kept for a scope that has a published partition.</summary>
        internal const string AbsentVersionForPublishedPartition = "An absent-scope version is recorded for a scope that has a published partition.";

        /// <summary>Message for a vector index and entry list that differ in size.</summary>
        internal const string VectorIndexAndEntryListSizesDiffer = "Vector index and entry list sizes differ.";

        /// <summary>Message for expiry timestamps that do not line up with the entry list.</summary>
        internal const string ExpiryTimestampsNotAligned = "Expiry timestamps are not aligned with the entry list.";

        /// <summary>Message for a tag index that does not hold exactly the tags of the entries.</summary>
        internal const string TagIndexAndEntriesDiffer = "The tag index does not match the tags of the entries.";
    }
}
