# ADR 0019: Exact matching keeps the layout of text on several lines

**What this is:** the decision that the default exact match no longer joins lines or drops indentation. It amends [ADR 0006](0006-normalized-exact-matching-no-added-latency.md). Read it before you change what `ExactMatchMode.Normalized` ignores.

- **Status:** Proposed in the pull request that adds this record.

## Context

ADR 0006 collapses every run of white space to one space. Line breaks and indentation are white space, so two Python programs that differ only in the indentation of one line, or two YAML documents that nest a key differently, had the same exact-match key. The second one got the answer of the first. An exact hit is served without any similarity check, so it must not be wrong.

## Decision

The rule depends on the text after white space around it is trimmed. It applies to `Normalized` and `NormalizedIgnoreCase`. Source: `src/Semdis.Abstractions/Matching/QuestionKey.cs`.

- **No line break left (text on one line):** as before. Trim, and collapse each run of white space to one space. A question typed with a trailing newline still matches.
- **Line breaks left (text on several lines):**
  - CRLF, CR, U+0085, U+2028 and U+2029 become a line feed. Vertical tab and form feed are ordinary white space, not line breaks.
  - White space at the end of each line is removed.
  - Blank lines before and after the text are removed. Blank lines inside it stay.
  - Everything else stays: the indentation of every line, the first one included, and the spaces and tabs inside a line.
- Unicode NFC applies in both cases.

The indentation of the first line is kept because a pasted block often starts indented, and removing it would change how that line relates to the next ones. Spaces inside a line are kept because text on several lines is often code or a table, where they can be part of a string or a column. When in doubt the rule keeps the difference: a wrong miss costs one call, a wrong hit gives a wrong answer.

## Consequences

- Two copies of a multi-line question that differ in inner spacing or wrapping no longer match exactly. They can still match semantically.
- Text on one line is still collapsed, so `print('a  b')` and `print('a b')` still share a key. Use `ExactMatchMode.Ordinal` when that matters.
- Clean text on several lines now takes the lookup path for canonical text. Nothing is allocated, as ADR 0006 requires.
- The in-memory store keeps nothing across restarts, so it needs no migration.
- PostgreSQL rows written for text on several lines hold the key of the lines joined into one. A multi-line question no longer finds them. A one-line question could, so `PgVectorStore` checks the stored question of an exact hit that has a line break and reports a miss if its key is not the one asked for. Storing the multi-line question again adds a second row; the old one stays until it expires, is removed or invalidated, or the joined one-line question replaces it. Until then a semantic lookup can return either.
- Another store that keeps `GetStorageKey` results has the same old keys and needs the same check, or an empty table.

## Related

- [ADR 0006](0006-normalized-exact-matching-no-added-latency.md)
- [Components: cache engine](../components/cache-engine/README.md)
- [Storage providers](../extending/storage-providers.md)
- [Decisions index](README.md)
