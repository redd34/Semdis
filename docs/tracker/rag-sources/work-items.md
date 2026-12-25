# Source caching: work items

The working copy is local (git ignores `docs/tracker/` on `main`); the branch `notes/source-caching-plan` holds a copy. The design is in [plan.md](plan.md). Approved 2026-12-24.
Status is one of: To do, Doing, Done. Tick a criterion only after its check has run.

| # | Item | PR | Needs | Status |
|---|---|---|---|---|
| 1 | Decision records | A | none | Done, merged in PR 56 |
| 2 | Source model and format | A | none | Done, merged in PR 56 |
| 3 | Options and startup checks | A | 2 | Done, merged in PR 56 |
| 4 | Guard store and entry limit | A | 2, 3 | Done, merged in PR 56 |
| 5 | In-memory engine | A | 2 | Done, merged in PR 56 |
| 6 | Six new stores | A | 2 | Done, merged in PR 56 |
| 7 | PostgreSQL | A | 2, 3 | Done, merged in PR 56 |
| 8 | Direct API and conformance kit | A | 4, 5, 6, 7 | Done, merged in PR 56 |
| 9 | Save chat citations | B | PR A | Done, in PR 57 |
| 10 | Serve citations | B | 9 | Done, in PR 57 |
| 11 | Sources from the app | B | 9 | Done, in PR 57 |
| 12 | Mappers | B | 2 | Done, in PR 57 |
| 13 | Guides and sample | B | 9 to 12 | Done, in PR 57 |

Every item is done only when the full gate passes (`SEMDIS_REQUIRE_DOCKER=true bash eng/lint.sh`), public API files and XML docs are updated, and each behaviour has one test.

### PR A: `feat/source-caching`

**1. Decision records** (small)
- [x] ADR 0025 records the design, the rejected options and the poisoning limits
- [x] ADR 0007, `.editorconfig` comments and docs that say "frozen" match the new rule

**2. Source model and format** (medium)
- [x] Round-trips Unicode, nested metadata, null and empty values, and source order
- [x] Id, link, title and version have fixed length limits; text with unpaired surrogates is refused
- [x] An unknown format version or broken JSON reads as a miss
- [x] No reflection-based JSON: Abstractions stays trim and AOT clean

**3. Options and startup checks** (small) in `SemdisCacheOptions`, `SemdisCacheOptionsValidator`, `SemdisRegistrations`
- [x] Bind from `Defaults`, then the cache section, then `ConfigureDefaults`, then `Configure`
- [x] Startup fails, naming the cache and setting, for: an undefined `Save`, limits out of range (`MaxSources` 1 to 64), or metadata fields with `Ids`
- [x] A store without the new `StoreCapabilities.Sources` flag fails at startup when `Save` is not `None`; removal by source also needs `Tags`

**4. Guard store and entry limit** (large) in `src/Semdis/Stores`, `CacheComposer`
- [x] Each limit is tested at the limit and one over it; over means nothing is written and an older entry stays
- [x] Unlisted metadata and disallowed fields never reach the store
- [x] A policy that throws means rejected, never saved
- [x] `MaxEntryBytes` works with every database store; startup no longer refuses it
- [x] New results `rejected_too_large` (with reason) and `rejected_by_policy` appear in metrics and the dashboard, with no ids or text The dashboard label was not looked at in a browser.
- [x] With `Save: None`, an exact hit still allocates nothing, and lookup and write benchmarks stay within noise of `main` Lookups yes. Writes are 2 to 4% slower (10 to 25 ns).

**5. In-memory engine** (small) in `InMemoryStore.TryStore` and `NormalizeTags`
- [x] Source bytes count towards `MaxEntryBytes` and `MaxBytes`
- [x] 16 caller tags plus all source tags are accepted; a 17th caller tag is still refused
- [x] Locking, eviction and lookup code is unchanged; before-and-after benchmarks are in the PR A third small change: `KeepSources` drops sources.

**6. Six new stores** (medium): one field each, through `SemdisStoreBase`
- [x] The conformance kit passes on all six
- [x] The DynamoDB, MongoDB, Cosmos DB and SQLite item size checks include sources
- [x] Listing without content does not load sources

**7. PostgreSQL** (medium) in `PgVectorStore`, `PostgreSqlConstants`
- [x] New tables have a nullable `sources` column
- [x] An existing table gets the column only when `Save` is not `None` and `CreateSchema` is on, with a short lock timeout. With `CreateSchema` off, the error gives the exact SQL
- [x] With `Save: None`, a table without the column keeps working, tested on a preview.4 table
- [x] Old and new app versions can share the table during a rollout **Only before `Sources:Save` is set:** preview.4 cannot read an entry with more than 16 tags. Documented.
- [x] Lookup times with sources of 0, 2 and 64 KB are measured and reported

**8. Direct API and conformance kit** (medium)
- [x] `SetAsync`, `GetAsync` and `GetOrCreateAsync` carry sources, with or without an answer
- [x] `RemoveBySourceAsync` removes every entry in the scope that used the document, and blocks a write that started earlier
- [x] New kit tests cover round trip, replacement and removal, and each fails against a deliberately broken store
- [x] Docs say to use a separate cache for document lists, because one question holds one entry

### PR B: `feat/source-caching-chat`

**9. Save chat citations** (large) in `ObserveChatHandler`, `StreamAccumulator`, `ObserveSession`, `DefaultChatAdmissionPolicy`
- [x] With `Save: None`, cited answers are still not cached (existing tests unchanged)
- [x] Otherwise `CitationAnnotation` is saved for streaming and normal calls, with positions relative to the whole answer
- [x] An unknown annotation, or a citation with neither file id nor link, means the answer is not cached, with its own code Also positions outside the answer and more than 64 sources. Title-only citations (Anthropic, documents inside the prompt) are not cached.

**10. Serve citations** (medium) in `ChatServedAnswer`, `ChatReplayFactory`
- [x] A served answer has the same text and the citation fields that `Save` allows
- [x] A replayed stream, joined with `ToChatResponse()`, equals the normal served response A cited answer is replayed as one update.
- [x] An entry without an answer is never served by chat

**11. Sources from the app** (medium) on `ISemdisChatBuilder`
- [x] An app that searches for itself can attach its sources; they merge with citations by id, and the app's values win
- [x] It runs in the caller's async flow, so request state is visible, and within the admission timeout
- [x] There is no type-based overload, to avoid the captured-first-user problem that hit verifiers had It is never taken from dependency injection either.
- [x] The hit verifier sees sources; a test rejects a hit whose document version is outdated

**12. Mappers** (small)
- [x] A Qdrant point (search result or retrieved) maps to a source, with field names chosen by the user Removal by document does not reach chat entries; the guide shows a version check instead.
- [x] A test uses a custom type end to end

**13. Guides and sample** (medium)
- [x] Guide with one tested example per `Save` value, a Qdrant example and a custom policy
- [x] The privacy guide says what is now stored, that source lists can reveal documents to people who share a scope, and what limits cannot stop
- [x] Configuration reference, changelog, roadmap and README limits are updated
