# Vision Document — ArturRios.Billing.Paddle

## 1. Introduction

### 1.1 Purpose

This document establishes why ArturRios.Billing.Paddle exists and what it does, at a level above the
requirements. ArturRios.Billing.Paddle is the Paddle Billing implementation of `ArturRios.Billing`'s
provider-neutral contract, `IBillingProvider`: a .NET library an app registers at start-up to sell
subscriptions and one-off purchases through Paddle, a merchant of record, without coding against
Paddle's API.

### 1.2 Scope

The package covers every operation of `IBillingProvider` over Paddle's REST API — checkouts as Paddle
transactions, plan and quantity changes, cancellation, subscription reads, the customer portal,
prices and webhooks — together with its settings, its typed HTTP client, its webhook verifier and
reader, and a README for setting Paddle up.

It is an **extraction**: it ports Heimdall's Paddle project (`heimdall-api`, `develop`, commit
`fe19831e`, release 8.3.0) and its tests, takes Heimdall's names out, keeps its behaviour, and extends
it to the full contract of the first version of `ArturRios.Billing`.

Out of scope:

- Storing customer accounts, subscriptions or processed events, running a billing pass, or applying
  grace periods — each app's job.
- The UI. The app's checkout page, which opens Paddle.js, belongs to the app or a future Dart package;
  the README only says what it needs.
- A checkout page hosted by Paddle: Paddle has none, so the package offers the embedded style only.
- Moving Heimdall onto the package, which happens in Heimdall's own session.

### 1.3 Definitions and Acronyms

| Term | Definition |
| --- | --- |
| **Paddle Billing** | Paddle's current billing platform and API, the one this package targets. |
| **Merchant of record** | The party that sells to the customer, collects and remits sales tax and VAT, and issues the invoice — Paddle, here. |
| **Environment** | Which Paddle account the package talks to: Sandbox or Production, each with its own keys, prices and webhook secret. |
| **Transaction** | Paddle's checkout and billing record. Creating one is how the package starts a checkout. |
| **Price id** | Paddle's `pri_…` id of a price: a plan's price for one cycle, or a one-off product's price. |
| **Discount id** | Paddle's `dsc_…` id of a discount, the target of an app's coupon code. |
| **Price map** | The setting that maps each plan code and cycle, and each one-off product code, to a price id. |
| **Coupon map** | The setting that maps each of the app's coupon codes to a discount id. |
| **Checkout page** | The app's own page that loads Paddle.js and opens a transaction by its id; also Paddle's default payment link. |
| **Embedded style** | The checkout style in which the app's page opens the checkout; the only one Paddle supports. |
| **Custom data** | A transaction's free-form JSON, returned on the subscription and in events; it carries the reference and its proof. |
| **Reference** | The app's own identifier for whoever pays, as an opaque string of at most 200 characters. |
| **Reference proof** | The HMAC of the reference that proves the app opened the checkout (core BR-05 to BR-07). |
| **Webhook notification** | Paddle's signed event, with a `Paddle-Signature` header. |
| **Port** | The move of Heimdall's Paddle project into this package, keeping its behaviour. |
| **Conformance kit** | `ArturRios.Billing.Testing`, the contract tests every provider package runs. |

---

## 2. Problem Statement

Heimdall's Paddle integration works and is tested, but it is locked inside Heimdall: its settings are
`HEIMDALL_PADDLE_*`, its price map is checked against Heimdall's own plans, and its proof signs a
Heimdall account `Guid`. Another app could only use it by copying it, and every copy would need the
same fixes. It also covers only what Heimdall needed: subscriptions, one plan per transaction, and
three subscription states. The next apps also need one-off purchases, trials, seats, coupons and
every status Paddle reports.

---

## 3. Product Position Statement

| Attribute | Description |
| --- | --- |
| **For** | The owner's .NET APIs and any .NET app on nuget.org that sells through Paddle |
| **Who** | Need Paddle billing behind a provider-neutral interface, under their own setting names |
| **The ArturRios.Billing.Paddle** | Is a provider package of the `ArturRios.Billing` family |
| **That** | Implements the whole billing contract over Paddle, with the behaviour Heimdall has proven |
| **Unlike** | A copy of Heimdall's Paddle project in each app, or a hand-written client per app |
| **Our product** | Passes the family's conformance kit, so switching to Polar or Stripe is a package and settings change |

---

## 4. Stakeholders

| Stakeholder | Role | Concern |
| --- | --- | --- |
| The owner (Artur Rios) | Maintainer and releaser | A faithful port, released on nuget.org from `0.1.0`, with no Heimdall name left. |
| Heimdall | First consumer, in its own later session | The same Paddle behaviour under its own `HEIMDALL_PADDLE_*` names, and its existing proofs still valid. |
| The owner's other .NET APIs | Consumers | Paddle behind `IBillingProvider`, under their own prefix. |
| App authors | Readers of the README | How to set up Paddle, and what their checkout page must do. |
| Paddle | External provider | Receives the calls; sends the webhooks. |

