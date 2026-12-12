# ArturRios.Billing.Paddle

`ArturRios.Billing.Paddle` implements `ArturRios.Billing`'s `IBillingProvider` with **Paddle
Billing**. Paddle is a merchant of record: it sells to the customer, charges and pays out sales tax
and VAT, and issues the invoice, so the app's owner doesn't have to register for tax in every
country.

It is an extraction: a working, tested implementation exists in Heimdall (`heimdall-api`, branch
`develop`, commit `fe19831e`). The job is to move it out, take Heimdall's names out of it, keep its
behaviour, and then extend it to the full contract of `ArturRios.Billing`'s first version.

> **Status:** specification complete, implementation not started. There is no code yet: this
> repository holds the specification, and `ArturRios.Billing.Paddle` is not on nuget.org until its
> first release, `0.1.0`.

## What it does

- Implements every operation of `IBillingProvider` over Paddle's REST API: checkouts (as Paddle
  transactions), plan and quantity changes, cancellation, subscription reads, the customer portal,
  prices, and webhooks.
- Sells subscriptions and one-off purchases, with trials, quantities and coupons, and cancels a
  subscription at once or at the end of its period.
- Gives a first-time customer's email to Paddle by finding or creating the Paddle customer. Paddle
  takes no idempotency key, so every call is kept harmless to repeat instead.
- Offers the **embedded** checkout style — Paddle.js opened on the app's own checkout page, as
  Heimdall does today. Paddle serves no checkout page of its own: a transaction's checkout link is
  the seller's own page, so a request for the hosted style is Rejected.
- Verifies the `Paddle-Signature` header and maps every documented Paddle status to the neutral
  states.
- Sends the app's reference with its proof in the transaction's custom data, and reports the
  reference only when the proof verifies, through the core's signing feature.
- Reads its settings under a prefix the app chooses, and fails start-up on a missing or wrong one.
- Never logs ids, secrets or bodies.
- Will document, here once the code exists: Paddle's sandbox and live accounts, the API key, the
  webhook destination and secret, the price-id map, the webhook events to subscribe to, what the
  app's checkout page must do (load Paddle.js and open the transaction), the default payment link
  Paddle requires, and the Content-Security-Policy that page needs.

## What it doesn't do

- Store customer accounts, subscriptions or processed events, run a billing pass, or apply grace
  periods: those stay in each app.
- Provide the UI. Heimdall's Flutter checkout (`heimdall-ui`, `lib/features/checkout/paddle/`) stays
  in the app or a future Dart package; the README only describes what the checkout page needs.
- Move Heimdall onto the package. That is Heimdall's own work, in its own session.

## Family

`ArturRios.Billing` is one package of the family below, on Forgejo:

