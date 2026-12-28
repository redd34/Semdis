using System.Collections.Frozen;
using Semdis.Extensions.AI.Options;

namespace Semdis.Extensions.AI.Constants;

/// <summary>Every constant of the Semdis.Extensions.AI package: option defaults, limits, codes, telemetry names, fingerprint tags, log templates and fixed messages.</summary>
internal static class ChatConstants
{
    /// <summary>Default values.</summary>
    internal static class Defaults
    {
        /// <summary>The name of the cache that unkeyed resolution falls back to.</summary>
        internal const string CacheName = "default";

        /// <summary>The tenant id of a single-tenant scope resolver when none is given.</summary>
        internal const string TenantId = "default";

        /// <summary>The assembly of Microsoft's service provider.</summary>
        internal const string ContainerAssembly = "Microsoft.Extensions.DependencyInjection";

        /// <summary>Defaults of <see cref="SemdisChatOptions"/>.</summary>
        internal static class Options
        {
            internal const SemdisChatMode Mode = SemdisChatMode.Observe;
            internal const bool ConcurrentProbe = true;
            internal const bool ObserveStreaming = true;
            internal const float MaxTemperature = 0.2f;
            internal const UnsetTemperaturePolicy UnsetTemperature = UnsetTemperaturePolicy.Bypass;
            internal const int MaxQuestionChars = 4_096;
            internal const int MaxSemanticQuestionChars = 512;
            internal const int MaxAdmitChars = 16_384;
            internal const int MaxStreamBufferChars = 16_384;
            internal const bool RequireFinishReasonStop = true;
            internal const int MaxCapturedChars = 256;
            internal const int ReplayChunkChars = 32;
            internal const int MaxCandidates = 1;
            internal static readonly TimeSpan LogThrottle = TimeSpan.FromSeconds(30);
        }

        /// <summary>Defaults of <see cref="SemdisChatTimeouts"/>.</summary>
        internal static class Timeouts
        {
            internal static readonly TimeSpan ScopeResolution = TimeSpan.FromMilliseconds(50);
            internal static readonly TimeSpan ExactLookup = TimeSpan.FromMilliseconds(25);
            internal static readonly TimeSpan Embedding = TimeSpan.FromMilliseconds(300);
            internal static readonly TimeSpan ObserveEmbedding = TimeSpan.FromSeconds(5);
            internal static readonly TimeSpan SemanticLookup = TimeSpan.FromMilliseconds(50);
            internal static readonly TimeSpan Admission = TimeSpan.FromMilliseconds(100);
            internal static readonly TimeSpan MaxPostProviderWait = TimeSpan.FromMilliseconds(100);
            internal static readonly TimeSpan TotalPreProviderBudget = TimeSpan.FromMilliseconds(400);
            internal static readonly TimeSpan Verifier = TimeSpan.FromMilliseconds(100);
        }

        /// <summary>Defaults of <see cref="SemdisChatBypassToggles"/>: every built-in rule is active.</summary>
        internal static class BypassToggles
        {
            internal const bool Tools = true;
            internal const bool NonTextContent = true;
            internal const bool ConversationId = true;
            internal const bool MultiTurn = true;
            internal const bool Temperature = true;
            internal const bool RawRepresentation = true;
            internal const bool UnknownAdditionalProperties = true;
            internal const bool BackgroundResponses = true;
        }
    }

    /// <summary>Numeric limits.</summary>
    internal static class Limits
    {
        internal const float MinTemperature = 0f;
        internal const float MaxTemperature = 2f;
        internal const int MinCapturedChars = 1;
        internal const int MaxCapturedChars = 4096;
        internal const int MinReplayChunkChars = 1;
        internal const int MaxReplayChunkChars = 4096;
        internal const int MinCandidates = 1;
        internal const int MaxCandidates = 8;
        internal const int MaxRejectionCodeChars = 64;

        /// <summary>The most characters and places that the citations of one answer may take together while they are collected. A cache saves far less.</summary>
        internal const int MaxCitationChars = 1_000_000;
        internal static readonly TimeSpan MaxTimeout = TimeSpan.FromSeconds(30);
    }

