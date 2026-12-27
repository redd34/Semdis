# Semdis documentation

**What this is:** the start page for the Semdis docs. Semdis (SEMantic DIctionary Server) is an open-source .NET 10 / C# 14 semantic cache by Saurav Lall: it answers a repeated or near-identical question from memory instead of calling the model again. These docs explain how the code is built, how a request flows through it, and how to extend it with new databases, search algorithms and servers. Read this page first to pick your path.

> **Status:** every section below is written. Anything marked **PLANNED** describes future work, not shipped code. Every type, path and default in these pages was checked against the code; if you find a mismatch, the code wins, so please fix the page.

## How the docs are organised

| Folder | What you find |
|---|---|
| [`overview/`](overview/README.md) | What Semdis is, vocabulary, the packages and the `Semdis.Testing` kit, getting started |
| [`code-flow/`](code-flow/README.md) | How a request moves through the code, with diagrams |
| [`components/`](components/README.md) | One subfolder per part of the product (see below) |
| [`extending/`](extending/README.md) | The database stores, how to add a provider, and how to add index algorithms and servers (mostly PLANNED) |
| [`guides/`](guides/README.md) | Task-focused guides, such as privacy and data isolation and choosing a threshold |
| [`engineering/`](engineering/README.md) | Repo rules, build, lint, tests, CI, releasing, benchmarks |
| [`roadmap.md`](roadmap.md) | What is done, in progress and planned |
| [`decisions/`](decisions/README.md) | Why we chose what we chose |
| [`assets/`](assets/images/README.md) | Shared stylesheet and SVG diagrams, plus the diagram style guide |
| [`_templates/`](_templates/page.md) | Copy-me templates for new pages |

Component subfolders:

| Folder | Package / topic |
|---|---|
| [`components/abstractions/`](components/abstractions/README.md) | `Semdis.Abstractions`: contracts and shared store helpers, no other Semdis package |
| [`components/cache-engine/`](components/cache-engine/README.md) | `Semdis.InMemory`: the in-memory engine |
| [`components/hosting-and-di/`](components/hosting-and-di/README.md) | `Semdis`: dependency injection, builders, composition |
| [`components/chat-middleware/`](components/chat-middleware/README.md) | `Semdis.Extensions.AI`: `IChatClient` middleware |
| [`components/telemetry/`](components/telemetry/README.md) | Traces, metrics, logs |
| [`components/dashboard/`](components/dashboard/README.md) | `Semdis.Dashboard`: a local page that shows the metrics |
| [`components/configuration/`](components/configuration/README.md) | Options and configuration layering |

There is also a visual landing page: open [`index.html`](index.html) in a browser.

## Reading paths

### I want to use Semdis

1. [Overview](overview/README.md) for the concepts and packages.
2. [Hosting and DI](components/hosting-and-di/README.md) to register a cache.
3. [Configuration](components/configuration/README.md) for the settings.
4. [Chat middleware](components/chat-middleware/README.md) if you cache `IChatClient` calls.
5. [Dashboard](components/dashboard/README.md) to see what the cache is doing while you debug.
6. The runnable samples: `samples/Semdis.Sample/Program.cs`, and `samples/Semdis.DashboardSample` for the dashboard.

### I want to understand the engine

1. [Code flow](code-flow/README.md) for the big picture.
2. [Abstractions](components/abstractions/README.md) for the contracts.
3. [Cache engine](components/cache-engine/README.md) for the store, index, eviction and expiry.
4. [Engineering](engineering/README.md) for the rules the code follows.

### I want to add a database provider, an algorithm or a server

1. [Abstractions](components/abstractions/README.md): read `ISemdisStore`, `IVectorIndex` and the base classes.
2. [Extending](extending/README.md): the extension points and the planned work.
3. [Cache engine](components/cache-engine/README.md): see how the in-memory implementation does it today.
4. [Decisions](decisions/README.md): check why things are shaped this way before changing them.

> **PLANNED - not built yet:** (see the [roadmap](roadmap.md) for the order and status) a SQL Server store; approximate vector indexes (HNSW, IVF); hybrid lexical and sparse matching; a standalone dockerized Semdis server; a staleness policy and token-savings metrics for served chat hits. Today there are the in-memory store and database stores for PostgreSQL, Azure Cosmos DB, DynamoDB, Qdrant, Redis, MongoDB and SQLite ([storage providers](extending/storage-providers.md)); the facade picks each cache's store through an `ISemdisStoreFactory` (`UseStore` on the builder, `src/Semdis/Composition/CacheComposer.cs`), which is the seam every store plugs into.

## All pages

