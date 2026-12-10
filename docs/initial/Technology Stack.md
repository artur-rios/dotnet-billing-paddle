# Technology Stack — ArturRios.Billing.Paddle

## Platform & Language

C# on .NET 10 (`net10.0`), matching `ArturRios.Billing` and the other `ArturRios.*` libraries.

## Application Type

A class library, shipped as one NuGet package, `ArturRios.Billing.Paddle`, which references
`ArturRios.Billing`. An app registers it with `AddPaddleBilling(...)` at start-up.

## Data Storage

None.

## Data Access

None. The package talks to Paddle's REST API through its own typed `HttpClient` (`PaddleClient`),
created by `IHttpClientFactory`, with the factory's default loggers removed. The base address is
`https://sandbox-api.paddle.com` in the sandbox and `https://api.paddle.com` in production.

## Authentication

- **To Paddle:** the API key, as a bearer token. A sandbox key starts `pdl_sdbx_`, a live one
  `pdl_live_`.
- **From Paddle:** webhooks are authenticated by the `Paddle-Signature` header, an HMAC-SHA256 under
  the webhook secret.
- **Reference proof:** the core's signing feature, keyed from the webhook secret.

## Testing

xUnit v3, `[Trait("Category", ...)]` and Given-When-Then names, as in `dotnet-jwt`. Heimdall's Paddle
tests are ported with the code, with their sample payloads (`PaddleEvents`) and stub HTTP server
(`PaddleStub`). The end-to-end webhook test runs against a minimal ASP.NET Core test host in the test
project. The `ArturRios.Billing.Testing` conformance kit runs against the stubbed Paddle API. No test
uses Paddle's real API or a live key.

## External Dependencies

- **Paddle Billing's REST API** — sandbox and production.
- **Paddle.js** — loaded by the app's own checkout page for the embedded style; not referenced by the
  package.
- **`ArturRios.Billing`** — the contract.
- **`ArturRios.Billing.Testing`** — test-only.
- The .NET extension libraries for dependency injection, `IHttpClientFactory` and logging, as Heimdall's
  project uses them.

## Deployment

Published to **nuget.org** from `0.1.0`, by the owner's version tag, through the yggdrasil catalog's
`publish.nuget` step. CI on Jenkins through `yggdrasil.yml`; adding the repository to the catalog is the
owner's step. A Hugo documentation site under `docs/`, as in `dotnet-jwt`. Home on Forgejo
(`git.techcraftsmen.net/artur-rios/dotnet-billing-paddle`), with a read-only GitHub mirror the owner
sets up.
