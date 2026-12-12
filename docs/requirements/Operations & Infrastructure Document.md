# Operations & Infrastructure Document — ArturRios.Billing.Paddle

## 1. Introduction

### 1.1 Purpose

This document captures **cross-cutting platform concerns** for **ArturRios.Billing.Paddle** that fall
outside the billing domain modeled in the [Vision Document](Vision%20Document.md),
[System Requirements Document](System%20Requirements%20Document.md), and
[Use Case Specification Document](Use%20Case%20Specification%20Document.md).

These are capabilities of the *repository and its delivery* rather than the domain, so they are
documented here to keep the domain documents focused while still tracking the work formally. The
specific technologies and versions are defined once in the
[Technology Stack Document](Technology%20Stack%20Document.md) and referenced from here rather than
duplicated.

### 1.2 Scope

- The technical foundation: solution and repository layout, project references, the test project.
- Configuration: the settings an app supplies.
- Logging: what the package logs and what it never logs.
- Environments: Paddle's sandbox and production, and CI.
- Build and delivery: CI checks, packing, publishing to nuget.org, and the documentation site.

The package is a library: it exposes no endpoint, so it has no health checks of its own.

---

## 2. Technical Foundation

### 2.1 Overview

The repository holds one packable class library, `ArturRios.Billing.Paddle`, which references
`ArturRios.Billing`, and one test project, which references the library and the conformance kit
`ArturRios.Billing.Testing`. Its layout, CI scripts and release flow copy `dotnet-jwt`'s, the house
reference library, so every `ArturRios.*` library is built, tested and released the same way.

### 2.2 Solution Architecture

```mermaid
graph TD
    subgraph Package
        PKG[ArturRios.Billing.Paddle<br/>provider, client, options, reader]
    end
    subgraph Tests
        TST[ArturRios.Billing.Paddle.Tests<br/>unit, functional, conformance]
    end
    subgraph Dependencies
        CORE[ArturRios.Billing<br/>contract and helpers]
        KIT[ArturRios.Billing.Testing<br/>conformance kit]
        EXT[.NET extensions<br/>DI, HttpClientFactory, logging]
    end

    PKG --> CORE
    PKG --> EXT
    TST --> PKG
    TST --> KIT
    KIT --> CORE
```

### 2.3 Repository Layout

```
dotnet-billing-paddle/
├── src/
│   ├── ArturRios.Billing.Paddle.sln
│   └── ArturRios.Billing.Paddle.csproj
├── tests/
│   └── ArturRios.Billing.Paddle.Tests.csproj
├── ci/
│   ├── test.sh
│   ├── coverage.sh
│   ├── pack.sh
│   └── branch-policy.sh
├── docs/
│   ├── initial/            the brainstorm and the initial documents
│   ├── requirements/       these documents
│   ├── content/            the Hugo documentation site
│   └── hugo.toml
├── yggdrasil.yml
├── Dockerfile              the documentation site's image
├── README.md
├── CHANGELOG.md
├── CONTRIBUTING.md
├── LICENSE
├── .editorconfig
└── renovate.json
```

### 2.4 Platform Requirements

| ID | Requirement |
| --- | --- |
| IR-01 | The repository shall follow the layout of §2.3, copied from `dotnet-jwt`. |
| IR-02 | The solution shall build one packable library with `PackageId` `ArturRios.Billing.Paddle`, targeting the platform of the Technology Stack Document, referencing `ArturRios.Billing`. |
| IR-03 | The library shall generate its XML documentation file and ship it in the package. |
| IR-04 | The test project shall reference the library and `ArturRios.Billing.Testing`, and nothing in the library shall reference the kit. |
| IR-05 | Every test shall carry a `Category` trait of `Unit` or `Functional`. |
| IR-06 | `ci/test.sh` shall restore, check formatting with `dotnet format --verify-no-changes`, build in Release, and fail on a test with no `Category` trait. The `coverage` check runs it first; it runs no test itself. |
| IR-07 | `ci/coverage.sh` shall run every test once with coverage, fail when any test is skipped, and produce the HTML coverage report. |
| IR-08 | `yggdrasil.yml` shall declare the `coverage` check alone, which runs `ci/test.sh` before the tests (there is no separate `test` check, as in `dotnet-jwt`), the branch policy that checks a `release/x.y.z` version against the package's `<Version>`, the documentation site's deploy with the coverage report as input, and `publish.nuget` through `ci/pack.sh`. |
| IR-09 | `ci/pack.sh` shall pack the library with the version of the owner's tag, and fail when they differ. |
| IR-10 | The repository shall carry `CHANGELOG.md` (Keep a Changelog), `CONTRIBUTING.md`, `LICENSE` (Artur Rios Attribution License), `.editorconfig` and `renovate.json`, as `dotnet-jwt` does. |
| IR-11 | The Hugo documentation site under `docs/` shall build with the repository's own Dart Sass, and serve the coverage report at `/coverage-report/`. |
| IR-12 | `README.md` shall cover: Paddle's sandbox and live accounts; the API key and its prefixes; the notification destination, its secret and the events to subscribe to (`subscription.*`, `transaction.completed`); the default payment link Paddle requires; the price map and coupon map formats; what the app's checkout page must do (load Paddle.js and open the transaction from `_ptxn`); the Content-Security-Policy that page needs; and that Paddle's production domain review was still pending on 2026-12-10, so only the sandbox has been exercised. |
| IR-13 | The repository shall hold no secret, and no test shall use a live Paddle key or call Paddle's real API. |

