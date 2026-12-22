# ADR 0017: The dashboard is local, read-only and for Development by default

**What this is:** the decision about who can open the Semdis dashboard when nobody configured anything, and what it may show. Read it before you loosen a default, add an endpoint, or put more data in the feed.

- **Status:** Accepted.

## Context

`Semdis.Dashboard` adds a page to an app that may later be deployed. The person who adds it is debugging and does not think about access. If the page is open by accident, it tells a stranger which caches an app has, how busy it is and which errors it meets.

Checking that a request comes from this machine is not enough. A website can point its own host name at `127.0.0.1` (DNS rebinding) and read a local page through the visitor's browser. The connection is then local, but the host name is not.

The app's own settings can also open the feed by accident. A CORS policy that allows every origin lets any website read it. An output cache ignores the `no-store` header, so it could replay a local answer to another machine without asking the dashboard.

## Decision

- **Development only.** In any other environment `MapSemdisDashboard()` maps nothing and logs one warning. `AllowOutsideDevelopment` changes that.
- **This machine, under a local name.** The connection must come from a loopback address, and the host must be `localhost`, `*.localhost` or a loopback IP address. A connection without an address, such as a Unix socket, is refused. `AllowRemoteRequests` turns these two checks off.
- **Never for another website.** The feed refuses a request whose `Origin` is not its own, or whose `Sec-Fetch-Site` is neither `same-origin` nor `none`. This holds even with `AllowRemoteRequests`. The handler checks it, because an endpoint with CORS metadata throws in an app that has no `UseCors()`. The page itself is not checked this way, so a link to it from another site works. It also works behind a proxy that changes the scheme or host, because its own `GET` requests carry no `Origin`.
- **No output cache.** Both endpoints opt out of it, so every request goes through the access check.
- **A refused request gets an empty 404**, so it does not show that a dashboard exists.
- **Two separate options.** Running outside Development and answering other machines are different risks. One switch for both would open more than the person asked for.
- **Authorization stays with the app.** `MapSemdisDashboard()` returns an endpoint convention builder, so `RequireAuthorization()` works as it does everywhere else. The dashboard has no login of its own.
- **Read-only.** There are two `GET` endpoints and no way to clear or change anything.
- **Metrics only.** The feed holds what is on the `Semdis` meter, plus versions and process memory. No question, answer, tenant, scope or machine name.
- **Locked-down responses.** Nothing is loaded from the internet. The content security policy allows only the page's own script and styles, by hash, and responses are neither stored nor framed.

## Consequences

- Adding two lines is safe on a developer's machine, and a forgotten call does nothing in production.
- **A reverse proxy on the same machine defeats the local checks**: every visitor looks local. The warning stands next to both options in [the dashboard page](../components/dashboard/README.md#who-may-see-it), and the log message names `RequireAuthorization()`. The package does not enforce it.
- An app in a container, or opened under a custom host name, gets a 404 until `AllowRemoteRequests` is set.
- A feature that shows entries or removes them would need a new decision, because these defaults assume there is nothing private to read and nothing to change.

## Related

- [Dashboard](../components/dashboard/README.md)
- [Privacy and data isolation](../guides/privacy-and-isolation.md)
- [ADR 0016: cache metrics as an opt-in store decorator](0016-cache-metrics-as-an-opt-in-store-decorator.md)
- [Decisions index](README.md)
