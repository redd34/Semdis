# Idea: an OpenAI-compatible gateway, so any language adopts Semdis by changing one URL

`./run.sh` starts the gateway twice (Observe, then Serve) and calls it with the unmodified official OpenAI Python SDK and curl. Design page: `design.html`.

## Problem
The planned server (`docs/extending/servers-and-hosting.md`) exposes `ISemdisCache` verbs. A Python or JavaScript team would have to learn a new
wire contract, call get, then the model, then set, and build the safety rules (eligibility, fingerprint, admission) again, because those live in the
chat middleware, not in the cache API.

## Proposal
Ship the server's first endpoint as `POST /v1/chat/completions`, a thin host around the existing `IChatClient` middleware:
- the app changes `base_url` and its key, nothing else;
- the gateway key decides the tenant; the body cannot;
- Observe is the default, so a team learns its would-hit rate on real traffic with no answer ever changed;
- anything the gateway does not translate bypasses the cache (marked as an additional property, so the existing rule does the work);
- the outcome comes back in an `x-semdis` header.

No client library, no DTO package, no change to `src/`. The `ISemdisCache` REST verbs can follow later.

## What is new
The server is planned. An OpenAI-compatible surface, an observe-only gateway, and reuse of the chat safety rules are not in the plan, issues or docs.
Competitors have the surface already (GPTCache server, LiteLLM proxy, Azure API Management), so it is expected.

## Spike limits (not a product)
Fake upstream and toy embedder. Text only. Untranslated fields bypass the cache but are dropped, not forwarded: a real gateway must forward the raw
request to the upstream for every bypass, and pass usage, finish reason and errors through. Streaming sends no `x-semdis` header. Not tested: load,
concurrency, client disconnects, real providers, JavaScript SDK.

## Risks
A network hop (cost unmeasured). The gateway holds provider keys and prompt text. Most OpenAI SDK calls omit `temperature`, which Semdis bypasses
by default, so the gateway needs a clear setting and a clear header. LiteLLM's exact cache leaked across teams (issue 49313): tenant scope must be on by default, as here.

## Smallest first step
A `samples/Semdis.Gateway` of about 150 lines with pass-through forwarding and one integration test per bypass case.
