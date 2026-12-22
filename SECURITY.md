# Security policy

## Supported versions

Semdis is in preview. Only the latest 0.1.x preview gets security fixes.

| Version | Supported |
|---|---|
| Latest `0.1.0-preview.N` | Yes |
| Anything older | No, please upgrade |

## Reporting a vulnerability

Please report it privately. Do not open a public issue.

1. Go to the repository's **Security** tab on GitHub.
2. Choose **Report a vulnerability** (GitHub private security advisories): https://github.com/redd34/Semdis/security/advisories/new
3. Describe the problem.

Please include:

- the package and version,
- what you did and what happened (a minimal repro helps a lot),
- what an attacker could gain, for example answers served to the wrong tenant.

## What to expect

This is a small open-source project, so these are best-effort goals and not promises: an acknowledgement within about a week, and a fix or a clear plan after we confirm the problem. We will credit you in the advisory if you want that.

## Scope notes

The most serious class of bug for a cache like this is data leaking between scopes (one user receiving another user's answer). Read [privacy and data isolation](docs/guides/privacy-and-isolation.md) to see what Semdis guarantees and what is your job as the caller.

The [dashboard](docs/components/dashboard/README.md#who-may-see-it) (`Semdis.Dashboard`) answers only in Development and only requests from the same machine, unless you change that. A way around those defaults, or a question, answer, tenant or scope showing up on the page or in its feed, is a vulnerability: please report it. A dashboard opened with `AllowOutsideDevelopment` or `AllowRemoteRequests` and no `RequireAuthorization()` is a setup problem in the app.
