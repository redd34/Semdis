# Decisions

**What this is:** the list of architecture decision records (ADRs) for Semdis. An ADR is a short page that records one decision: what we faced, what we chose and what follows from it. Read this index when you wonder "why is it done this way?", and add a record when you make a choice that someone will later question.

Code shows *what* the system does. It rarely shows *why*, or what was rejected. ADRs keep the why next to the code, in git, where reviewers can challenge it.

## Index

| ADR | Title | Status |
|---|---|---|
| [0001](0001-namespaces-follow-folders.md) | Namespaces follow folders | Accepted |
| [0002](0002-constants-in-one-file-per-package.md) | Constants live in one file per package | Accepted |
| [0003](0003-public-types-behind-interfaces-with-base-classes.md) | Public types behind interfaces, with template base classes | Accepted (amended by 0028) |
| [0004](0004-observe-mode-default-calls-provider-once.md) | Observe mode is the default and must call the provider exactly once | Accepted |
| [0005](0005-cache-scope-partitions-and-sha256-fingerprint.md) | Cache scope partitions and the SHA-256 scope fingerprint | Accepted |
| [0006](0006-normalized-exact-matching-no-added-latency.md) | Normalized exact matching must not add latency | Accepted (amended by 0019) |
| [0007](0007-core-engine-frozen-until-redesign.md) | The in-memory engine changes in small, measured steps | Accepted (freeze lifted 2026-12-24) |
| [0008](0008-durable-agents-semdis-in-the-agent-chat-client.md) | Durable agents: Semdis lives in the agent's `IChatClient`, no durable-entity store | Accepted as guidance |
| [0009](0009-unset-temperature-defaults-to-bypass.md) | A request with no temperature bypasses by default | **Proposed / open** |
| [0010](0010-lint-and-quality-tooling.md) | Lint and quality tooling | Accepted |
| [0011](0011-store-factory-and-capabilities.md) | Store factory and capability flags | Accepted (in part superseded by 0014) |
| [0012](0012-serve-mode.md) | Serve mode: the chat middleware answers from the cache when you opt in | Accepted |
| [0013](0013-versioning-from-tags-and-trusted-publishing.md) | Versioning from git tags and trusted publishing | Accepted |
| [0014](0014-async-store-contract.md) | The store contract is asynchronous | Accepted |
| [0015](0015-postgresql-search-is-exact-by-default.md) | PostgreSQL semantic search is exact by default | Accepted |
| [0016](0016-cache-metrics-as-an-opt-in-store-decorator.md) | Cache metrics are an opt-in store decorator | Accepted |
| [0017](0017-dashboard-safety-defaults.md) | The dashboard is local, read-only and for Development by default | Accepted |
| [0018](0018-two-step-index-is-opt-in-and-exact.md) | The two-step index is opt-in and exact | Accepted |
| [0019](0019-multi-line-text-keeps-its-layout.md) | Exact matching keeps the layout of text on several lines | Accepted |
| [0020](0020-the-application-selects-the-question.md) | The application selects the question in a user message | Accepted |
| [0021](0021-store-base-and-scope-ledger.md) | A store base class with one guarded state per scope | Accepted |
| [0022](0022-the-sweeper-lives-as-long-as-the-container.md) | The sweeper lives as long as the container, not as a hosted service | Accepted |
| [0023](0023-circuit-breakers-count-cancelled-calls.md) | Circuit breakers wrap the store and the embedder, and count cancelled calls that were too slow | Accepted |
| [0024](0024-shared-misses-belong-to-all-their-callers.md) | A shared miss belongs to all its callers | Accepted |
| [0025](0025-saving-sources-is-set-per-cache-and-guarded-in-one-place.md) | What is saved of a source is set per cache and guarded in one place | Accepted |
| [0026](0026-a-chat-answer-is-cached-with-all-its-citations-or-not-at-all.md) | A chat answer is cached with all its citations, or not at all | Accepted |
| [0027](0027-semdis-does-not-key-the-scope-fingerprint.md) | Semdis does not key the scope fingerprint | Accepted |
| [0028](0028-the-store-seam-stays-experimental-until-the-1-0-candidate.md) | The store provider seam stays experimental until the 1.0 release candidate | Accepted |
| [0029](0029-the-in-memory-engine-is-the-default-and-can-be-left-out.md) | The in-memory engine is the default and can be left out | Accepted |
| [0030](0030-a-tenant-share-is-a-cap-not-a-reservation.md) | A tenant share is a cap, not a reservation | Accepted |
| [0031](0031-hnsw-index-is-opt-in-and-keeps-its-graph-whole.md) | The HNSW index is opt-in, and removes entries from its graph at once | Accepted |
| [0032](0032-erasing-a-tenant-refuses-first-and-deletes-after.md) | Erasing a tenant refuses late writes first and deletes after | Accepted |
| [0033](0033-the-calibrator-corrects-for-trying-many-thresholds.md) | The calibrator corrects for trying many thresholds | Accepted |
| [0034](0034-a-cache-failure-is-a-miss-in-getorcreateasync.md) | A cache failure is a miss in `GetOrCreateAsync` | Accepted |

