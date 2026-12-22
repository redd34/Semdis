# Defect: different programs are an "exact" hit because indentation and line breaks are erased

Run `./run.sh`.

The default `ExactMatchMode.Normalized` collapses every white-space run, newlines included, to one space
(`src/Semdis.Abstractions/Matching/QuestionKey.cs`, `CollapseWhiteSpace`). Two Python programs that differ only in indentation,
or two YAML documents with different nesting, share one key.

It bites hardest for long prompts: `MaxSemanticQuestionChars` promises "only an identical one hits"
(`src/Semdis.Extensions.AI/Options/SemdisChatOptions.cs:47`), and exact hits skip `ServeSimilarityThreshold`.

Stated fairly: ADR 0006 chose the collapsing on purpose (to ignore "harmless" differences). `ExactMatch = Ordinal` avoids it (shown in the run).
For questions under 512 characters a real embedding model may still match the two semantically; not tested with a real model.

## Proposal

Keep the default for one-line questions. When the text has more than one line, keep line breaks and leading white space; still trim
trailing white space and unify CRLF and LF. Change is in `Semdis.Abstractions` only (no engine change). PostgreSQL stored keys for multi-line
questions change, so those rows stop matching exactly once.

```text
"How do I  return an item? "  -> "How do I return an item?"        (unchanged)
"for x:\n    a()\n    b()"    -> "for x:\n    a()\n    b()"         (today: "for x: a() b()")
"for x:\n    a()\nb()"        -> "for x:\n    a()\nb()"             (today: "for x: a() b()")
```
