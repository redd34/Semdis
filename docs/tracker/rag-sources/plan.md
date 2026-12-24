# Source caching for RAG: plan, work items, acceptance criteria

## Context

RAG apps answer from documents. Semdis saves only the question, the answer text and tags (`CachedResponse` holds one string), so:

- Chat answers with citations are **never cached**: `ObserveChatHandler.CandidateOf` and `StreamAccumulator` treat any annotation as non-text.
- An app cannot save which documents an answer came from, or cache just a list of documents for a question.
- `MaxEntryBytes` only works for the in-memory store. With a database store, `StoreCapabilityValidator` refuses to start.

**Outcome:** each cache chooses at startup what to save (nothing, ids, references or passages, plus chosen extra fields such as a Qdrant payload), with size limits enforced the same way for all eight stores, and extension points for custom rules.

## Order of work, and ADR 0007

Issue 42 closed after step 1 of 5 (the faster index, PR 45). Steps 2 to 5 are not done.

**Recommendation: source caching first, then the engine steps as their own track.** Source caching needs none of them. It does change what every store saves, and the six stores of PR 52 have no released data yet, so it is cheapest before the next release.

| Order | What |
|---|---|
| 1 | Merge PR 52, then PR 53 (docs conflicts only) |
| 2 | **PR A**: model, limits, eight stores, direct API (items 1 to 8) |
| 3 | **PR B**: chat citations, extension points, guides (items 9 to 13) |
| 4 | Release the next preview |
| 5 | Engine track: ADR 0007 steps 2 to 5, each with its own plan and PR (outline at the end) |

"Lifting the freeze" means: ADR 0007 is updated to say step 1 is done, 2 to 5 are open, and small engine changes are allowed when they come with tests and before-and-after benchmarks. It does not mean doing steps 2 to 5 first.

## Design

```json
"Semdis": { "Caches": { "support": { "Sources": {
  "Save": "References",
  "MetadataFields": [ "page", "department" ],
  "MaxSources": 20,
  "MaxPassageChars": 2000,
  "MaxTotalBytes": 65536,
  "AllowRemovalBySource": true
}}}}
```

| `Save` | Saved for each source |
|---|---|
| `None` (default) | Nothing. Behaviour is as today |
| `Ids` | Id, version |
| `References` | Also link, title, where it is cited, and the listed metadata fields |
| `Passages` | Also the passage text |

**Model** (`Semdis.Abstractions/Results`): `CachedSource` with required `Id`, optional `Uri`, `Title`, `Version`, `Passage`, `Citations` (start and end in the answer) and `Metadata` (`string` to `JsonElement`, so nested payloads survive). `CachedResponse` gains `Sources` and `HasAnswer`; a list without an answer is allowed through the direct API.

**One enforcement point:** a `SourceGuardStore` that `CacheComposer` puts directly around the store, inside the metrics and circuit breaker decorators. It keeps only what `Save` allows, checks limits, asks the policy, then writes. It applies the current setting on reads too, so tightening `Passages` to `Ids` takes effect on old entries. With `Save: None` and no entry limit there is no wrapper, and the facade drops any sources.

**Too large or refused:** the entry is not saved, nothing is truncated, the caller still gets its answer, and the reason is reported.

**Storage:** `StoreRecord` gets one optional, opaque, versioned JSON string. Providers save it as one field. A value that cannot be read is a miss, never a hit without its sources.

**Removal by document:** each source adds a hashed tag (`semdis:source:<sha256 of id>`), so the existing tag removal, with its late-write protection, does the work in every store. Source tags do not use up the caller's 16.

**Extension points:** `ISourcePolicy` (accept or reject; synchronous, no I/O), `ICachedSourceMapper<T>` (own type to `CachedSource`), and a chat source provider (instance or delegate).

**Not in scope:** saving whole files, truncating, a shared passage table, removal across scopes, and total size limits for database stores (use time to live and the sweeper of PR 53).

**Limits do not stop a small malicious passage.** The defences there are scope isolation, the policy, the hit verifier (which will see sources) and removal by document. The docs must say this plainly.

## Work items

Every item is done only when the full gate passes (`SEMDIS_REQUIRE_DOCKER=true bash eng/lint.sh`), public API files and XML docs are updated, and each behaviour has one test.

### PR A: `feat/source-caching`

**1. Decision records** (small)
- [ ] ADR 0025 records the design, the rejected options and the poisoning limits
- [ ] ADR 0007, `.editorconfig` comments and docs that say "frozen" match the new rule

**2. Source model and format** (medium)
- [ ] Round-trips Unicode, nested metadata, null and empty values, and source order
- [ ] Id, link, title and version have fixed length limits; text with unpaired surrogates is refused
- [ ] An unknown format version or broken JSON reads as a miss
- [ ] No reflection-based JSON: Abstractions stays trim and AOT clean

**3. Options and startup checks** (small) in `SemdisCacheOptions`, `SemdisCacheOptionsValidator`, `SemdisRegistrations`
- [ ] Bind from `Defaults`, then the cache section, then `ConfigureDefaults`, then `Configure`
- [ ] Startup fails, naming the cache and setting, for: an undefined `Save`, limits out of range (`MaxSources` 1 to 64), or metadata fields with `Ids`
- [ ] A store without the new `StoreCapabilities.Sources` flag fails at startup when `Save` is not `None`; removal by source also needs `Tags`

