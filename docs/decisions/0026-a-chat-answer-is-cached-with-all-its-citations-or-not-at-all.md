# ADR 0026: A chat answer is cached with all its citations, or not at all

**What this is:** the decision on how the chat middleware saves the citations of an answer, gives them back, and lets an application add its own sources. Read it before you change `CitationReader`, `ChatReplayFactory` or `IChatSourceProvider`.

- **Status:** Accepted.

## Context

Until now an answer with citations was never cached, because a replay would lose them. Caches can now save sources ([ADR 0025](0025-saving-sources-is-set-per-cache-and-guarded-in-one-place.md)).

Clients report citations in different ways. The normal response has them on the text they belong to. While streaming, Microsoft's OpenAI client sends them at the end, on a content without text, with positions in the whole message. The Anthropic client sends them on an empty text without positions, and cites a document inside the prompt by its title only.

Rejected:

- **Dropping a citation that cannot be saved.** The user would read a claim without the source that the first user saw.
- **Using the title as the id.** Two documents can have one title.
- **A type-based `UseSourceProvider<T>()`, or a provider from dependency injection.** One client serves every user, and a scoped service would keep the first one. Hit verifiers had that problem.
- **Replaying a cited answer in chunks, with the citations at the end.** `ToChatResponse` does not join content that has annotations, so the joined stream would differ from the normal response.

## Decision

- **Only a cache that saves sources gets cited answers.** `ISemdisCacheEngine.KeepsSources` says so. A cache that does not answer counts as one that saves none.
- **All citations or none.** An annotation on the answer text that is not a citation, names neither a file nor a link, or points outside the text rejects the answer with `unsupported_citation`. An entry with sources, cited or added by the application, carries the tag `semdis:sources`, and is not served when the cache does not return them any more, because `Sources:Save` was turned off.
- **Positions count in the whole answer.** On a content with text they are moved by the text before it. On a content without text they already count in the message. A citation without a position on one of several contents gets the place of that content, so joining them does not lose which claim it is for.
- **The id is the file id, or else the link.** Citations that agree in id, link, title and snippet are one source with several places.
- **A served answer has one citation for each source**, on one text, also in a stream. The `CachedSource` is its raw representation.
- **The application's sources win over a citation of the same id.** A citation is joined with a source only when it can mean no other: with several passages of one document, the one that contains the snippet. Otherwise it stays a source of its own.
- **They are asked for in the async flow in which the request started**, like the scope, and not in that of whoever reads the end of a stream. Otherwise one user's documents could go into another's scope. They run after the admission policy accepted the answer and share the admission deadline with the write. If they fail, the answer is not cached.

## Consequences

- A streamed answer with citations arrives in one update when it is served, whatever `ReplayChunkChars` is.
- With `Save` set to `Ids`, the form of an id decides whether it comes back as a file id or a link.
- Annotations on reasoning are ignored, because reasoning is never served.
- The tool name, raw representation and additional properties of the model's citations are not saved.
- Documents that the application added come back as citations, also when the model did not cite them.
- `RemoveBySourceAsync` cannot reach chat entries, because the application does not know their scope. A hit verifier that compares versions can reject them.
- A cache that wraps another one must pass `KeepsSources` on, or cited answers are not cached.

## Related

- [Guide: caching the sources of answers](../guides/source-caching.md)
- [ADR 0012: Serve mode](0012-serve-mode.md)
- [ADR 0025: what is saved of a source](0025-saving-sources-is-set-per-cache-and-guarded-in-one-place.md)
- [Decisions index](README.md)
