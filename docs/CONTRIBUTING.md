# Writing and maintaining the docs

**What this is:** the rules for adding or changing pages under `docs/`. Read it before you write a page. The goal is docs that a new .NET developer can follow and that stay true as the code changes.

## Where things go

| Folder | Put here |
|---|---|
| `docs/overview/` | What Semdis is, concepts, vocabulary, packages, getting started |
| `docs/code-flow/` | How a request moves through the code, step by step, with diagrams |
| `docs/components/` | One subfolder per part of the product: `abstractions`, `cache-engine`, `hosting-and-di`, `chat-middleware`, `telemetry`, `dashboard`, `configuration` |
| `docs/extending/` | How to add a store provider, vector index algorithm, normalizer, eviction policy, server, and so on |
| `docs/engineering/` | Repo rules, build, lint, tests, CI, release |
| `docs/decisions/` | Short records of why we chose something (one file per decision) |
| `docs/assets/css/` | The one stylesheet, `docs.css` |
| `docs/assets/images/<section>/` | SVG diagrams, see the [diagram style guide](assets/images/README.md) |
| `docs/_templates/` | Copy-me page templates (not published content) |

The [project page](https://redd34.github.io/Semdis/) is not part of these docs. It is the folder `site/` (plain HTML, CSS and one script, no build), and `.github/workflows/pages.yml` publishes it when a change reaches `main`. Its code samples and speed numbers are copies, so update them when the API or [benchmarks](engineering/benchmarks.md) change. The README shows `site/dashboard.png` too.

Do not create top-level folders named `architecture`, `design`, `research` or `tracker`, and no file named `work-tracker.html`. They collide with private local files.

## Markdown or HTML?

- **Markdown (`.md`) is the default.** GitHub renders it, diffs are easy to review. Start from [`_templates/page.md`](_templates/page.md).
- **HTML is for visual pages**: the landing page, and code-flow pages where figures and layout matter. Start from [`_templates/page.html`](_templates/page.html). HTML pages use only `assets/css/docs.css`. No frameworks, no external scripts, no big inline styles.
- A topic can have both: the `.md` as the readable reference and an `.html` as the illustrated walk-through. Link them to each other.

## Page shape

1. Title.
2. One paragraph starting "What this is" that says what the page covers and when to read it.
3. Content: short paragraphs, lists, tables. Explain why, not only what.
4. A **Related** section with relative links.

Use plain, simple language. Define a term the first time you use it.

## Keep it true: cite the code

- Every type name, member, namespace, path, default value and behaviour must be checked against the code. Open the file, do not rely on memory.
- Cite repo-relative source paths, for example `src/Semdis.InMemory/InMemoryStore.cs`, so a reader can jump to it.
- Link with relative links only. Never link to files outside the repo.
- When code changes, search `docs/` for the type or path name and update every page that mentions it. A pull request that renames a public type should touch the docs too.
- Do not copy long code blocks that will rot. Short snippets are fine; point to the source file for the rest.

## Planned versus existing

Future work is documented so we can design for it, but it must never read like it exists.

- Mark it with the **planned** callout (HTML: `<div class="callout planned">`; Markdown: a quote starting `**PLANNED - not built yet:**`).
- In diagrams, planned parts have a dashed coral border and the word "Planned".
- If something is unknown, say "unknown" or "not decided". Do not guess.

Currently planned (see the extending section): storage providers for more databases through `ISemdisStore` (Azure Cosmos DB, MongoDB, Redis, Qdrant and others; PostgreSQL with pgvector exists), approximate vector indexes (HNSW, IVF), hybrid lexical matching, a standalone dockerized Semdis server, and richer serving policies (staleness, token-savings metrics) for the chat middleware.

## Diagrams

- Hand-written SVG in `docs/assets/images/<section>/<kebab-name>.svg`.
- Follow the [diagram style guide](assets/images/README.md): palette colors only, readable text, `<title>` and `<desc>`.
- Number steps in the diagram and in the page text so they match.
- Always give an `alt` text.

## Previewing HTML locally

Open the file in a browser (`docs/index.html`), or serve the folder:

```bash
cd docs && python3 -m http.server 8080
# then open http://localhost:8080/
```

Check at a narrow width too (resize the window or use the browser device mode). To take a screenshot with Chrome:

```bash
"/Applications/Google Chrome.app/Contents/MacOS/Google Chrome" --headless=new --disable-gpu \
  --window-size=1300,2200 --screenshot=/tmp/shot.png file://$PWD/docs/index.html
```

Note: nav links to section folders point at each section's `README.md`. A browser opens a Markdown file as plain text; on GitHub it renders. That is expected.

## Style rules for HTML

- Light theme. Palette: coral `#F7444E` (accent only, never for body text), paper `#F7F8F3`, teal `#78BCC4` (support; teal text only on navy), navy `#002C3E` (text and dark bands).
- Fonts: Atkinson Hyperlegible Next (text) and Atkinson Hyperlegible Mono (code), loaded in `docs.css`.
- Use the classes listed in the [docs README](README.md#html-conventions) instead of inventing new ones. If you need a new class, add it to `docs.css`, not inline.

## Privacy

Write "Saurav Lall" as the author and nothing more about people. No email addresses, employers or private details. No links to files outside the repo.

## Related

- [Docs home](README.md)
- [Diagram style guide](assets/images/README.md)
- [Page templates](_templates/page.md)