    /// <summary>Configuration section names.</summary>
    internal static class Configuration
    {
        internal const string DefaultsSection = "Defaults";
        internal const string CachesSection = "Caches";
        internal const string ChatSection = "Chat";
    }

    /// <summary>Short codes that explain a bypass or an admission decision.</summary>
    internal static class Codes
    {
        /// <summary>Stable snake_case bypass reason codes.</summary>
        internal static class Bypass
        {
            internal const string ModeBypass = "mode_bypass";
            internal const string StreamingDisabled = "streaming_disabled";
            internal const string Background = "background_response";
            internal const string ContinuationToken = "continuation_token";
            internal const string ConversationId = "conversation_id";
            internal const string Tools = "tools";
            internal const string ToolMode = "tool_mode";
            internal const string MultiTurn = "multi_turn";
            internal const string UnsupportedRole = "unsupported_role";
            internal const string NonText = "non_text";
            internal const string EmptyQuestion = "empty_question";
            internal const string QuestionTooLong = "question_too_long";
            internal const string QuestionNotSelected = "question_not_selected";
            internal const string Temperature = "temperature";
            internal const string TemperatureUnset = "temperature_unset";
            internal const string RawRepresentation = "raw_representation";
            internal const string UnknownProperties = "unknown_properties";
            internal const string UnknownOptions = "unknown_options";
            internal const string ProviderUnknown = "provider_unknown";
            internal const string FingerprintUnavailable = "fingerprint_unavailable";
            internal const string ScopeUnresolved = "scope_unresolved";
            internal const string ScopeError = "scope_error";
            internal const string ScopeTimeout = "scope_timeout";
            internal const string EligibilityError = "eligibility_error";
        }

        /// <summary>Admission decision codes.</summary>
        internal static class Admission
        {
            internal const string Allowed = "allowed";
            internal const string FinishReason = "finish_reason";
            internal const string FinishReasonMissing = "finish_reason_missing";
            internal const string NoSingleAssistantMessage = "no_single_assistant_message";
            internal const string NonText = "non_text";
            internal const string UnsupportedCitation = "unsupported_citation";
            internal const string ContinuationToken = "continuation_token";
            internal const string ConversationId = "conversation_id";
            internal const string Background = "background";
            internal const string TooLarge = "too_large";
            internal const string Empty = "empty";
            internal const string Rejected = "rejected";
            internal const string ProbeIncomplete = "probe_incomplete";
        }

        /// <summary>Codes of the serve mode: why a hit was not served.</summary>
        internal static class Serve
        {
            internal const string VerifierRejected = "verifier_rejected";
            internal const string VerifierTimeout = "verifier_timeout";
            internal const string VerifierError = "verifier_error";
            internal const string BudgetExhausted = "budget_exhausted";
            internal const string ReplayError = "replay_error";
            internal const string BelowServeThreshold = "below_serve_threshold";

            /// <summary>The matching entry is only a list of sources, without an answer.</summary>
            internal const string NoAnswer = "no_answer";

            /// <summary>The answer had sources, and the cache does not return them any more.</summary>
            internal const string SourcesMissing = "sources_missing";

            /// <summary>The answer is older than the option allows.</summary>
            internal const string TooOld = "too_old";

            /// <summary>The option limits the age, and the entry does not say when it was stored.</summary>
            internal const string AgeUnknown = "age_unknown";

            /// <summary>The two questions do not have the same numbers in the same order.</summary>
            internal const string NumbersDiffer = "numbers_differ";

            /// <summary>Only one of the two questions has a negation.</summary>
            internal const string NegationDiffers = "negation_differs";
        }
    }

    /// <summary>What the check for numbers and negation reads in a question.</summary>
    internal static class QuestionWords
    {
        /// <summary>
        /// A number or a word. A sign counts only when no letter or digit is before it, so <c>gpt-4</c> and <c>2024-01-02</c> have none. A currency sign can
        /// follow it (<c>-$5</c>). A point or comma in front (<c>.5</c>) counts under the same rule, but not after another one, so <c>...5</c> is 5.
        /// </summary>
        internal const string TokenPattern = @"(?:(?<![\p{L}\p{N}])[-\u2212]\p{Sc}?)?(?:(?<![\p{L}\p{N}.,])[.,])?\d+(?:[.,]\d+)*|\p{L}+(?:['\u2019]\p{L}+)*";
        internal const int TokenTimeoutMilliseconds = 100;
        internal const char Apostrophe = '\'';
        internal const char CurlyApostrophe = '\u2019';
        internal const char Minus = '-';
        internal const char MinusSign = '\u2212';

