# Say which request field is splitting the chat cache

Kind: idea. Size: S. No engine change.

## Problem
The chat middleware hashes provider, model, instructions, system messages, sampling options and more into `RequestContext`
(`src/Semdis.Extensions.AI/Runtime/ChatProbeRunner.cs:91`, `Fingerprinting/Sha256ChatRequestFingerprinter.cs:51`).
That is correct and safe. But one value that changes per request (the time in a system prompt, a computed `MaxOutputTokens`)
gives every request its own scope. The hit rate is then 0 for ever, each request adds a partition and an entry, and
nothing says why: no log line, no metric tag, and the fingerprint is an opaque hash.

## Who it affects
Any team using the middleware whose framework builds the prompt per request: agents, templates with "today is ...", token budgeting.

## Evidence (`run.sh`)
Same question 50 times, Observe mode. Control (fixed prompt): 49 of 49 repeats would hit, 1 entry.
Time in the system prompt: 0 hits, 50 entries. Computed token budget: 0 hits, 50 entries.
The only log line at Information or above in all three runs is the start-up line 2014.

## Proposal
While fingerprinting, keep a 64-bit hash of each field's value and count new values per field (capped at 1,000 a field).
- Counter `semdis.chat.context.new_values`, tag `semdis.field`. It shows in the PR 44 dashboard's Metrics view with no dashboard change
  (the dashboard page says a new instrument needs none; here only the meter was read, the page was not opened for this entry).
- One throttled warning: "`system.text` had a new value on 49 of the last 50 requests, so nothing can hit".

The spike does it with public API only, by subclassing `Sha256ChatRequestFingerprinter` and wrapping `ICanonicalWriter`
(`app/ExplainingFingerprinter.cs`). Field names and hashes only: no text, so ADR 0017's "metrics only" holds.

## Public API
None required if built in. Optionally `SemdisChatOptions.ReportContextChanges` (default on).

## Risks
- A field with few values (one prompt per feature, or per tenant) is normal. Warn only when new values are close to the request count.
- Fields written through `IFingerprintContributor` go through `ForContributor` and are not counted by the spike.
- The spike replaces the fingerprinter with `UseFingerprinter`, which silently drops registered contributors and provider adapters
  (`SemdisChatBuilder.cs:229`). That is why this belongs inside the library and not in every app.
- Message-level trusted properties reuse one tag per message; counts for those tags mix messages.
- A hash per value costs one SHA-256 per field per request. Unmeasured.

## First step
Count inside `Sha256ChatRequestFingerprinter` and add the counter. The warning comes second.

## Not tested
Streaming, several tenants at once, multi-turn with the bypass off.