| Page | Description |
|---|---|
| [README.md](README.md) | This page: start here |
| [index.html](index.html) | Visual landing page with reading paths as cards |
| [CONTRIBUTING.md](CONTRIBUTING.md) | How to write and maintain these docs |
| [overview/README.md](overview/README.md) | What Semdis is, semantic caching in plain words, the packages and the `Semdis.Testing` kit, repo map, engineering rules, entry-point snippets |
| [overview/glossary.md](overview/glossary.md) | Plain-language definitions of the terms used in the docs |
| [overview/codebase.html](overview/codebase.html) | Picture-first tour of the packages and folders |
| [code-flow/README.md](code-flow/README.md) | Ten request flows in Markdown, with diagrams |
| [code-flow/index.html](code-flow/index.html) | The same flows as one page with figures and step tables |
| [components/README.md](components/README.md) | Index of the component pages |
| [components/abstractions/README.md](components/abstractions/README.md) | `Semdis.Abstractions`: the contracts, results and scoping types |
| [components/cache-engine/README.md](components/cache-engine/README.md) | `Semdis.InMemory`: store, index, eviction, expiry, options and defaults |
| [components/cache-engine/internals.html](components/cache-engine/internals.html) | Pictures of a partition, the flat index scan and the lookup decision |
| [components/hosting-and-di/README.md](components/hosting-and-di/README.md) | `Semdis`: `AddSemdis`, builders, composition, embedders, replaceable services |
| [components/chat-middleware/README.md](components/chat-middleware/README.md) | `Semdis.Extensions.AI`: `IChatClient` middleware, modes, fingerprinting, scopes |
| [components/telemetry/README.md](components/telemetry/README.md) | Metrics, traces and logs and their tags, for the cache and the chat middleware |
| [components/dashboard/README.md](components/dashboard/README.md) | `Semdis.Dashboard`: the local page, its feed, its safety defaults and troubleshooting |
| [components/configuration/README.md](components/configuration/README.md) | Options, defaults and how configuration layers |
| [extending/README.md](extending/README.md) | Extension points and the PLANNED work |
| [extending/extension-points.html](extending/extension-points.html) | One picture of every seam, with planned work dashed |
| [extending/storage-providers.md](extending/storage-providers.md) | The database stores and how to add another |
| [extending/indexes-and-algorithms.md](extending/indexes-and-algorithms.md) | Adding vector index algorithms and match guards (mostly PLANNED) |
| [extending/servers-and-hosting.md](extending/servers-and-hosting.md) | A standalone Semdis server (PLANNED) |
| [extending/embedders.md](extending/embedders.md) | Plugging in your own embedder |
| [extending/chat-policies.md](extending/chat-policies.md) | Chat policies: scope, admission, fingerprinting and observers |
| [engineering/README.md](engineering/README.md) | Repo rules, layering, the structure tests |
| [engineering/quality-tools.md](engineering/quality-tools.md) | Analyzers, lint scripts, mutation testing and CI gates |
| [engineering/testing.md](engineering/testing.md) | Test projects and how to run them |
| [engineering/releasing.md](engineering/releasing.md) | Versions from tags, the release workflow, one-time NuGet setup |
| [engineering/benchmarks.md](engineering/benchmarks.md) | What is measured, how to rerun, results and hardware |
| [guides/README.md](guides/README.md) | Index of the guides |
| [guides/privacy-and-isolation.md](guides/privacy-and-isolation.md) | Scopes, what is stored in plain text, and how to avoid leaking answers |
| [guides/source-caching.md](guides/source-caching.md) | Saving the documents an answer came from: settings, chat citations, a Qdrant example and a rule of your own |
| [guides/choosing-a-threshold.md](guides/choosing-a-threshold.md) | Measured hit and wrong-hit rates per threshold with a real embedding model, and how to rerun them |
| [roadmap.md](roadmap.md) | Checkpoints, planned databases, server and open decisions |
| [decisions/README.md](decisions/README.md) | Index of decision records |
| [decisions/0001-namespaces-follow-folders.md](decisions/0001-namespaces-follow-folders.md) | ADR 0001: namespaces follow folders |
| [decisions/0002-constants-in-one-file-per-package.md](decisions/0002-constants-in-one-file-per-package.md) | ADR 0002: constants in one file per package |
| [decisions/0003-public-types-behind-interfaces-with-base-classes.md](decisions/0003-public-types-behind-interfaces-with-base-classes.md) | ADR 0003: public types behind interfaces, with base classes |
| [decisions/0004-observe-mode-default-calls-provider-once.md](decisions/0004-observe-mode-default-calls-provider-once.md) | ADR 0004: Observe mode calls the provider exactly once |
| [decisions/0012-serve-mode.md](decisions/0012-serve-mode.md) | ADR 0012: Serve mode answers from the cache when you opt in |
| [decisions/0005-cache-scope-partitions-and-sha256-fingerprint.md](decisions/0005-cache-scope-partitions-and-sha256-fingerprint.md) | ADR 0005: scope partitions and the SHA-256 fingerprint |
| [decisions/0006-normalized-exact-matching-no-added-latency.md](decisions/0006-normalized-exact-matching-no-added-latency.md) | ADR 0006: normalized exact matching adds no latency |
| [decisions/0007-core-engine-frozen-until-redesign.md](decisions/0007-core-engine-frozen-until-redesign.md) | ADR 0007: the in-memory engine changes in small, measured steps |
| [decisions/0025-saving-sources-is-set-per-cache-and-guarded-in-one-place.md](decisions/0025-saving-sources-is-set-per-cache-and-guarded-in-one-place.md) | ADR 0025: what is saved of a source is set per cache and guarded in one place |
| [decisions/0008-durable-agents-semdis-in-the-agent-chat-client.md](decisions/0008-durable-agents-semdis-in-the-agent-chat-client.md) | ADR 0008: durable agents and the chat client |
| [decisions/0009-unset-temperature-defaults-to-bypass.md](decisions/0009-unset-temperature-defaults-to-bypass.md) | ADR 0009: an unset temperature bypasses |
| [decisions/0027-semdis-does-not-key-the-scope-fingerprint.md](decisions/0027-semdis-does-not-key-the-scope-fingerprint.md) | ADR 0027: Semdis does not key the scope fingerprint |
| [decisions/0028-the-store-seam-stays-experimental-until-the-1-0-candidate.md](decisions/0028-the-store-seam-stays-experimental-until-the-1-0-candidate.md) | ADR 0028: when the store provider seam stops being experimental |
| [decisions/0010-lint-and-quality-tooling.md](decisions/0010-lint-and-quality-tooling.md) | ADR 0010: lint and quality tooling |
| [decisions/0013-versioning-from-tags-and-trusted-publishing.md](decisions/0013-versioning-from-tags-and-trusted-publishing.md) | ADR 0013: versioning from tags and trusted publishing |
| [decisions/0014-async-store-contract.md](decisions/0014-async-store-contract.md) | ADR 0014: the store contract is asynchronous |
| [decisions/0016-cache-metrics-as-an-opt-in-store-decorator.md](decisions/0016-cache-metrics-as-an-opt-in-store-decorator.md) | ADR 0016: cache metrics are an opt-in store decorator |
| [decisions/0017-dashboard-safety-defaults.md](decisions/0017-dashboard-safety-defaults.md) | ADR 0017: the dashboard's safety defaults |
| [decisions/0019-multi-line-text-keeps-its-layout.md](decisions/0019-multi-line-text-keeps-its-layout.md) | ADR 0019: exact matching keeps the layout of text on several lines |
| [decisions/0020-the-application-selects-the-question.md](decisions/0020-the-application-selects-the-question.md) | ADR 0020: the application selects the question in a user message |
| [assets/images/README.md](assets/images/README.md) | Diagram style guide for SVG authors |
| [assets/images/_template/example.svg](assets/images/_template/example.svg) | Example diagram that follows the guide |
| [assets/css/docs.css](assets/css/docs.css) | The one shared stylesheet |
| [_templates/page.md](_templates/page.md) | Markdown page template |
| [_templates/page.html](_templates/page.html) | HTML page template |

