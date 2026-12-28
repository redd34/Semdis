using System.Globalization;
using Microsoft.Extensions.Time.Testing;
using Semdis.Abstractions.Caching;
using Semdis.Abstractions.Embeddings;
using Semdis.Abstractions.Matching;
using Semdis.Abstractions.Results;
using Semdis.Abstractions.Scoping;
using Semdis.Abstractions.Stores;
using Semdis.Testing.SampleProvider;

namespace Semdis.Testing.Tests;

/// <summary>
/// Random schedules of writes, invalidations, lookups and compactions on one scope of a <see cref="SemdisStoreBase"/> store, with
/// lost state replies and calls that fail halfway. Every database call waits until the schedule releases it, one at a time on one
/// thread, so a seed always gives the same interleaving.
/// </summary>
public sealed class SemdisStoreBaseScheduleTests
{
    private const int Schedules = 2000;

    [Fact]
    public async Task NoScheduleReturnsARejectedOrRemovedAnswer()
    {
        // On the thread pool, with no synchronization context, a released call runs on inside the release.
        (int hits, int removals) = await Task.Run(
            async () =>
            {
                (int Hits, int Removals) total = (0, 0);
                for (int seed = 0; seed < Schedules; seed++)
                {
                    var schedule = new Run(seed);
                    await schedule.ExecuteAsync();
                    total = (total.Hits + schedule.Hits, total.Removals + schedule.Removals);
                }

                return total;
            },
            TestContext.Current.CancellationToken);

        // The schedules must do something, or the checks prove nothing.
        Assert.True(hits > Schedules, "Too few lookups hit: " + hits.ToString(CultureInfo.InvariantCulture));
        Assert.True(removals > Schedules, "Too few invalidations returned: " + removals.ToString(CultureInfo.InvariantCulture));
    }

    private enum Kind
    {
        Scope,
        Tag,
        Entry,
        Tenant,
    }

    private sealed class Run
    {
        private static readonly string[] s_questions = ["first", "second"];
        private static readonly string[][] s_tagSets = [[], ["a"], ["b"], ["a", "b"]];
        private static readonly float[] s_vector = [1f, 0f];

        private static readonly CacheScope s_scope = new()
        {
            TenantId = "tenant",
            AuthorizationScope = "public",
            KnowledgeRevision = "1",
            RequestContext = "faq",
            EmbeddingModel = "model",
            EmbeddingDimensions = 2,
        };

        private readonly int _seed;
        private readonly Random _random;
        private readonly SampleDatabase _database = new();
        private readonly SampleStore _store;
        private readonly List<(SampleOperation Operation, TaskCompletionSource Gate)> _held = [];
        private readonly Dictionary<string, Write> _writes = new(StringComparer.Ordinal);
        private readonly List<Removal> _removals = [];
        private int _clock;

        public Run(int seed)
        {
            _seed = seed;
            _random = new Random(seed);
            _store = new SampleStore(
                _database,
                new StoreCreationContext(
                    "cache",
                    new StoreSettings(0.9f, ExactMatchMode.Normalized, TimeToLive: null, MaxEntries: null, MaxBytes: null, MaxEntryBytes: null),
                    new EmbedderIdentity("model", 2),
                    Services: null,
                    new FakeTimeProvider()));
        }

        public int Hits { get; private set; }

        public int Removals => _removals.Count;

        public async Task ExecuteAsync()
        {
            await WriteAsync(s_questions[0], s_tagSets[1], versioned: false);
            await WriteAsync(s_questions[1], s_tagSets[2], versioned: false);
            _database.Schedule = operation =>
            {
                var gate = new TaskCompletionSource();
                _held.Add((operation, gate));
                return gate.Task;
            };

            var actors = new List<Task>();
            int count = _random.Next(3, 10);
            while (actors.Count < count || _held.Count > 0)
            {
                if (actors.Count < count && (_held.Count == 0 || _random.NextDouble() < 0.3))
                {
                    actors.Add(StartActor());
                }
                else
                {
                    Release(_random.Next(_held.Count));
                }
            }

            Assert.All(actors, actor => Assert.True(actor.IsCompleted, Message("A call ran outside the schedule.")));
            await Task.WhenAll(actors);

            _database.Schedule = null;
            foreach (string question in s_questions)
            {
                await LookupAsync(question, semantic: false);
            }

            await LookupAsync(s_questions[0], semantic: true);
            Assert.All(
                _removals.Where(removal => removal.Kind == Kind.Entry).GroupBy(removal => removal.EntryId),
                sameEntry => Assert.True(sameEntry.Count() == 1, Message("Two calls both removed one entry.")));
        }

