# ADR 0008: Durable agents, Semdis lives in the agent's IChatClient, with no durable-entity store

**What this is:** the guidance for using Semdis inside durable or agent frameworks (long-running, replayed workflows): put it in the agent's `IChatClient` pipeline and do not build a separate durable store for it. Read it if you plan to use Semdis in an agent framework or are tempted to persist the cache in a workflow engine.

- **Status:** Accepted as guidance. It is recorded in the README ("Pipeline order" section) and in the code's behaviour; no commit message names it as a decision, so there is no separate date.

## Context

Durable and agent frameworks (orchestrations that are replayed from history, agent threads that keep a conversation) run model calls inside steps called activities or LLM-call steps. Orchestrator code is replayed, so anything non-deterministic or side-effecting in it is dangerous. A semantic cache is both: its answer depends on cache state and an embedding call. It is also tempting to store cache entries in the framework's own durable entity or state storage.

## Decision

- Semdis is a middleware inside the **agent's `IChatClient`**, added with `UseSemdis` in the `ChatClientBuilder` pipeline. It is **not** a workflow primitive.
- Keep it inside an activity or LLM-call step, never in replayed orchestrator code. (README, `Pipeline order`.)
- **No durable-entity store.** Semdis does not persist cache entries in a workflow engine's state. Cache entries are an optimisation, not workflow state, and losing them must never change a result.
- Per-request scope comes from `ISemdisChatScopeResolver`, which is called per request and "may read ambient state such as an HTTP context or an agent run context" (`src/Semdis.Extensions.AI/Interfaces/ISemdisChatScopeResolver.cs`). If it cannot resolve a scope, the request bypasses.
- **Agent threads bypass today.** A request that carries a `ConversationId` or message history (multi-turn) is bypassed by the built-in rules `conversation_id` and `multi_turn`. Tool-call requests also bypass (`tools`, `tool_mode`). Those bypass toggles can be changed, but see the warning in the code: disabling one logs a warning and the fingerprint then covers the previously bypassed data.
- Do not stack Semdis with `UseDistributedCache`.

## Consequences

- Replay stays deterministic: orchestrator code never touches the cache, and the cache never decides workflow state.
- Simple, single-turn agent steps benefit; typical multi-turn agent conversations do not, until the rules are revisited. This is a limitation, not a goal.
- Persistent or shared caching across processes is the job of the planned database providers behind `ISemdisStore`, not of a durable-entity feature.
- Observe mode ([ADR 0004](0004-observe-mode-default-calls-provider-once.md)) writes real entries, so use a dedicated cache name in agent workflows.

> **PLANNED - not built yet:** database store providers (see [ADR 0005](0005-cache-scope-partitions-and-sha256-fingerprint.md)) and richer serving policies. Serve mode itself now exists ([ADR 0012](0012-serve-mode.md)): a retried step that sends the same prompt is served from the cache. Nothing here is specific to any one agent framework; no framework adapter exists in the repository.

## Related

- [Components: chat middleware](../components/chat-middleware/README.md)
- [Code flow](../code-flow/README.md)
- [Decisions index](README.md)
