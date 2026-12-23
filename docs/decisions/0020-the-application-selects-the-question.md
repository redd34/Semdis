# ADR 0020: The application selects the question in a user message

**What this is:** the decision that the application, not Semdis, says which part of a user message is the question, and that all other text separates entries. Read it before you change `UseQuestionSelector` or add automatic detection of context.

- **Status:** Accepted (2026-12-23).

## Context

Many prompts put retrieved context and the question into one user message. The chat middleware embedded the whole text, so shared context made different questions look alike: with bge-small, 100 characters of it pushed 58% of the pairs of different questions to a similarity of 0.90. `MaxSemanticQuestionChars` (512) stops this only for long messages.

## Decision

- `UseQuestionSelector(Func<string, Range?>)` is opt-in. It returns **where** the question is, not a string. The middleware then knows exactly which text is left over, so none can be lost without notice.
- The text before and after the question is hashed and joined to the request fingerprint. `ChatRuntime` does this, not the fingerprinter, so a custom fingerprinter cannot leave it out. The hash also covers where each part of the message starts, because the provider sees that and the joined text does not show it. A question that is itself split over parts also has its exact text in the hash, because matching ignores extra spaces. Source: `src/Semdis.Extensions.AI/Runtime/ChatRuntime.cs`.
- The hash is added whenever a selector is set, also when nothing surrounds the question. Entries from before hold whole prompts, and a selected question must not match them.
- It fails closed. `null` bypasses as `question_not_selected`; an exception or a range outside the text bypasses as `eligibility_error`. Another bypass rule that applies is reported first, except the length rule, which then measured the whole message, and the rules after it. `CaptureText` records no question when none was selected.
- The default stays: with no selector the whole text is the question. Fingerprints then do not change, so existing entries still match.

Not chosen: guessing the context from line breaks or length. A wrong guess either brings the wrong matches back or drops hits, and nobody would see why.

## Consequences

- An application that sends context in the user message is only safe in Serve mode with a selector. The documentation has to say so, because the default cannot detect it.
- A hit needs the same context, character for character. Each distinct context is a scope of its own.
- The length limits apply to the selected question, so a long prompt with a short question can now be matched by meaning.

## Related

- [Components: chat middleware](../components/chat-middleware/README.md#context-in-the-user-message-select-the-question)
- [ADR 0012](0012-serve-mode.md)
- [Decisions index](README.md)
