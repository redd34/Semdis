# ADR 0009: A request with no temperature bypasses by default

**What this is:** an open question recorded so it is not lost: the default policy for chat requests that do not set a temperature. Read it if cache hit rates look low in Observe mode, or if you are about to change the default.

- **Status:** **Proposed / open.** The current behaviour is implemented; whether it should stay the default has not been decided by the owner. Do not change it without a decision.

## Context

A semantic cache is only safe for requests whose answers are stable. Randomness is controlled by temperature. The middleware has a maximum eligible temperature (`MaxTemperature`, default 0.2). When a caller sets no temperature, the provider chooses its own default, which is often 1.0 and varies by provider and model. Semdis cannot see it.

Many real applications never set a temperature, so this single rule can decide whether the cache sees most of the traffic.

## Decision (current behaviour)

- `SemdisChatOptions.UnsetTemperature` is an `UnsetTemperaturePolicy`: `Bypass = 0` or `Allow = 1`. The default is `Bypass` (`ChatConstants.Defaults.Options.UnsetTemperature`).
- With `Bypass`, a request whose `ChatOptions.Temperature` is null is not eligible. The bypass reason is `temperature_unset`. This is rule 12 of 15 in the built-in order (`src/Semdis.Extensions.AI/Eligibility/Rules/BuiltInChatBypassRules.cs`).
- With `Allow`, the request is eligible; the fingerprint still separates "unset" from explicit values, so an unset request never shares an entry with a request that sets a temperature.
- It is a policy option, not one of the on/off bypass toggles. It can be set in configuration (`Semdis:Caches:<name>:Chat:UnsetTemperature`) and tests cover both values (`OptionsValidationTests`, `BypassZeroWorkTests`, `DependencyInjectionTests`).
- The doc comment on `Bypass` gives the reason: "the provider default (often 1.0) is not known to be deterministic enough".

## Options still open

| Option | For | Against |
|---|---|---|
| Keep `Bypass` as default | Safe: never caches an answer whose randomness is unknown. | Low hit rate for apps that never set temperature. Users must discover the setting. |
| Default to `Allow` | Higher hit rate with no code change. | Cached answers may come from high-randomness generations; behaviour differs by provider. |
| Keep `Bypass`, but report "would have been eligible if allowed" in Observe mode | Evidence first; fits [ADR 0004](0004-observe-mode-default-calls-provider-once.md). | Needs new telemetry. Not designed. |

No option has been chosen.

## Consequences

- Until decided, applications that want the cache for unset-temperature traffic must set `UnsetTemperature = Allow` or set a temperature (at or below `MaxTemperature`) on their requests.
- Changing the default later is a behaviour change visible in metrics (`semdis.bypass.reason`) and must be called out in release notes once packages ship.

## Related

- [Components: chat middleware](../components/chat-middleware/README.md)
- [Components: configuration](../components/configuration/README.md)
- [ADR 0004](0004-observe-mode-default-calls-provider-once.md)
- [Decisions index](README.md)