---

## 3. Configuration

The package reads its settings once, at registration, through the `read` function the app passes and
the app's prefix; or the app passes a `PaddleOptions` object instead. Where the values come from —
environment variables, a configuration file, a secret store — is the app's choice.

| Setting | Required | Secret | Purpose |
| --- | --- | --- | --- |
| `{PREFIX}_PADDLE_ENVIRONMENT` | yes | no | `sandbox` or `production`. |
| `{PREFIX}_PADDLE_API_KEY` | yes | **yes** | Paddle API key; `pdl_sdbx_…` or `pdl_live_…`, matching the environment. |
| `{PREFIX}_PADDLE_WEBHOOK_SECRET` | yes | **yes** | The notification destination's secret; also keys the reference proof. |
| `{PREFIX}_PADDLE_PRICE_IDS` | yes | no | The price map: `plan:monthlyPriceId:yearlyPriceId` and `product:priceId` entries, comma-separated. |
| `{PREFIX}_PADDLE_CHECKOUT_URL` | yes | no | The app's checkout page, which opens Paddle.js. |
| `{PREFIX}_PADDLE_COUPON_IDS` | no | no | The coupon map: `code:discountId` entries, comma-separated. |

Heimdall keeps its names by passing the prefix `HEIMDALL`. A missing or wrong setting fails
registration, naming the setting and never its value.

---

## 4. Logging & Monitoring

The package logs through `ILogger<T>`, into whatever the app configures. It logs only failures, as
warnings.

| Concern | Approach |
| --- | --- |
| Format | Structured message templates: method, path template, HTTP status, Paddle's error code, or an unmapped status. |
| Destination | The app's logging configuration. |
| Factory logging | `IHttpClientFactory`'s default loggers are removed: they write whole URLs, with customer and subscription ids. |
| Never logged | The API key, the webhook secret, request and response bodies, references, proofs, and any path with its ids. |

---

## 5. Environments

| Environment | Purpose | Differences |
| --- | --- | --- |
| Local and CI tests | Development and the checks | Paddle is `PaddleStub`; no network, no key. |
| Paddle sandbox | Manual tests by an app | Base address `sandbox-api.paddle.com`; `pdl_sdbx_` keys; sandbox prices and secret. |
| Paddle production | Live sales by an app | Base address `api.paddle.com`; `pdl_live_` keys; needs Paddle's approval of the app's domain. |
| CI (Jenkins) | The pull request and release checks | The image of the Technology Stack Document, run through `yggdrasil.yml`. |

---

## 6. Build & Delivery

- **Pull requests** into `develop` and `main` run the `coverage` check (format, build, test
  categories, then every test with coverage) and the branch policy on Jenkins, which posts them to Forgejo as commit statuses. All must be green before a human
  merges.
- **Releases** follow `CONTRIBUTING.md`: a CHANGELOG pull request into `develop`, then
  `release/x.y.z` into `main`; the owner's annotated tag on the merge commit runs `publish.nuget`,
  which packs with `ci/pack.sh` and pushes to nuget.org. The first release is `0.1.0`. A release is
  confirmed when its version is listed at
  `https://api.nuget.org/v3-flatcontainer/arturrios.billing.paddle/index.json`.
- **Documentation**: the Hugo site and its coverage report deploy through the yggdrasil catalog.
- Adding the repository to the yggdrasil catalog, and setting up its GitHub mirror, are the owner's
  steps.

---

## 7. Traceability

| Platform capability | Requirements |
| --- | --- |
| Technical foundation | IR-01 through IR-05 |
| Continuous integration | IR-06 through IR-08 |
| Packing and release | IR-09 through IR-10 |
| Documentation | IR-11 through IR-12 |
| Secrets and test safety | IR-13 |