The SVG diagrams live in `assets/images/<section>/` and are embedded by the pages above. When you add a page, add it to this table and to [`index.html`](index.html).

## HTML conventions

HTML pages share `assets/css/docs.css`. Copy [`_templates/page.html`](_templates/page.html) and keep these class names:

| Class | Use |
|---|---|
| `.site-nav` | Top navigation (Home, Overview, Code flow, Components, Extending, Engineering, Decisions). Mark the current section with `aria-current="page"` |
| `.page`, `.content`, `.page-header` | Page wrapper, readable text column (about 46rem), header with `.eyebrow`, `h1`, `.lead` |
| `.callout.note` / `.callout.planned` / `.callout.warning` | Callouts. Structure: `<div class="callout planned"><span class="callout-title">Title</span><p>Text</p></div>`. The planned callout adds the word "PLANNED" itself |
| `figure.diagram` | Diagram: `<figure class="diagram"><img src="..." alt="..."><figcaption><strong>Figure 1.</strong> Caption</figcaption></figure>` |
| `.table-wrap > table` | Tables (wrap for horizontal scroll on phones) |
| `.card-grid` (`.three` for 3 columns) `> li.card` (`.card.accent`) | Card grids, with `h3`, `p` and `a.go` |
| `.related` | The closing "Related" block |
| `.tag`, `.tag.planned` | Small inline labels |
| `.hero`, `.band` | Dark bands on the landing page |
| `.site-footer` | Footer |

Palette rules: coral is for fills, dots and large text only; teal text only on navy. Details in [CONTRIBUTING.md](CONTRIBUTING.md).

## Related

- [Contributing to the docs](CONTRIBUTING.md)
- [Diagram style guide](assets/images/README.md)
- [Project README](../README.md)
