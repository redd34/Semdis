# ADR 0030: A tenant share is a cap, not a reservation

**What this is:** the decision that `Limits:MaxTenantShare` makes a busy tenant of the in-memory store evict its own entries, and what it does not promise. Read it before you change eviction, or before you rely on the option to protect a tenant.

- **Status:** Accepted. It is the tenant half of step 4 in [ADR 0007](0007-core-engine-frozen-until-redesign.md), agreed with the owner.

## Context

Eviction is one queue for the whole cache. A tenant that writes a lot pushes every other tenant's entries out ([issue 27](https://github.com/redd34/Semdis/issues/27)). The entries of a quiet tenant are the oldest, so they go first.

`IEvictionPolicy` is one instance for the whole store, and an application can replace it. It chooses a victim among all entries and cannot be asked for one of a given tenant.

## Decision

- **An opt-in limit**, `MaxTenantShare`, above 0 and at most 1. The entries of one `TenantId`, over all its scopes, may hold at most that share of `MaxEntries` and of `MaxBytes`, whichever are set. It is off by default, and then nothing changes.
- **The tenant goes first, then the cache.** A write that takes its tenant over the share evicts that tenant's own entries until it is within it. The eviction of the whole cache runs after it, with the same policy as before.
- **A cap, not a reservation.** With a share of 0.25, five busy tenants can still fill the cache, and then the eviction of the whole cache can take entries of a quiet tenant. To make sure that never happens, the share times the number of tenants must be at most 1.
- **In the eviction of the whole cache, a tenant counts for at most its share.** Between a write that takes a tenant over its share and the eviction that follows, the cache can be over its limit. If another writer saw that, it would evict the oldest entry of the cache, often one of a quiet tenant, for an excess that is about to go away. So the rule about the number of tenants also holds when many threads write at once.
- **Always CLOCK inside a tenant.** `IEvictionPolicy` does not change. Each tenant has its own small `ClockEvictionPolicy`, also when the application has replaced the policy of the cache.
- **An entry larger than the tenant's share of `MaxBytes` is rejected as too large**, like one larger than `MaxBytes`. Otherwise it would evict everything its tenant has, and then itself.
- **Settings that cannot work fail at startup:** a share out of range, a share without `MaxEntries` or `MaxBytes`, a share of `MaxEntries` that is less than one entry, or a store without `StoreCapabilities.SizeLimits`.

The accounting is in `TenantShares` and `TenantUsage` (`src/Semdis.InMemory/Eviction/`). `InMemoryStore` only tells them when an entry is added or unlinked, and its eviction loop runs for a tenant or for the cache. Tenant ids are unbounded, so a tenant's accounting goes away with its last entry.

Rejected:

- **Reserved capacity for each tenant.** The store does not know the tenants in advance, and room kept for a quiet one is room nobody uses.
- **A new method on `IEvictionPolicy`.** Every policy would have to keep its entries by tenant.
- **A limit for each scope.** A tenant with many scopes could still fill the cache.

## Numbers

Before is the engine without this change. Time is processor time, because other work shared the machine: an Apple M1 Pro, .NET 10, 384 dimensions, `MaxEntries` 8,000, and a share of 0.25 where it is on. The three variants ran in turn, each as a new process, 8 times (12 times with 4 threads). A cell is the median of those runs, and each run counts its fastest of 15 rounds (its median round with 4 threads). Tiered compilation was off.

| Operation | Before | Off | On |
|---|---|---|---|
| Exact hit | 110 ns | 111 ns | 110 ns |
| Semantic lookup, 1,000 entries | 80.0 µs | 80.0 µs | 78.9 µs |
| Write that replaces an entry | 1,056 ns | 1,056 ns | 1,155 ns |
| New entry in a full cache, 8 tenants | 1,605 ns | 1,558 ns | 1,929 ns |
| New entry, one tenant over its share | 1,656 ns | 1,641 ns | 1,432 ns |
| New entry, 8 tenants, 4 threads | 6,188 ns | 6,334 ns | 7,403 ns |

Off is the same as before, within the noise. With 4 threads the noise is large: the runs of one variant differ by a third or more. On, a write costs about 9 to 20% more and allocates 16 to 26 bytes more. A tenant over its share looks faster only because the cache then holds 2,000 entries instead of 8,000. Lookups allocate nothing in all three.

## Consequences

- Several writers at once can take a tenant over its share, and the cache over its limits, for a moment. That does not evict entries of other tenants. Exact limits under concurrency are still open in ADR 0007.
- A tenant alone in the cache cannot use more than its share, so part of the cache stays empty.
- An entry is in the queue of the cache and in the queue of its tenant, and both use its one hit flag. An entry that one queue has passed over needs a new hit to be passed over by the other.
- The size estimate does not count the accounting: a few hundred bytes for each tenant with entries, and a queue slot for each entry.
- A store of your own that reports `SizeLimits` gets the value in `StoreSettings.MaxTenantShare` and has to apply it.

## Related

- [Cache engine: the share of a tenant](../components/cache-engine/README.md#the-share-of-a-tenant)
- [Configuration: limits](../components/configuration/README.md#semdislimitsoptions-limits)
- [ADR 0007: the engine changes in small, measured steps](0007-core-engine-frozen-until-redesign.md)
- [Decisions index](README.md)
