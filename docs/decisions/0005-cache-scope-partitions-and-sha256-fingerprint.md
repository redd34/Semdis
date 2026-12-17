# ADR 0005: Cache scope partitions and the SHA-256 scope fingerprint

**What this is:** the decision that every cache read and write names an explicit scope, that each scope is its own isolated partition, and that a scope has a stable SHA-256 fingerprint for use outside the process. Read it before you touch scoping, or when you design how a database provider should key its rows.

- **Status:** Accepted. The scope design is in the first cache commit `8db3e85` (2026-12-16). The fingerprint domain string was changed in `6c3f0ac` (2026-12-16; the commit message says "scope fingerprints changed (new domain string)").

## Context

A semantic cache can leak data in a way a normal cache cannot: a similar question from another tenant, or from a user with fewer permissions, could match. Looking up "closest vector overall" and filtering afterwards is risky. Isolation must be structural, not an afterthought.

## Decision

- **Explicit scope on every call.** `CacheScope` (src/Semdis.Abstractions/Scoping/CacheScope.cs) has six required fields: `TenantId`, `AuthorizationScope`, `KnowledgeRevision`, `RequestContext`, `EmbeddingModel`, `EmbeddingDimensions`. Callers use `SemdisScope` (four fields) and the facade binds it to a `CacheScope` with the embedder identity (`SemdisScope.Bind`). Text fields must not be blank; strings compare ordinally.
- **One partition per scope.** `InMemoryStore` keeps a `ConcurrentDictionary<CacheScope, Partition>`. A lookup finds the partition for the exact scope first. Nothing is searched across partitions, so an identical question or vector in another scope is always a miss.
- **The embedding model is part of the scope.** Vectors from different models, or with different dimensions, are never compared.
- **Changing `KnowledgeRevision` moves lookups to a new empty partition**, which is how a knowledge update invalidates old answers.
- **Fingerprint:** `CacheScope.Fingerprint` is `"v1:"` plus 64 lowercase hex characters of a SHA-256 over every field, with fields hashed individually so separators in values cannot collide. It is the same in every process and on every machine. It is lazily computed and cached.
- The fingerprint is an identifier, **not a secret and not authorization**. The in-process engine does not use it.
- **Late-response protection:** `GetScopeVersion` plus the `ExpectedScopeVersion` option lets a caller refuse to store an answer if the scope was invalidated while the provider was working.
- In the chat middleware, the request fingerprint (`chatctx-v1:` plus SHA-256, from `Sha256ChatRequestFingerprinter`) becomes the `RequestContext` field. The tenant, authorization and knowledge revision are deliberately not hashed into it, because they are separate scope fields and can be invalidated per scope. If the scope cannot be resolved, there is no default scope: the request bypasses.

## Consequences

- Tenant and permission isolation holds by construction, and is tested (`ScopeIsolationTests`, `TenantIsolationTests`, the 10,000-operation concurrency test).
- Each distinct scope creates its own partition, so a very large number of tiny scopes means a very large number of partitions. How the limits and eviction interact with that is described in the cache engine page.
- The `v1:` prefix versions the fingerprint. Changing the format would be a breaking change for anything that stored it. No code stores it today (the in-process engine does not use it).
- A provider must preserve the same isolation: it cannot do "nearest vector first, filter later".

> **PLANNED - not built yet:** database providers (PostgreSQL with pgvector, Azure Cosmos DB, MongoDB, Redis, Qdrant and others) that could use the fingerprint to partition data. How a provider keys its data is not decided. Today only the in-memory store exists.

## Related

- [Components: abstractions](../components/abstractions/README.md)
- [Components: cache engine](../components/cache-engine/README.md)
- [Extending: store providers](../extending/README.md)
- [ADR 0007](0007-core-engine-frozen-until-redesign.md)
- [Decisions index](README.md)
