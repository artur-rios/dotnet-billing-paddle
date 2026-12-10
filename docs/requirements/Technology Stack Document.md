# Technology Stack Document — ArturRios.Billing.Paddle

## 1. Purpose

This document is the **single source of truth for the technologies used to build
ArturRios.Billing.Paddle** — the runtime platform, language, libraries, cross-cutting concerns, and
testing tools, together with the version each is pinned to and the role it plays.

Every other document in this folder **references this document** for technical choices instead of
restating them, so that:

- The domain documents ([Vision](Vision%20Document.md),
  [System Requirements](System%20Requirements%20Document.md),
  [Use Case Specification](Use%20Case%20Specification%20Document.md)) stay focused on *what* the
  package does.
- The [Operations & Infrastructure Document](Operations%20%26%20Infrastructure%20Document.md) stays
  focused on the repository's structure and delivery.
- The [Testing Specification Document](Testing%20Specification%20Document.md) stays focused on *how*
  to test.
- Technology versions and roles are maintained in exactly **one** place.

> **Rule:** when a technology choice changes, it changes here first. Other documents link to this one
> rather than duplicating the detail.

Versions were taken on 2026-12-10 from `dotnet-jwt`, the house reference library, and from NuGet.
Renovate (`renovate.json`) keeps them current after that; a version it moves is changed here in the
same pull request. "Latest stable at implementation time" is a recorded policy: the version is pinned
when the foundation issue adds the package, and written here then.

---

## 2. Platform & Language

| Concern | Choice | Notes |
| --- | --- | --- |
| Runtime / framework | **.NET 10** | Targeted as `net10.0`, like every `ArturRios.*` library. |
| SDK | **.NET SDK 10.0.404** | The version of the CI image `mcr.microsoft.com/dotnet/sdk:10.0.404`. |
| Language | **C#, `LangVersion` `latest`** | Tracks the newest language version the SDK supports, as in `dotnet-jwt`. |
| Language features | Nullable reference types on; XML documentation file generated | Project-wide, so every public member is documented in the package. |

---

## 3. Libraries

### 3.1 First-party

| Package | Version | Used by | Role |
| --- | --- | --- | --- |
| **ArturRios.Billing** | `0.1.0` | The package | The contract: `IBillingProvider`, the neutral records and enums, `CheckoutRequestValidator`, `ReferenceProof`, `PrefixedSettings`, `PlanMap`, `CouponMap`, `SignatureComparison`, `WebhookHeaders` and `BillingErrorCodes`. |
| **ArturRios.Billing.Testing** | `0.1.0` | The test project only | The conformance kit the provider runs. |

### 3.2 Third-party

| Package | Version | Used by | Role |
| --- | --- | --- | --- |
| **Microsoft.Extensions.Http** | latest stable at implementation time, of the .NET 10 line | The package | `IHttpClientFactory` and the typed `HttpClient` of `PaddleClient`, with the factory's loggers removed. |
| **Microsoft.Extensions.DependencyInjection.Abstractions** | latest stable at implementation time, of the .NET 10 line | The package | `IServiceCollection`, for `AddPaddleBilling`. |
| **Microsoft.Extensions.Logging.Abstractions** | latest stable at implementation time, of the .NET 10 line | The package | `ILogger<T>`, for templated log lines. |
| **System.Text.Json** | in the .NET 10 shared framework | The package | Reading and writing Paddle's JSON. |
| **System.Security.Cryptography** | in the .NET 10 shared framework | The package | HMAC-SHA256 of the `Paddle-Signature` check. |

Paddle publishes no official .NET SDK (its official server SDKs are Node.js, Python, Go and PHP), so
the package keeps Heimdall's own typed client.

---

## 4. Data Storage

None. The package keeps no state.

---

## 5. Data Access

None. The package's only outward dependency is Paddle Billing's REST API, reached through
`PaddleClient`:

