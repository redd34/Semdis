# Team 3 journal: first hour as a new user

Clean consumer projects under hackathon/play (own Directory.Build.props, own NUGET_PACKAGES). Published 0.1.0-preview.2 from nuget.org.
Behaviour was observed from consumer projects. For item 2, XML docs and then middleware source were read to confirm nothing exposes the question;
item 3 was observed before reading the embedder source.

1. README quickstart does not compile as written. ToyEmbedder is "in the sample (source)", but that one file also needs
   Constants/QuickstartConstants.cs (CS0234), and then `using Semdis.Quickstart;`, which the README's list of usings omits.
   With all three, the output matches the README.
2. Observe mode: the README says to read the matched pairs by hand. The observer gets the incoming question (CaptureText) and an
   entry GUID. Nothing gives the cached question that matched.
3. SemdisCache.Create(generator, threshold) with the OpenAI adapter or OllamaSharp throws "Set Embedding:Dimensions".
   That overload has nowhere to set it. README says "pass any IEmbeddingGenerator".
4. Default in-memory limits: none, and no TTL. Observe writes an entry per miss, so memory grows with traffic. Documented
   ("all unlimited"), so not submitted.
5. Misspelled settings (TimeToLiv, Limit, Chat:Mod) are ignored without a warning. Normal .NET configuration behaviour. Not submitted.
6. Unset temperature bypasses everything, silently in preview.2. main already warns (event 2017). Not submitted.
7. PostgreSQL store: worked first time (create, restart, hit). The README settings example has Defaults limits, which make a
   PostgreSQL cache fail at start; the error is clear and `"MaxEntries": null` unsets it. Not submitted.
8. Error messages for a missing threshold and an unknown generator key are clear.
9. GetOrCreateAsync throws when the store or embedder fails before the factory (unlike the chat middleware). Documented in XML docs.
   Not submitted.
10. Chat client with no metadata: bypass with a clear warning. Serve mode with a fake client worked (1 provider call of 3).
11. The README settings JSON next to the README DI code fails (GeneratorKey "small-model" is not registered). Clear error. Not submitted.
