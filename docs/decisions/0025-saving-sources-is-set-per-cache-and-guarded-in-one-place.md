# ADR 0025: What is saved of a source is set per cache and guarded in one place

**What this is:** the decision on how a cache saves the documents an answer came from: what is saved, where the limits are checked, and what they protect against. Read it before you change `CachedSource`, `SourceGuardStore` or the stored form of sources.

- **Status:** Accepted.

## Context

An application that answers from documents (retrieval-augmented generation) wants a cached answer to come back with its sources. Some want only the ids of the documents, some links and titles, some the passages, and some fields of their own, such as the payload of a point in a vector database. Before this, `CachedResponse` held one text.

A source is also a way in for content that nobody checked: a very large passage, a payload with fields that should not leave their database, or a document that is not trusted. The size limits of Semdis did not help, because `MaxEntryBytes` worked only with the in-memory store.

Rejected:

- **Any object of the application, with its own serializer.** Semdis could then limit only the total size, could not remove answers by document, and could not give citations back in a chat.
- **Each passage saved once, with answers that point to it.** It saves space, but it is a second set of data to keep in step with the first, in every database.
- **Cutting a long passage or list to the limit.** Half a passage can say the opposite of the whole.

## Decision

- **A source has a fixed shape** (`CachedSource`): an id, and optionally a link, title, version, passage, the places in the answer that cite it, and named metadata values, which may be nested JSON.
- **Each cache chooses what is saved**, at startup, with the usual options (`SemdisSourceOptions`, section `Sources`): `None` (the default), `Ids`, `References` or `Passages`. A metadata field is saved only when the settings name it.
- **One guard for every store.** `CacheComposer` puts `SourceGuardStore` directly around the store, so every write through the cache or its `Store` passes it and metrics see what it refused. It drops what the cache does not save, checks the limits, asks the `ISourcePolicy` if there is one, and adds the removal tags. It drops the same parts on a read, so a stricter `Save` also holds for older entries. The limits and the policy apply to writes only.
- **An answer over a limit is not cached.** Nothing is cut short. The caller still gets the answer it computed. A policy that throws counts as a refusal.
- **`MaxEntryBytes` works with every store.** The guard checks it for a store without size limits of its own.
- **A store keeps the sources as one opaque text** (`CachedResponse.SerializeSources`), with a format number. In a cache that saves sources, a text that cannot be read makes the entry a miss: an answer is never returned as if it had no sources.
- **Removal by document uses tags.** Each source adds a tag with a hash of its id, so removal has the protection against late writes that tags have in every store. These tags have a limit of their own (64) and do not use up the 16 of the caller.
- **A store says that it keeps sources** (`StoreCapabilities.Sources`). A cache that saves sources in a store that does not fails at startup.
- **PostgreSQL keeps the sources with the id of their entry**, because it is the one database store with released versions. A writer that does not know the column replaces the answer and leaves the column, and the old sources must not go with the new answer. The column is added to an older table only when a cache saves sources.

## Consequences

- **Limits stop flooding, not a small wrong passage.** Against that there are scopes, the policy, and removal by document. An application can also compare `CachedSource.Version` with the current version of the document before it uses a hit.
- Sources are stored in plain text, like the answer. Metadata fields are chosen by their top-level name, and everything nested in a named field is saved. A list of documents tells everyone who shares the scope that the documents exist.
- Removal by document finds only entries that were written with `AllowRemovalBySource` on.
- Every instance of an application must run a version that knows sources before one of them saves any: an earlier version refuses to read an entry with more than 16 tags, and takes a list without an answer for an empty answer.
- Removal by document works within one scope. The only removal across scopes is that of a whole tenant ([ADR 0032](0032-erasing-a-tenant-refuses-first-and-deletes-after.md)).
- One question has one entry. An application that caches both the answer to a question and the list of documents for it needs two caches.
- An in-memory cache that saves no sources costs what it did before. The in-memory engine changed in three places: the size of the sources is added to the estimate, the tags of sources are counted apart, and sources are dropped when `KeepSources` is off.
- A third-party store must keep `StoreRecord.Sources`, or `CachedResponse.Sources` when it implements `ISemdisStore` itself, before it may report the capability.
- The chat middleware saves and returns citations ([ADR 0026](0026-a-chat-answer-is-cached-with-all-its-citations-or-not-at-all.md)).

## Related

- [Settings for sources](../components/configuration/README.md#semdissourceoptions-sources)
- [Storage providers](../extending/storage-providers.md)
- [ADR 0007: changes to the engine](0007-core-engine-frozen-until-redesign.md)
- [ADR 0011: store factory and capability flags](0011-store-factory-and-capabilities.md)
- [Privacy and data isolation](../guides/privacy-and-isolation.md)
- [Decisions index](README.md)