---

## 5. High-Level Architecture

```mermaid
C4Context
    title ArturRios.Billing.Paddle — Context Diagram

    System(app, "Consuming app", "A .NET API that sells through IBillingProvider")
    System(pkg, "ArturRios.Billing.Paddle", "IBillingProvider over Paddle Billing")
    System(core, "ArturRios.Billing", "The neutral contract and shared helpers")
    System_Ext(paddle, "Paddle Billing API", "Transactions, subscriptions, prices, portal")
    System_Ext(page, "App checkout page", "Loads Paddle.js and opens the transaction")

    Rel(app, pkg, "Registers and calls")
    Rel(pkg, core, "Implements and uses")
    Rel(pkg, paddle, "Calls over HTTPS")
    Rel(paddle, app, "Sends signed webhooks")
    Rel(app, page, "Sends the customer to")
    Rel(page, paddle, "Opens the transaction with Paddle.js")
```

---

## 6. Core Features

| ID | Feature | Description |
| --- | --- | --- |
| F-01 | Registration and settings | Reads Paddle's settings under the app's prefix, or from an options object, checks them, and registers the provider without a network call. |
| F-02 | Paddle client | Calls Paddle's API with a bounded timeout, maps every answer to Ok, Rejected or Unavailable, and logs nothing that identifies a customer. |
| F-03 | Checkouts | Starts embedded checkouts for subscriptions and one-off purchases with a quantity, a coupon, and the signed reference; reads and cancels them. |
| F-04 | Subscription management | Changes a subscription's plan or quantity, cancels it, and reads whether Paddle canceled it. |
| F-05 | Customer portal | Opens Paddle's customer portal for a customer, optionally focused on one subscription. |
| F-06 | Prices | Reads the price of every mapped plan, cycle and one-off product. |
| F-07 | Webhook reading | Authenticates Paddle's webhooks and maps them to neutral subscription and purchase events. |

---

## 7. Domain Model Overview

```mermaid
erDiagram
    PADDLE_OPTIONS ||--|{ PRICE_MAP_ENTRY : holds
    PADDLE_OPTIONS ||--o{ COUPON_MAP_ENTRY : holds
    PRICE_MAP_ENTRY ||--|| PADDLE_PRICE : "maps to"
    COUPON_MAP_ENTRY ||--|| PADDLE_DISCOUNT : "maps to"
    TRANSACTION }o--|| PADDLE_PRICE : "item of"
    TRANSACTION }o--o| PADDLE_DISCOUNT : applies
    TRANSACTION |o--o| SUBSCRIPTION : creates
    SUBSCRIPTION }o--|| CUSTOMER : "belongs to"
    WEBHOOK_NOTIFICATION }o--o| SUBSCRIPTION : "is about"
    WEBHOOK_NOTIFICATION }o--o| TRANSACTION : "is about"
    PADDLE_OPTIONS {
        string Environment
        string ApiKey
        string WebhookSecret
        string CheckoutUrl
    }
    TRANSACTION {
        string Id
        string Status
        string CustomData
    }
    SUBSCRIPTION {
        string Id
        string Status
        string CustomData
    }
```

The package owns none of these records: Paddle holds transactions, subscriptions, prices and
discounts, and the app holds whatever it keeps of them. The package holds only its settings, read
once at registration.

---

## 8. Constraints

- Built on the platform the [Technology Stack Document](Technology%20Stack%20Document.md) names, like
  every `ArturRios.*` library.
- Implements `ArturRios.Billing`'s contract exactly; every rule of the core's business rules applies.
- The port keeps Heimdall's behaviour — the signature tolerance, the status handling, the logging rules
  and the reference proof — except where the new contract requires a change: the `string` reference,
  the core's signing feature, and the full state set. Every other change comes in its own pull
  request.
- Paddle serves no checkout page of its own, so the hosted style is Rejected.
- Trials come from Paddle prices; Paddle has no per-checkout trial.
- No test calls Paddle's real API or uses a live key.
- As of 2026-12-10 Paddle has not approved Heimdall's production domain, so only the sandbox has been
  exercised; the README says so.

---

## 9. Success Criteria

- Heimdall's Paddle tests pass here, renamed: `PaddleBillingProviderTests`, `PaddleClientTests`,
  `PaddleHttpLoggingTests`, `PaddleOptionsTests`, `PaddleRegistrationTests`, `PaddleSignatureTests`
  and `PaddleWebhookReaderTests`, with `PaddleEvents` and `PaddleStub`.
- `PaddleWebhookEndToEndTests` passes against a minimal ASP.NET Core test host.
- The package passes the `ArturRios.Billing.Testing` conformance kit.
- No Heimdall name, variable or plan code is left in the package.
- `0.1.0` is listed on nuget.org with every feature above.