| Repository | Package | Role |
|---|---|---|
| [`dotnet-billing`](https://git.techcraftsmen.net/artur-rios/dotnet-billing) | `ArturRios.Billing` | The provider contract: interface, neutral types, null provider and shared helpers |
| [`dotnet-billing`](https://git.techcraftsmen.net/artur-rios/dotnet-billing) | `ArturRios.Billing.Gateway` | The payment-gateway contract a billing engine (Moneta) uses to move money |
| [`dotnet-billing-testing`](https://git.techcraftsmen.net/artur-rios/dotnet-billing-testing) | `ArturRios.Billing.Testing` | The conformance kit every provider's and gateway's tests run, and the fake gateway |
| [`dotnet-billing-paddle`](https://git.techcraftsmen.net/artur-rios/dotnet-billing-paddle) | `ArturRios.Billing.Paddle` | Paddle Billing, merchant of record; extracted from Heimdall |
| [`dotnet-billing-polar`](https://git.techcraftsmen.net/artur-rios/dotnet-billing-polar) | `ArturRios.Billing.Polar` | Polar, merchant of record |
| [`dotnet-billing-stripe`](https://git.techcraftsmen.net/artur-rios/dotnet-billing-stripe) | `ArturRios.Billing.Stripe` | Stripe Billing, as the seller or with Managed Payments |
| [`dotnet-billing-stripe`](https://git.techcraftsmen.net/artur-rios/dotnet-billing-stripe) | `ArturRios.Billing.Stripe.Gateway` | Stripe behind the payment-gateway contract |
| [`dotnet-billing-moneta`](https://git.techcraftsmen.net/artur-rios/dotnet-billing-moneta) | `ArturRios.Billing.Moneta` | Moneta, the owner's billing engine, behind the provider contract |

They are built in this order (decided on 2026-12-12, see the
[Stripe-first billing design](https://git.techcraftsmen.net/artur-rios/moneta-docs/src/branch/develop/docs/superpowers/specs/2026-12-12-stripe-first-billing-design.md)):

1. `dotnet-billing`'s two packages;
2. the conformance kit;
3. the Stripe gateway package;
4. Moneta, which charges through it;
5. `ArturRios.Billing.Moneta`;
6. Heimdall, which moves onto `ArturRios.Billing` and `ArturRios.Billing.Moneta`.

The Paddle, Polar and Stripe Billing provider packages come after; this one, extracted from Heimdall,
sets their pattern.

## Specifications

The package is specified before it is built. Start with the `initial/` documents for context, then
the `requirements/` documents for the normative detail.

| Document | What's in it |
|---|---|
| [Brainstorm](docs/initial/Brainstorm.md) | The original free-form notes this package grew from. |
| [Project Overview](docs/initial/Project%20Overview.md) | What the package is, who it's for, and how success is measured. |
| [Technology Stack](docs/initial/Technology%20Stack.md) | The informal stack decisions. |
| [Workflow](docs/initial/Workflow.md) | How one use case is delivered, step by step. |
| [Business Rules](docs/initial/Business%20Rules.md) | Domain entities, relationships, and the `BR-xx` rules. |
| [Vision Document](docs/requirements/Vision%20Document.md) | Stakeholders, positioning, and the `F-xx` features. |
| [System Requirements Document](docs/requirements/System%20Requirements%20Document.md) | The `FR-<AREA>-xx` and `NFR-xx` requirements, the public API, and traceability. |
| [Use Case Specification Document](docs/requirements/Use%20Case%20Specification%20Document.md) | The `UC-xx` use cases, their flows, and their `AF-xx` alternatives. |
| [Development Workflow Document](docs/requirements/Development%20Workflow%20Document.md) | The normative branch pattern, issue lifecycle, and Definition of Done. |
| [Testing Specification Document](docs/requirements/Testing%20Specification%20Document.md) | How tests are written, named, and run. |
| [Technology Stack Document](docs/requirements/Technology%20Stack%20Document.md) | The single source of truth for every technology and version. |
| [Operations & Infrastructure Document](docs/requirements/Operations%20%26%20Infrastructure%20Document.md) | Layout, configuration, logging, CI, and the `IR-xx` platform requirements. |

## Installation

Prerequisites: the .NET SDK listed in the [Technology Stack
Document](docs/requirements/Technology%20Stack%20Document.md).

Once `0.1.0` is published, add the package from nuget.org:

```bash
dotnet add package ArturRios.Billing.Paddle
```

Register it at start-up with the app's own settings prefix. With the prefix `MYAPP`, the settings
are read as `MYAPP_PADDLE_*`:

```csharp
services.AddPaddleBilling(Environment.GetEnvironmentVariable, "MYAPP");
```

| Setting | Meaning |
|---|---|
| `{PREFIX}_PADDLE_ENVIRONMENT` | `sandbox` or `production`. |
| `{PREFIX}_PADDLE_API_KEY` | The API key; its prefix must match the environment. |
| `{PREFIX}_PADDLE_WEBHOOK_SECRET` | The notification destination's secret. |
| `{PREFIX}_PADDLE_PRICE_IDS` | The plan map: each plan code and cycle, and each one-off product, to its Paddle price id. |
| `{PREFIX}_PADDLE_CHECKOUT_URL` | The app's own checkout page, which opens Paddle.js. |
| `{PREFIX}_PADDLE_COUPON_IDS` | Optional: the coupon map, from the app's coupon codes to Paddle discount ids. |

Paddle has no checkout page of its own: the checkout opens on the app's page with Paddle.js, so this
package supports the embedded style only. The [System Requirements
Document](docs/requirements/System%20Requirements%20Document.md) gives every setting's format and
the overload that takes a ready options object.

## Testing

To work on the package itself, clone it from Forgejo:

```bash
git clone https://git.techcraftsmen.net/artur-rios/dotnet-billing-paddle.git
cd dotnet-billing-paddle
```

`dotnet test src/ArturRios.Billing.Paddle.sln` runs the suite described in the [Testing
Specification Document](docs/requirements/Testing%20Specification%20Document.md):

```bash
dotnet test src/ArturRios.Billing.Paddle.sln
```

Every test carries a `Category` trait, so each kind can be run on its own:

| Kind | Command |
|---|---|
| Unit | `dotnet test src/ArturRios.Billing.Paddle.sln --filter "Category=Unit"` |
| Functional | `dotnet test src/ArturRios.Billing.Paddle.sln --filter "Category=Functional"` |

The suite covers unit and functional tests: the functional test runs the end-to-end webhook path on
a minimal ASP.NET Core test host, and the conformance kit runs against the stubbed Paddle API. Every
use case is expected to ship with its tests before its pull request is opened.

## Roadmap

| Milestone | Delivers | Depends on | Issues | Status |
|---|---|---|---|---|
| [M-01 — Foundation](https://git.techcraftsmen.net/artur-rios/dotnet-billing-paddle/milestone/109) | The repository, solution, test project wired to the conformance kit, CI scripts, `yggdrasil.yml` and documentation site. | — | 1 | 0 / 1 closed |
| [M-02 — Registration and checkouts](https://git.techcraftsmen.net/artur-rios/dotnet-billing-paddle/milestone/110) | An app can register the provider and sell through a checkout: start one, read its state, and cancel it. | M-01 | 4 | 0 / 4 closed |
| [M-03 — Webhooks](https://git.techcraftsmen.net/artur-rios/dotnet-billing-paddle/milestone/111) | The provider reads its signed webhooks into neutral subscription and purchase events. | M-01, M-02 | 1 | 0 / 1 closed |
| [M-04 — Subscription management](https://git.techcraftsmen.net/artur-rios/dotnet-billing-paddle/milestone/112) | An app can change a subscription's plan or quantity, cancel it, and ask whether the provider canceled it. | M-01, M-02 | 4 | 0 / 4 closed |
| [M-05 — Portal and prices](https://git.techcraftsmen.net/artur-rios/dotnet-billing-paddle/milestone/113) | An app can open the customer portal and read the prices of its plans and products. | M-01, M-02 | 2 | 0 / 2 closed |

The counts are as of when the milestones were created. The milestone pages on Forgejo are the live
view.

## Backlog

### M-01 — Foundation

| Issue | Work | Spec | Status |
|---|---|---|---|
| [#1](https://git.techcraftsmen.net/artur-rios/dotnet-billing-paddle/issues/1) | Project scaffold and initial infrastructure | [Operations & Infrastructure](docs/requirements/Operations%20%26%20Infrastructure%20Document.md) | open |

### M-02 — Registration and checkouts

| Issue | Work | Spec | Status |
|---|---|---|---|
| [#2](https://git.techcraftsmen.net/artur-rios/dotnet-billing-paddle/issues/2) | UC-01 — Register the provider | [Use Case Specification](docs/requirements/Use%20Case%20Specification%20Document.md) | open |
| [#3](https://git.techcraftsmen.net/artur-rios/dotnet-billing-paddle/issues/3) | UC-02 — Start a checkout | [Use Case Specification](docs/requirements/Use%20Case%20Specification%20Document.md) | open |
| [#4](https://git.techcraftsmen.net/artur-rios/dotnet-billing-paddle/issues/4) | UC-03 — Read a checkout's state | [Use Case Specification](docs/requirements/Use%20Case%20Specification%20Document.md) | open |
| [#5](https://git.techcraftsmen.net/artur-rios/dotnet-billing-paddle/issues/5) | UC-04 — Cancel a checkout | [Use Case Specification](docs/requirements/Use%20Case%20Specification%20Document.md) | open |

### M-03 — Webhooks

| Issue | Work | Spec | Status |
|---|---|---|---|
| [#6](https://git.techcraftsmen.net/artur-rios/dotnet-billing-paddle/issues/6) | UC-11 — Read a webhook | [Use Case Specification](docs/requirements/Use%20Case%20Specification%20Document.md) | open |

### M-04 — Subscription management

| Issue | Work | Spec | Status |
|---|---|---|---|
| [#7](https://git.techcraftsmen.net/artur-rios/dotnet-billing-paddle/issues/7) | UC-05 — Change a subscription's plan | [Use Case Specification](docs/requirements/Use%20Case%20Specification%20Document.md) | open |
| [#8](https://git.techcraftsmen.net/artur-rios/dotnet-billing-paddle/issues/8) | UC-06 — Change a subscription's quantity | [Use Case Specification](docs/requirements/Use%20Case%20Specification%20Document.md) | open |
| [#9](https://git.techcraftsmen.net/artur-rios/dotnet-billing-paddle/issues/9) | UC-07 — Cancel a subscription | [Use Case Specification](docs/requirements/Use%20Case%20Specification%20Document.md) | open |
| [#10](https://git.techcraftsmen.net/artur-rios/dotnet-billing-paddle/issues/10) | UC-08 — Read whether a subscription is canceled | [Use Case Specification](docs/requirements/Use%20Case%20Specification%20Document.md) | open |

### M-05 — Portal and prices

| Issue | Work | Spec | Status |
|---|---|---|---|
| [#11](https://git.techcraftsmen.net/artur-rios/dotnet-billing-paddle/issues/11) | UC-09 — Open the customer portal | [Use Case Specification](docs/requirements/Use%20Case%20Specification%20Document.md) | open |
| [#12](https://git.techcraftsmen.net/artur-rios/dotnet-billing-paddle/issues/12) | UC-10 — Read prices | [Use Case Specification](docs/requirements/Use%20Case%20Specification%20Document.md) | open |

## Contributing

One use case = one branch = one issue = one pull request. The full process — branch naming, issue
status lifecycle, the testing gate, and the Definition of Done — is in the [Development Workflow
Document](docs/requirements/Development%20Workflow%20Document.md).

The home of this repository is Forgejo, at
https://git.techcraftsmen.net/artur-rios/dotnet-billing-paddle. A GitHub mirror, when there is one,
is read-only.

## Versioning

Releases follow [Semantic Versioning](https://semver.org/), starting at `0.1.0`, and notable changes
are recorded in `CHANGELOG.md` ([Keep a Changelog](https://keepachangelog.com/)). A release is
published to nuget.org as `ArturRios.Billing.Paddle` by the owner's version tag.

## Legal Details

This project is licensed under the Artur Rios Attribution License, whose `LICENSE` file arrives with
the foundation issue. It is free and open source: you may view, use, fork, modify, and extend it,
provided you credit the author, Artur Rios, with a link to
[artur-rios.tech](https://artur-rios.tech) or
[github.com/artur-rios](https://github.com/artur-rios).
