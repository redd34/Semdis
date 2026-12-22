# Defect: Semantic Kernel calls that carry a Kernel never reach the cache

`./run.sh` sends each request twice, unchanged, in Serve mode. Design page: `design.html`.

## Problem
`kernel.InvokePromptAsync`, `GetChatMessageContentAsync(..., kernel)` and a single-turn `ChatCompletionAgent` all pass
`Microsoft.Extensions.AI.KernelChatOptions`, a `ChatOptions` subclass with `Kernel`, `ExecutionSettings` and `ChatMessageContent`.
Semdis treats any property it does not know as unsafe (`src/Semdis.Extensions.AI/Eligibility/Rules/BuiltInChatBypassRules.cs`, `UnknownOptions`)
and bypasses as `unknown_options`. Hit rate is 0%. No warning is logged (only `provider_unknown` has one, `Runtime/ChatRuntime.cs:187-196`),
so only the `semdis.bypass.reason` metric tag or an observer shows it.

The safety rule is right in general. The gap is that nothing narrow can tell Semdis about a known subclass:
`SemdisChatBypassToggles` has no switch for it, and `IChatProviderAdapter` can trust additional properties and raw factories, not options properties.

## Who it affects
Anyone adding `UseSemdis` to a Semantic Kernel app that uses prompt functions or agents. ADR 0008 says to put Semdis in the agent's
`IChatClient` and that "simple, single-turn agent steps benefit" (`docs/decisions/0008-durable-agents-semdis-in-the-agent-chat-client.md`). With SK agents they do not.

## Controls
The same cache serves the second call for a plain `IChatClient` request and for SK `GetChatMessageContentAsync` without a kernel.
Microsoft Agent Framework `ChatClientAgent` with `Temperature = 0` was also checked by hand and hits (it passes plain `ChatOptions`).

## Workaround today
`ReplaceEligibilityPolicy` (documented "Advanced and unsafe") with a custom `IChatOptionsPropertyCatalog`; shown in `Program.cs`.
It works, but replaces custom rules and adapters added through the builder unless they are passed again.

## Proposal
1. Add a default member to `IChatProviderAdapter`, so no existing adapter breaks:
   `bool TrustsOptionsProperty(ChatOptions options, string propertyName) => false;` and have `UnknownOptions` ask the adapters.
2. Ship a Semantic Kernel adapter that trusts `Kernel`, `ExecutionSettings` and `ChatMessageContent`, and writes the execution settings into the fingerprint.
3. Log one warning for `unknown_options` naming the options type.

```csharp
builder.Services.AddChatClient(inner).UseSemdis("faq", c => c.AddProviderAdapter(new SemanticKernelChatAdapter()));
```

Smallest first step: step 3 plus one paragraph in the chat middleware guide.

## Risks
Trusting `ExecutionSettings` without fingerprinting it could mix answers from different settings. `ChatMessageContent` must bypass when set.

## Not tested
Streaming SK calls, a real OpenAI connector, function calling (tools bypass anyway), other SK versions than 1.83.0.
SK's `AddOpenAIChatCompletion` is not an `IChatClient`, so it is out of scope here.