## Statuses

| Status | Meaning |
|---|---|
| Proposed | Written down, not yet decided. The code may already do one of the options. |
| Accepted | Decided and in effect. |
| Superseded by NNNN | Replaced by a later record. Keep the old one; do not delete history. |

## How to add a record

1. Copy the shape of an existing record. The next number is 0035.
2. Name the file `NNNN-kebab-title.md`. Numbers are never reused.
3. Use these sections: **Status**, **Context**, **Decision**, **Consequences**, then **Related**.
4. Keep it to one decision, one to two pages. Ground it in code: cite repo-relative paths and, where it helps, the commit hash.
5. Mark anything not built yet with the planned callout (`**PLANNED - not built yet:**`). Say "not decided" for open points.
6. Add a row to the index above and link the record from the docs pages that depend on it.
7. To change a decision, write a new record and mark the old one "Superseded by NNNN".

Dates in these records come from `git log` (the project history so far runs from 2026-12-16). Where git shows no single commit for a decision, the record says so.

## How the records fit together

- Structure rules: [0001](0001-namespaces-follow-folders.md), [0002](0002-constants-in-one-file-per-package.md), [0003](0003-public-types-behind-interfaces-with-base-classes.md). Enforced by tests; see [engineering](../engineering/README.md).
- Behaviour promises: [0004](0004-observe-mode-default-calls-provider-once.md), [0005](0005-cache-scope-partitions-and-sha256-fingerprint.md), [0006](0006-normalized-exact-matching-no-added-latency.md), [0015](0015-postgresql-search-is-exact-by-default.md), [0017](0017-dashboard-safety-defaults.md), [0018](0018-two-step-index-is-opt-in-and-exact.md), [0019](0019-multi-line-text-keeps-its-layout.md), [0020](0020-the-application-selects-the-question.md), [0021](0021-store-base-and-scope-ledger.md), [0024](0024-shared-misses-belong-to-all-their-callers.md), [0030](0030-a-tenant-share-is-a-cap-not-a-reservation.md), [0031](0031-hnsw-index-is-opt-in-and-keeps-its-graph-whole.md), [0032](0032-erasing-a-tenant-refuses-first-and-deletes-after.md), [0033](0033-the-calibrator-corrects-for-trying-many-thresholds.md), [0034](0034-a-cache-failure-is-a-miss-in-getorcreateasync.md).
- Boundaries and direction: [0007](0007-core-engine-frozen-until-redesign.md), [0008](0008-durable-agents-semdis-in-the-agent-chat-client.md), [0011](0011-store-factory-and-capabilities.md), [0014](0014-async-store-contract.md), [0016](0016-cache-metrics-as-an-opt-in-store-decorator.md), [0022](0022-the-sweeper-lives-as-long-as-the-container.md), [0023](0023-circuit-breakers-count-cancelled-calls.md), [0027](0027-semdis-does-not-key-the-scope-fingerprint.md), [0028](0028-the-store-seam-stays-experimental-until-the-1-0-candidate.md), [0029](0029-the-in-memory-engine-is-the-default-and-can-be-left-out.md).
- Open question: [0009](0009-unset-temperature-defaults-to-bypass.md).
- Process: [0010](0010-lint-and-quality-tooling.md), [0013](0013-versioning-from-tags-and-trusted-publishing.md).

## Related

- [Engineering](../engineering/README.md)
- [Overview](../overview/README.md)
- [Docs writing guide](../CONTRIBUTING.md)