| Environment | Base address |
| --- | --- |
| Sandbox | `https://sandbox-api.paddle.com` |
| Production | `https://api.paddle.com` |

---

## 6. Cross-Cutting Technologies

| Concern | Technology | Version | How it is used |
| --- | --- | --- | --- |
| Result model | `BillingResult<T>` from ArturRios.Billing | `0.1.0` | Every operation answers Ok, Rejected or Unavailable; nothing throws for Paddle's answers. |
| Logging | Microsoft.Extensions.Logging.Abstractions | see §3.2 | Warnings with the method, a templated path, the status and Paddle's error code; never ids, keys, secrets or bodies. |
| Authentication to Paddle | Bearer API key | — | The `Authorization` header of every call. |
| Webhook authentication | HMAC-SHA256 from the .NET shared framework | see §3.2 | The `Paddle-Signature` check, compared in constant time through `SignatureComparison`. |
| Reference proof | `ReferenceProof` from ArturRios.Billing | `0.1.0` | Signs the reference into `custom_data` and verifies it in events. |
| Configuration | A `Func<string, string?>` reader under an app-chosen prefix, or a `PaddleOptions` object | — | Read once at registration; a wrong setting fails start-up. |

---

## 7. Testing Technologies

These are the technologies mandated for tests. **How** they are applied is defined in the
[Testing Specification Document](Testing%20Specification%20Document.md); this section is the
canonical list of the tools and versions.

| Concern | Technology | Version | How it is used |
| --- | --- | --- | --- |
| Test framework | xunit.v3.mtp-off | `4.0.3` | `[Fact]`, `[Theory]` and `[Trait("Category", …)]`. |
| Test runner | xunit.runner.visualstudio | `4.0.1` | Runs the suite under `dotnet test`. |
| Test SDK | Microsoft.NET.Test.Sdk | `18.12.0` | The `dotnet test` host. |
| Coverage | coverlet.collector | `10.1.1` | Collects coverage in `ci/coverage.sh`. |
| Coverage report | ReportGenerator (`dotnet-reportgenerator-globaltool`) | `5.6.0` | The HTML report the docs site serves. |
| Conformance | ArturRios.Billing.Testing | `0.1.0` | The contract tests, run against the stubbed Paddle API. |
| Test doubles | `PaddleStub`, ported from Heimdall, on a stub `HttpMessageHandler` | — | Answers Paddle's API in tests; no mocking library. |
| Webhook test host | Microsoft.AspNetCore.TestHost | latest stable at implementation time, of the .NET 10 line | The minimal ASP.NET Core host of the Functional end-to-end webhook test. |

---

## 8. Version Summary

| Category | Package / Tool | Version |
| --- | --- | --- |
| Platform | .NET (`net10.0`) | `10` |
| SDK | .NET SDK | `10.0.404` |
| Language | C# | `latest` |
| First-party | ArturRios.Billing | `0.1.0` |
| First-party | ArturRios.Billing.Testing | `0.1.0` |
| Third-party | Microsoft.Extensions.Http | latest stable at implementation time (.NET 10 line) |
| Third-party | Microsoft.Extensions.DependencyInjection.Abstractions | latest stable at implementation time (.NET 10 line) |
| Third-party | Microsoft.Extensions.Logging.Abstractions | latest stable at implementation time (.NET 10 line) |
| Shared framework | System.Text.Json | .NET 10 shared framework |
| Shared framework | System.Security.Cryptography | .NET 10 shared framework |
| Testing | xunit.v3.mtp-off | `4.0.3` |
| Testing | xunit.runner.visualstudio | `4.0.1` |
| Testing | Microsoft.NET.Test.Sdk | `18.12.0` |
| Testing | coverlet.collector | `10.1.1` |
| Testing | ReportGenerator | `5.6.0` |
| Testing | Microsoft.AspNetCore.TestHost | latest stable at implementation time (.NET 10 line) |
| CI image | `mcr.microsoft.com/dotnet/sdk` | `10.0.404` |