**4. Guard store and entry limit** (large) in `src/Semdis/Stores`, `CacheComposer`
- [ ] Each limit is tested at the limit and one over it; over means nothing is written and an older entry stays
- [ ] Unlisted metadata and disallowed fields never reach the store
- [ ] A policy that throws means rejected, never saved
- [ ] `MaxEntryBytes` works with every database store; startup no longer refuses it
- [ ] New results `rejected_too_large` (with reason) and `rejected_by_policy` appear in metrics and the dashboard, with no ids or text
- [ ] With `Save: None`, an exact hit still allocates nothing, and lookup and write benchmarks stay within noise of `main`

**5. In-memory engine** (small) in `InMemoryStore.TryStore` and `NormalizeTags`
- [ ] Source bytes count towards `MaxEntryBytes` and `MaxBytes`
- [ ] 16 caller tags plus all source tags are accepted; a 17th caller tag is still refused
- [ ] Locking, eviction and lookup code is unchanged; before-and-after benchmarks are in the PR

**6. Six new stores** (medium): one field each, through `SemdisStoreBase`
- [ ] The conformance kit passes on all six
- [ ] The DynamoDB, MongoDB, Cosmos DB and SQLite item size checks include sources
- [ ] Listing without content does not load sources

**7. PostgreSQL** (medium) in `PgVectorStore`, `PostgreSqlConstants`
- [ ] New tables have a nullable `sources` column
- [ ] An existing table gets the column only when `Save` is not `None` and `CreateSchema` is on, with a short lock timeout. With `CreateSchema` off, the error gives the exact SQL
- [ ] With `Save: None`, a table without the column keeps working, tested on a preview.4 table
- [ ] Old and new app versions can share the table during a rollout
- [ ] Lookup times with sources of 0, 2 and 64 KB are measured and reported

**8. Direct API and conformance kit** (medium)
- [ ] `SetAsync`, `GetAsync` and `GetOrCreateAsync` carry sources, with or without an answer
- [ ] `RemoveBySourceAsync` removes every entry in the scope that used the document, and blocks a write that started earlier
- [ ] New kit tests cover round trip, replacement and removal, and each fails against a deliberately broken store
- [ ] Docs say to use a separate cache for document lists, because one question holds one entry

### PR B: `feat/source-caching-chat`

**9. Save chat citations** (large) in `ObserveChatHandler`, `StreamAccumulator`, `ObserveSession`, `DefaultChatAdmissionPolicy`
- [ ] With `Save: None`, cited answers are still not cached (existing tests unchanged)
- [ ] Otherwise `CitationAnnotation` is saved for streaming and normal calls, with positions relative to the whole answer
- [ ] An unknown annotation, or a citation with neither file id nor link, means the answer is not cached, with its own code

**10. Serve citations** (medium) in `ChatServedAnswer`, `ChatReplayFactory`
- [ ] A served answer has the same text and the citation fields that `Save` allows
- [ ] A replayed stream, joined with `ToChatResponse()`, equals the normal served response
- [ ] An entry without an answer is never served by chat

**11. Sources from the app** (medium) on `ISemdisChatBuilder`
- [ ] An app that searches for itself can attach its sources; they merge with citations by id, and the app's values win
- [ ] It runs in the caller's async flow, so request state is visible, and within the admission timeout
- [ ] There is no type-based overload, to avoid the captured-first-user problem that hit verifiers had
- [ ] The hit verifier sees sources; a test rejects a hit whose document version is outdated

**12. Mappers** (small)
- [ ] A Qdrant point (search result or retrieved) maps to a source, with field names chosen by the user
- [ ] A test uses a custom type end to end

**13. Guides and sample** (medium)
- [ ] Guide with one tested example per `Save` value, a Qdrant example and a custom policy
- [ ] The privacy guide says what is now stored, that source lists can reveal documents to people who share a scope, and what limits cannot stop
- [ ] Configuration reference, changelog, roadmap and README limits are updated

## Risks

| Risk | Handling |
|---|---|
| Large sources slow PostgreSQL by pushing vectors out of the row | Measured in item 7 before merge; `sources` is moved out of the row first |
| Extra tags make writes slower | Measured; `AllowRemovalBySource: false` turns them off |
| Third-party stores drop sources silently | The capability flag fails at startup |
| Users with different permissions share a scope | Documented, plus the hit verifier |

## Verification

1. Full gate with Docker for each PR, then CI on Linux, macOS and Windows. Ask before each push.
2. Mutation testing on `Semdis.Abstractions` stays at or above 82%.
3. End to end, with new collections prefixed `semdis_` in a test container (never the shared local Qdrant): search points, cache an answer with sources, ask a reworded question, get the same citations, remove by document, and confirm a miss. Repeat on in-memory and PostgreSQL.
4. Poisoning check: oversized passage, too many sources, unlisted payload field and a rejecting policy each leave the store unchanged.
5. Codex review of each PR before you review it.

## Tracking

On approval I create two local files, which git already ignores: `docs/tracker/rag-sources/plan.md` and `docs/tracker/rag-sources/work-items.md` (status, dependencies and the criteria above). `notes/progress.md` links to them.

## Afterwards: engine track (ADR 0007, steps 2 to 5)

Each needs its own plan. Suggested order:

| Step | Done when |
|---|---|
| 5. Smaller contracts (before 1.0) | In-memory bookkeeping is out of `CacheEntry`; unneeded public types are internal |
| 2. Better match checks | The next-best candidate is tried, outside the lock, with the question text, for every store |
| 4. Limits and fairness | `MaxEntries` holds under 16 parallel writers; optional capacity per tenant (issue 27) |
| 3. Scans that don't block writers | Measured again first; done only if still a problem |