        /// <summary>The end of <c>isn't</c>, <c>can't</c> and the like.</summary>
        internal const string NegationEnding = "n't";

        /// <summary>
        /// Number words and what they are compared as. "One" and "second" are left out, because they often are not numbers. The large ones stay words,
        /// so that "5 million" is not "5 billion".
        /// </summary>
        internal static readonly FrozenDictionary<string, string> Numbers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["two"] = "2",
            ["three"] = "3",
            ["four"] = "4",
            ["five"] = "5",
            ["six"] = "6",
            ["seven"] = "7",
            ["eight"] = "8",
            ["nine"] = "9",
            ["ten"] = "10",
            ["eleven"] = "11",
            ["twelve"] = "12",
            ["thirteen"] = "13",
            ["fourteen"] = "14",
            ["fifteen"] = "15",
            ["sixteen"] = "16",
            ["seventeen"] = "17",
            ["eighteen"] = "18",
            ["nineteen"] = "19",
            ["twenty"] = "20",
            ["thirty"] = "30",
            ["forty"] = "40",
            ["fifty"] = "50",
            ["sixty"] = "60",
            ["seventy"] = "70",
            ["eighty"] = "80",
            ["ninety"] = "90",
            ["hundred"] = "hundred",
            ["thousand"] = "thousand",
            ["million"] = "million",
            ["billion"] = "billion",
        }.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);

        /// <summary>Words that negate a question. The second half is what people type without the apostrophe.</summary>
        internal static readonly FrozenSet<string> Negations = new[]
        {
            "not",
            "no",
            "never",
            "without",
            "cannot",
            "neither",
            "nor",
            "none",
            "nothing",
            "nobody",
            "dont",
            "cant",
            "wont",
            "isnt",
            "arent",
            "doesnt",
            "didnt",
            "shouldnt",
            "couldnt",
            "wouldnt",
        }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>The additional properties that mark a served response.</summary>
    internal static class ServedMarker
    {
        internal const string ServedProperty = "semdis.served";
        internal const string MatchProperty = "semdis.served.match";
    }

    /// <summary>Admitted entries.</summary>
    internal static class Cache
    {
        /// <summary>The tag stored on every entry the observe mode admits.</summary>
        internal const string ObserveTag = "semdis:observe";

        /// <summary>The tag stored on every entry the serve mode admits.</summary>
        internal const string ServeTag = "semdis:serve";

        /// <summary>The tag stored on an entry that has sources, so that it is not served without them once the cache saves none any more.</summary>
        internal const string SourcesTag = "semdis:sources";
    }

    /// <summary>Names of the cache-side stages.</summary>
    internal static class Stages
    {
        internal const string Scope = "scope";
        internal const string Exact = "exact";
        internal const string Embedding = "embedding";
        internal const string Semantic = "semantic";
        internal const string Probe = "probe";
        internal const string Verifier = "verifier";
        internal const string Replay = "replay";
        internal const string Admission = "admission";
        internal const string Eligibility = "eligibility";
        internal const string RequestFingerprint = "fingerprint";
    }

    /// <summary>Why a stage fell back.</summary>
    internal static class Reasons
    {
        internal const string Timeout = "timeout";
        internal const string Error = "error";
        internal const string Abandoned = "abandoned";
    }

    /// <summary>Roles the middleware treats specially.</summary>
    internal static class Roles
    {
        /// <summary>The system and developer role names, in that order.</summary>
        internal static readonly string[] SystemRoleNames =
        [
            "system",
            "developer",
        ];
    }

    /// <summary>The <c>ChatOptions</c> properties this version of Semdis has made a decision about.</summary>
    internal static class KnownChatOptions
    {
        /// <summary>The property names, one per line.</summary>
        internal static readonly string[] Properties =
        [
            "AdditionalProperties",
            "AllowBackgroundResponses",
            "AllowMultipleToolCalls",
            "ContinuationToken",
            "ConversationId",
            "FrequencyPenalty",
            "Instructions",
            "MaxOutputTokens",
            "ModelId",
            "PresencePenalty",
            "RawRepresentationFactory",
            "Reasoning",
            "ResponseFormat",
            "Seed",
            "StopSequences",
            "Temperature",
            "ToolMode",
            "Tools",
            "TopK",
            "TopP",
        ];
    }

    /// <summary>Metric, activity and tag names.</summary>
    internal static class Telemetry
    {
        /// <summary>The meter and activity source.</summary>
        internal static class Source
        {
            internal const string Name = "Semdis";
            internal const string FallbackVersion = "0.0.0";
        }

        /// <summary>Tag keys.</summary>
        internal static class Tags
        {
            internal const string CacheName = "semdis.cache.name";
            internal const string Mode = "semdis.mode";
            internal const string Outcome = "semdis.outcome";
            internal const string Match = "semdis.match";
            internal const string BypassReason = "semdis.bypass.reason";
            internal const string Streaming = "semdis.streaming";
            internal const string Stage = "semdis.stage";
            internal const string Status = "semdis.status";
            internal const string Reason = "semdis.reason";
            internal const string AdmissionResult = "semdis.admission.result";
            internal const string TokenType = "gen_ai.token.type";
            internal const string RequestModel = "gen_ai.request.model";
            internal const string ErrorType = "error.type";
            internal const string Question = "semdis.question";
            internal const string Similarity = "semdis.similarity";
            internal const string FallbackStage = "semdis.fallback.stage";
            internal const string FallbackReason = "semdis.fallback.reason";
        }

        /// <summary>The bounded tag values.</summary>
        internal static class Values
        {
            internal const string OutcomeBypassed = "bypassed";
            internal const string OutcomeWouldHit = "would_hit";
            internal const string OutcomeWouldMiss = "would_miss";
            internal const string OutcomeCacheUnavailable = "cache_unavailable";
            internal const string OutcomeServed = "served";
            internal const string OutcomeHitRejected = "hit_rejected";
            internal const string MatchExact = "exact";
            internal const string MatchSemantic = "semantic";
            internal const string MatchNone = "none";
            internal const string ModeBypass = "bypass";
            internal const string ModeObserve = "observe";
            internal const string ModeServe = "serve";
            internal const string AdmissionNotApplicable = "not_applicable";
            internal const string AdmissionStored = "stored";
            internal const string AdmissionReplaced = "replaced";
            internal const string AdmissionRejectedByPolicy = "rejected_by_policy";
            internal const string AdmissionRejectedStaleScope = "rejected_stale_scope";
            internal const string AdmissionRejectedTooLarge = "rejected_too_large";
            internal const string AdmissionSkippedWouldHit = "skipped_would_hit";
            internal const string AdmissionSkippedIncomplete = "skipped_incomplete";
            internal const string AdmissionSkippedModeChanged = "skipped_mode_changed";
            internal const string AdmissionFailed = "failed";
            internal const string AdmissionTimedOut = "timed_out";
            internal const string Other = "other";
            internal const string TokenInput = "input";
            internal const string TokenOutput = "output";
            internal const string StatusOk = "ok";
            internal const string StatusTimeout = "timeout";
            internal const string StatusError = "error";
            internal const string ProbeConcurrent = "concurrent";
            internal const string ProbeSequential = "sequential";
            internal const string None = "none";
        }

        /// <summary>Instrument names.</summary>
        internal static class Metrics
        {
            internal const string Requests = "semdis.chat.requests";
            internal const string Tokens = "semdis.chat.tokens";
            internal const string SavedTokens = "semdis.chat.saved.tokens";
            internal const string ProviderDuration = "semdis.chat.provider.duration";
            internal const string OverheadDuration = "semdis.chat.overhead.duration";
            internal const string LookupDuration = "semdis.chat.lookup.duration";
            internal const string EmbeddingDuration = "semdis.chat.embedding.duration";
            internal const string Similarity = "semdis.chat.similarity";
            internal const string NearMissSimilarity = "semdis.chat.near_miss.similarity";
            internal const string Admissions = "semdis.chat.admissions";
            internal const string Fallbacks = "semdis.chat.fallbacks";
            internal const string ProviderErrors = "semdis.chat.provider.errors";
            internal const string ObserverErrors = "semdis.chat.observer.errors";
            internal const string ReloadFailures = "semdis.chat.config.reload.failures";
            internal const string Mode = "semdis.chat.mode";
        }

        /// <summary>Instrument units.</summary>
        internal static class Units
        {
            internal const string Request = "{request}";
            internal const string Token = "{token}";
            internal const string Seconds = "s";
            internal const string One = "1";
            internal const string Entry = "{entry}";
            internal const string Event = "{event}";
            internal const string Error = "{error}";
            internal const string Mode = "{mode}";
        }

        /// <summary>Instrument descriptions.</summary>
        internal static class Descriptions
        {
            internal const string Requests = "Chat requests handled by the Semdis middleware.";
            internal const string Tokens = "Tokens of fresh provider responses, by would-be cache outcome.";
            internal const string SavedTokens = "Tokens that served answers cost when the provider wrote them.";
            internal const string ProviderDuration = "Provider call duration.";
            internal const string OverheadDuration = "Latency the middleware added to the caller.";
            internal const string LookupDuration = "Cache lookup duration.";
            internal const string EmbeddingDuration = "Question embedding duration.";
            internal const string Similarity = "Similarity of semantic would-hits.";
            internal const string NearMissSimilarity = "Similarity of the closest cached question below the threshold, on a miss.";
            internal const string Admissions = "Admission decisions.";
            internal const string Fallbacks = "Cache-side stages that fell back to the provider.";
            internal const string ProviderErrors = "Provider exceptions (propagated unchanged).";
            internal const string ObserverErrors = "Outcome observers that threw.";
            internal const string ReloadFailures = "Rejected options reloads; the last good options stay in force.";
            internal const string Mode = "Current mode per cache: 0 bypass, 1 observe, 2 serve.";
        }

        /// <summary>Histogram bucket boundaries.</summary>
        internal static class Buckets
        {
            internal static readonly double[] ProviderDuration =
            [
                0.1,
                0.25,
                0.5,
                1,
                2,
                5,
                10,
                30,
                60,
            ];
            internal static readonly double[] OverheadDuration =
            [
                0.00005,
                0.0001,
                0.00025,
                0.0005,
                0.001,
                0.0025,
                0.005,
                0.01,
                0.05,
                0.1,
                0.25,
            ];
            internal static readonly double[] LookupDuration =
            [
                0.0001,
                0.0005,
                0.001,
                0.0025,
                0.005,
                0.01,
                0.025,
                0.05,
                0.1,
            ];
            internal static readonly double[] EmbeddingDuration =
            [
                0.005,
                0.01,
                0.025,
                0.05,
                0.1,
                0.25,
                0.5,
                1,
                2.5,
            ];
            internal static readonly double[] Similarity =
            [
                0.80,
                0.85,
                0.88,
                0.90,
                0.92,
                0.94,
                0.96,
                0.98,
                0.99,
                1.0,
            ];

            // Lower than those of the hits, because a near miss is below the threshold.
            internal static readonly double[] NearMissSimilarity =
            [
                0.50,
                0.60,
                0.65,
                0.70,
                0.75,
                0.80,
                0.85,
                0.90,
                0.95,
            ];
        }

        /// <summary>Activity and activity event names.</summary>
        internal static class Activities
        {
            internal const string Chat = "semdis.chat";
            internal const string StageFailedEvent = "semdis.stage_failed";
            internal const string ScopeResolve = "semdis.scope.resolve";
            internal const string Embed = "semdis.embed";
            internal const string CacheLookup = "semdis.cache.lookup";
            internal const string CacheAdmit = "semdis.cache.admit";
        }
    }

    /// <summary>The request fingerprint: version, prefix, domain text, canonical-stream tags and values.</summary>
    internal static class Fingerprint
    {
        internal const int Version = 2;
        internal const string Prefix = "chatctx-v2:";
        internal const string DomainText = "Semdis.ChatRequestContext\0v2\0";

        /// <summary>Joins the fingerprint and the hash of the text around a selected question.</summary>
        internal const string AroundQuestionSeparator = ":around:";

        /// <summary>Field tags.</summary>
        internal static class Tags
        {
            internal const string VersionTag = "v";
            internal const string BeforeQuestion = "question.before";
            internal const string AfterQuestion = "question.after";
            internal const string PartBeforeQuestion = "part.before";
            internal const string PartInsideQuestion = "part.inside";
            internal const string SplitQuestion = "question.split";
            internal const string PartAfterQuestion = "part.after";
            internal const string PartIsText = "part.text";
            internal const string Provider = "provider";
            internal const string EndpointTag = "endpoint";
            internal const string Model = "model";
            internal const string Instructions = "instructions";
            internal const string System = "system";
            internal const string SystemRole = "system.role";
            internal const string SystemAuthor = "system.author";
            internal const string SystemText = "system.text";
            internal const string SystemContent = "system.content";
            internal const string SystemIndex = "system.index";
            internal const string UserAuthor = "user.author";
            internal const string Format = "format";
            internal const string FormatName = "format.name";
            internal const string FormatDescription = "format.description";
            internal const string FormatSchema = "format.schema";
            internal const string Temperature = "temperature";
            internal const string TopP = "topP";
            internal const string TopK = "topK";
            internal const string MaxOutputTokens = "maxOutputTokens";
            internal const string FrequencyPenalty = "frequencyPenalty";
            internal const string PresencePenalty = "presencePenalty";
            internal const string Seed = "seed";
            internal const string Stop = "stop";
            internal const string Tools = "tools";
            internal const string ToolsCount = "tools.count";
            internal const string ToolType = "tool.type";
            internal const string ToolName = "tool.name";
            internal const string ToolDescription = "tool.description";
            internal const string ToolSchema = "tool.schema";
            internal const string ToolsMode = "tools.mode";
            internal const string ToolsRequired = "tools.required";
            internal const string ToolsMultiple = "tools.multiple";
            internal const string ConversationId = "conversationId";
            internal const string Background = "background";
            internal const string Continuation = "continuation";
            internal const string ReasoningEffort = "reasoning.effort";
            internal const string ReasoningOutput = "reasoning.output";
            internal const string Salt = "salt";
            internal const string History = "history";
            internal const string HistoryMessages = "history.messages";
            internal const string HistoryIndex = "h.index";
            internal const string HistoryRole = "h.role";
            internal const string HistoryAuthor = "h.author";
            internal const string HistoryQuestion = "h.question";
            internal const string HistoryContent = "h";
            internal const string TrustedOptions = "trusted.options";
            internal const string TrustedOptionsKey = "trusted.options.key";
            internal const string TrustedOptionsValue = "trusted.options.value";
            internal const string TrustedMessages = "trusted.messages";
            internal const string TrustedMessagesIndex = "trusted.messages.index";
            internal const string TrustedMessagesKey = "trusted.messages.key";
            internal const string TrustedMessagesValue = "trusted.messages.value";
            internal const string TrustedContents = "trusted.contents";
            internal const string TrustedContentsIndex = "trusted.contents.index";
            internal const string TrustedContentsContent = "trusted.contents.content";
            internal const string TrustedContentsKey = "trusted.contents.key";
            internal const string TrustedContentsValue = "trusted.contents.value";
            internal const string Contributor = "contrib";
        }

        /// <summary>Tag suffixes appended to a content tag.</summary>
        internal static class Suffixes
        {
            internal const string Contents = ".contents";
            internal const string Kind = ".kind";
            internal const string Text = ".text";
            internal const string Protected = ".protected";
            internal const string Uri = ".uri";
            internal const string Media = ".media";
            internal const string Sha256 = ".sha256";
            internal const string Name = ".name";
            internal const string CallId = ".callId";
            internal const string Args = ".args";
            internal const string Result = ".result";
            internal const string Id = ".id";
            internal const string Message = ".message";
            internal const string Code = ".code";
            internal const string Details = ".details";
        }

        /// <summary>Content kind values.</summary>
        internal static class Kinds
        {
            internal const string Text = "text";
            internal const string Reasoning = "reasoning";
            internal const string Uri = "uri";
            internal const string Data = "data";
            internal const string Call = "call";
            internal const string Result = "result";
            internal const string File = "file";
            internal const string VectorStore = "vectorstore";
            internal const string Error = "error";
        }

        /// <summary>Other fixed values.</summary>
        internal static class Values
        {
            internal const string FormatSchema = "schema";
            internal const string FormatJson = "json";
            internal const string FormatText = "text";
            internal const string FormatUnknownPrefix = "unknown:";
            internal const string NoTools = "<no-tools>";
            internal const string ToolsPresent = "<tools>";
        }

        /// <summary>Endpoint normalisation.</summary>
        internal static class Endpoint
        {
            internal const char QueryDelimiter = '?';
            internal const char FragmentDelimiter = '#';
        }

        /// <summary>The canonical stream.</summary>
        internal static class Canonical
        {
            internal const int InitialBufferBytes = 512;
            internal const int JsonBufferBytes = 256;
            internal const int Int64Bytes = 8;
            internal const int Int32Bytes = 4;
            internal const int BoolBytes = 1;
            internal const int TagTerminatorBytes = 2;
            internal const string ContributorPrefix = "c:";
            internal const string ContributorSeparator = ":";
        }
    }

    /// <summary>Source-generated logging.</summary>
    internal static class Logging
    {
        internal const string Category = "Semdis.Chat";

        /// <summary>Throttle key parts.</summary>
        internal static class ThrottleKeys
        {
            internal const string Separator = "|";
            internal const string ObserverSegment = "|observer|";
            internal const string NothingCachedSegment = "|nothing-cached|";
        }

        /// <summary>Source-generated log event ids.</summary>
        internal static class EventIds
        {
            internal const int ChatBypassed = 2001;
            internal const int ModeChanged = 2002;
            internal const int BypassToggleDisabled = 2003;
            internal const int ChatObserved = 2004;
            internal const int ScopeResolverFailed = 2005;
            internal const int CacheStageTimedOut = 2006;
            internal const int CacheStageFailed = 2007;
            internal const int SlowSyncLookup = 2008;
            internal const int AdmissionSkipped = 2009;
            internal const int OptionsReloadRejected = 2010;
            internal const int ObserverFailed = 2011;
            internal const int FailureDetail = 2012;
            internal const int QuestionCaptured = 2013;
            internal const int ChatClientStarted = 2014;
            internal const int EngineAccessUnavailable = 2015;
            internal const int ProviderUnknown = 2016;
            internal const int NothingCached = 2017;
        }

        /// <summary>Source-generated log event names.</summary>
        internal static class EventNames
        {
            internal const string ChatBypassed = "ChatBypassed";
            internal const string ModeChanged = "ModeChanged";
            internal const string BypassToggleDisabled = "BypassToggleDisabled";
            internal const string ChatObserved = "ChatObserved";
            internal const string ScopeResolverFailed = "ScopeResolverFailed";
            internal const string CacheStageTimedOut = "CacheStageTimedOut";
            internal const string CacheStageFailed = "CacheStageFailed";
            internal const string SlowSyncLookup = "SlowSyncLookup";
            internal const string AdmissionSkipped = "AdmissionSkipped";
            internal const string OptionsReloadRejected = "OptionsReloadRejected";
            internal const string ObserverFailed = "ObserverFailed";
            internal const string FailureDetail = "FailureDetail";
            internal const string QuestionCaptured = "QuestionCaptured";
            internal const string ChatClientStarted = "ChatClientStarted";
            internal const string EngineAccessUnavailable = "EngineAccessUnavailable";
            internal const string ProviderUnknown = "ProviderUnknown";
            internal const string NothingCached = "NothingCached";
        }

        /// <summary>Source-generated log message templates.</summary>
        internal static class MessageTemplates
        {
            internal const string ChatBypassed = "Semdis chat request bypassed the cache on cache {Cache}: {Reason}";
            internal const string ModeChanged = "Semdis chat mode of cache {Cache} changed from {OldMode} to {NewMode}";
            internal const string BypassToggleDisabled = "Semdis chat bypass rule {Toggle} is disabled on cache {Cache}: requests that rule protects are no longer bypassed";
            internal const string ChatObserved = "Semdis chat on cache {Cache}: {Kind} match={MatchKind} similarity={Similarity} admission={Admission} streaming={Streaming} overheadMs={OverheadMs} providerMs={ProviderMs}";
            internal const string ScopeResolverFailed = "Semdis scope resolver failed on cache {Cache} ({ExceptionType}); the request bypasses the cache. Suppressed since last log: {Suppressed}";
            internal const string CacheStageTimedOut = "Semdis cache stage {Stage} timed out after {TimeoutMs} ms on cache {Cache}; the provider is called without cache work. Suppressed since last log: {Suppressed}";
            internal const string CacheStageFailed = "Semdis cache stage {Stage} failed on cache {Cache} ({ExceptionType}); the provider is called without cache work. Suppressed since last log: {Suppressed}";
            internal const string SlowSyncLookup = "Semdis store call in stage {Stage} on cache {Cache} completed after {ElapsedMs} ms, past its deadline of {DeadlineMs} ms; the stage counts as a timeout. Suppressed since last log: {Suppressed}";
            internal const string AdmissionSkipped = "Semdis did not admit a response on cache {Cache}: {Result} ({Code})";
            internal const string OptionsReloadRejected = "Semdis chat options reload of cache {Cache} was rejected (failure {FailureCount}); the last good options stay in force";
            internal const string ObserverFailed = "Semdis outcome observer {ObserverType} failed on cache {Cache} ({ExceptionType}). Suppressed since last log: {Suppressed}";
            internal const string FailureDetail = "Semdis failure detail";
            internal const string QuestionCaptured = "Semdis captured question on cache {Cache}: {Text}";
            internal const string ChatClientStarted = "Semdis chat middleware started on cache {Cache}: mode {Mode}, probe {ProbeStrategy}";
            internal const string EngineAccessUnavailable = "Semdis cache {Cache} does not implement ISemdisCacheEngine: the chat middleware uses a degraded path (one combined lookup deadline, the question is embedded twice on admission)";
            internal const string ProviderUnknown = "Semdis chat requests on cache {Cache} are bypassed because the inner client reports no provider or model identity. Set ChatOptions.ModelId or SemdisChatOptions.ProviderIdentityOverride";
            internal const string NothingCached = "Semdis did not cache a request on cache {Cache}: {Reason}. {Remedy} Logged once per reason; the semdis.chat.requests and semdis.chat.admissions metrics count every request";
        }

        /// <summary>What to change when a setup never caches.</summary>
        internal static class Remedies
        {
            internal const string TemperatureUnset = "Set ChatOptions.Temperature to 0, or set SemdisChatOptions.UnsetTemperature if the model's default is acceptable. A reasoning model that refuses a temperature needs the second.";
            internal const string ScopeUnresolved = "The scope resolver returned no tenant, authorization scope or knowledge revision; check what it reads.";
            internal const string UnknownFields = "The request carries fields Semdis does not understand, so they might change the answer; see the bypass rules in the documentation for how to trust them.";
            internal const string UnknownOptions = "{0} sets properties Semdis does not understand, so they might change the answer: {1}. If you know what they do, vouch for them with an IChatProviderAdapter; see the chat middleware documentation.";
            internal const string QuestionNotSelected = "The function given to UseQuestionSelector found no question in the user message; return Range.All for a message that is only a question.";
            internal const string PropertySeparator = ", ";
            internal const string ConversationId = "The provider keeps the conversation and returned its id, which a cached answer cannot replace; use a stateless request (for the OpenAI Responses API, turn stored output off).";
        }
    }

    /// <summary>Fixed message texts.</summary>
    internal static class Messages
    {
        internal const string TagContainsNul = "A fingerprint tag cannot contain a NUL character.";
        internal const string EmbedderWrongDimension = "The embedder returned a vector of the wrong dimension.";
        internal const string ProbeRunnerReturnedNull = "The probe runner returned no probe.";
        internal const string ReplayReturnedNull = "The replay factory returned no response.";
        internal const string ReplayDroppedSources = "The replay factory returned an answer without its sources. Put ChatServedAnswer.Sources on the content as citation annotations.";
        internal const string SourceProviderReturnedNull = "The source provider returned no list.";
        internal const string SourceOutsideAnswer = "The source provider returned a source that is cited outside the answer.";
    }
}