        private void Release(int index)
        {
            (SampleOperation operation, TaskCompletionSource gate) = _held[index];
            _held.RemoveAt(index);
            if (_random.NextDouble() < 0.03)
            {
                gate.SetException(new IOException("The call failed."));
                return;
            }

            if (operation == SampleOperation.WriteState && _random.NextDouble() < 0.25)
            {
                _database.LoseNextStateReply();
            }

            gate.SetResult();
        }

        // A failed call leaves its actor where a crash would: with nothing reported.
        private async Task StartActor()
        {
            try
            {
                await (_random.Next(8) switch
                {
                    < 3 => WriteAsync(Pick(s_questions), Pick(s_tagSets), versioned: _random.NextDouble() < 0.6),
                    < 5 => RemoveAsync(),
                    < 7 => LookupAsync(Pick(s_questions), semantic: _random.NextDouble() < 0.5),
                    _ => _store.CompactAsync().AsTask(),
                });
            }
            catch (IOException)
            {
                // Expected from a released call that was told to fail.
            }
        }

        private async Task WriteAsync(string question, string[] tags, bool versioned)
        {
            var write = new Write(tags);
            string answer = _writes.Count.ToString(CultureInfo.InvariantCulture);
            _writes.Add(answer, write);
            long? token = null;
            if (versioned)
            {
                token = await _store.GetScopeVersionAsync(s_scope);
                write.TokenReadAt = ++_clock;
            }

            StoreResult result = await _store.TryStoreAsync(s_scope, question, new CachedResponse(answer), s_vector, new CacheEntryOptions { Tags = tags, ExpectedScopeVersion = token });
            (write.CompletedAt, write.EntryId, write.Rejected) = (++_clock, result.Entry?.Id, !result.IsStored);
        }

        private async Task RemoveAsync()
        {
            Kind kind = (Kind)_random.Next(4);
            string tag = _random.Next(2) == 0 ? "a" : "b";
            Guid[] ids = [.. _writes.Values.Where(write => write.EntryId is not null).Select(write => write.EntryId!.Value)];
            Guid id = Pick(ids);
            int started = ++_clock;
            switch (kind)
            {
                case Kind.Scope:
                    await _store.RemoveScopeAsync(s_scope);
                    break;
                case Kind.Tag:
                    await _store.RemoveByTagAsync(s_scope, tag);
                    break;
                case Kind.Tenant:
                    await _store.RemoveTenantAsync(s_scope.TenantId);
                    break;
                default:
                    if (!await _store.RemoveAsync(s_scope, id))
                    {
                        return;
                    }

                    break;
            }

            _removals.Add(new Removal(kind, tag, id, started, Returned: ++_clock));
        }

        private async Task LookupAsync(string question, bool semantic)
        {
            int started = ++_clock;
            CacheLookupResult result = semantic
                ? await _store.FindSimilarAsync(s_scope, s_vector)
                : await _store.FindExactAsync(s_scope, question);
            if (result.Entry is not { } entry)
            {
                return;
            }

            Hits++;
            Write write = _writes[entry.Response.Text];
            Assert.False(write.Rejected, Message("A rejected write was read."));

            // A removal that had returned before this lookup began hides what it targets, if the write either had finished before the
            // removal began or carried a version token read before then.
            Assert.DoesNotContain(
                _removals,
                removal => removal.Returned < started
                    && (write.CompletedAt < removal.Started || write.TokenReadAt < removal.Started)
                    && removal.Kind switch
                    {
                        Kind.Scope or Kind.Tenant => true,
                        Kind.Tag => write.Tags.Contains(removal.Tag, StringComparer.Ordinal),
                        _ => write.EntryId == removal.EntryId,
                    });
        }

        private T Pick<T>(T[] items) => items[_random.Next(items.Length)];

        private string Message(string text) => "Seed " + _seed.ToString(CultureInfo.InvariantCulture) + ": " + text;

        private sealed record Removal(Kind Kind, string Tag, Guid EntryId, int Started, int Returned);

        private sealed class Write(string[] tags)
        {
            public string[] Tags { get; } = tags;

            public int TokenReadAt { get; set; } = int.MaxValue;

            public int CompletedAt { get; set; } = int.MaxValue;

            public Guid? EntryId { get; set; }

            public bool Rejected { get; set; }
        }
    }
}
