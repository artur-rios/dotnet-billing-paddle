# ArturRios.Billing.Paddle

`ArturRios.Billing.Paddle` implements `ArturRios.Billing`'s `IBillingProvider` with **Paddle
Billing**. Paddle is a merchant of record: it sells to the customer, charges and pays out sales tax
and VAT, and issues the invoice, so the app's owner doesn't have to register for tax in every
country.

It is an extraction: a working, tested implementation exists in Heimdall (`heimdall-api`, branch
`develop`, commit `fe19831e`). The job is to move it out, take Heimdall's names out of it, keep its
behaviour, and then extend it to the full contract of `ArturRios.Billing`'s first version.

> **Status:** all eleven use cases are built: the provider registers from its settings (UC-01), starts checkouts
> (UC-02), reads a checkout's state (UC-03), cancels a checkout (UC-04), changes a subscription's plan (UC-05) and
> its quantity (UC-06), cancels a subscription (UC-07), reads whether a subscription is canceled (UC-08), opens the
> customer portal (UC-09), reads prices (UC-10), and reads Paddle's webhooks (UC-11). It passes the seven suites
> of the conformance kit a provider derives. `ArturRios.Billing.Paddle` is not on nuget.org until its first
> release, `0.1.0`, which follows a trial against Paddle's sandbox.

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
- Documents, under [Setting up Paddle](#setting-up-paddle), what an app sets up in Paddle and on its
  own checkout page.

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

A missing or wrong setting stops the app at start-up with an `InvalidOperationException` that names the
setting, never its value, and registering calls nothing at Paddle. An app that builds its settings itself
passes a ready `PaddleOptions` to the other overload, which checks it by the same rules. Either overload
takes a `PaddleRegistrationOptions` with the app's required plan codes, so start-up also fails when the
price map lacks one of them, and its `ReferenceProofOptions`:

```csharp
services.AddPaddleBilling(Environment.GetEnvironmentVariable, "MYAPP",
    new PaddleRegistrationOptions { RequiredPlanCodes = ["starter", "growth"] });
```

## Setting up Paddle

> **Only the sandbox has been exercised.** Paddle's review of the production domain was still pending
> on 2026-12-10, and Paddle takes no live payment before it approves the domain, so the live account
> has not been tried. Start in the sandbox.

### Sandbox and live accounts

Paddle keeps two separate accounts, each with its own dashboard, products, prices, keys and secrets:

| Account | API | `{PREFIX}_PADDLE_ENVIRONMENT` | API key prefix |
|---|---|---|---|
| Sandbox, for development and tests | `https://sandbox-api.paddle.com` | `sandbox` | `pdl_sdbx_` |
| Live, for real sales | `https://api.paddle.com` | `production` | `pdl_live_` |

Every step below is done once in the sandbox, and again in the live account when the app goes live.
Paddle's dashboard has no commands, and its menus may be named differently from the names used here.

1. **Products and prices.** Create a product for each plan, with a monthly and a yearly recurring
   price, and one for each one-off product. Note each price id (`pri_…`) for the price map.
2. **Default payment link.** In the checkout settings, set the default payment link to the app's
   checkout page and approve that page's domain. Paddle requires a default payment link before it
   creates transactions; the package then sends `{PREFIX}_PADDLE_CHECKOUT_URL` as each transaction's
   `checkout.url`, which must be on an approved domain too.
3. **API key.** Under developer tools, create a server-side API key. Its prefix names its account,
   and registration fails when it does not match `{PREFIX}_PADDLE_ENVIRONMENT`. Grant it only what the
   package calls: transactions (write), subscriptions (write, which also reads one), customers (write,
   to find or create a first-time customer by email), customer portal sessions (write) and prices
   (read). Anything more is what a leaked key could do. It goes in `{PREFIX}_PADDLE_API_KEY`.
4. **Notification destination.** Under developer tools, create a notification destination at the
   app's webhook endpoint (the route that hands the request to the package), subscribed to every
   `subscription.*` event and to `transaction.completed`, which carries one-off purchases. Copy its
   secret key into `{PREFIX}_PADDLE_WEBHOOK_SECRET`: it verifies the `Paddle-Signature` header and
   also keys the proof of the app's reference.
5. **Client-side token.** Create a client-side token for the app's checkout page. It is public by
   Paddle's design: it goes to the page, never to the package's settings.

### The price and coupon maps

`{PREFIX}_PADDLE_PRICE_IDS` maps the app's codes to Paddle's price ids, comma-separated: a plan as
`code:monthlyPriceId:yearlyPriceId`, a one-off product as `code:priceId`. Codes are matched without
regard to case.

```text
starter:pri_01starter_monthly:pri_01starter_yearly,growth:pri_01growth_monthly:pri_01growth_yearly,ebook:pri_01ebook
```

The optional `{PREFIX}_PADDLE_COUPON_IDS` maps the app's coupon codes to Paddle discount ids, as
`code:discountId` entries, comma-separated. In either map, a code or an id given twice fails
registration, and so does a plan code the app requires that the price map lacks.

### The app's checkout page

Paddle serves no checkout page: a transaction's checkout link is the app's own page with the
transaction's id in `_ptxn` (`https://app.example/checkout?_ptxn=txn_…`). That page must:

1. load Paddle.js from `https://cdn.paddle.com/paddle/v2/paddle.js`;
2. in the sandbox, call `Paddle.Environment.set("sandbox")` before initializing;
3. call `Paddle.Initialize({ token: "<client-side token>" })`, which opens the transaction named by
   `_ptxn`. Paddle.js opens it only while it initializes: to open it again on the same page, call
   `Paddle.Checkout.open({ transactionId })`.

Paddle.js reports nothing when it opens nothing (a domain Paddle has not approved, or a token of the
other account), so a page that gets no `checkout.loaded` event in time should treat the checkout as
failed (Heimdall's page waited 20 seconds).

### The app's webhook route

The notification destination points at a route of the app's, which hands each request to the package and
acts on what it read. The package only reads: it stores nothing and changes nothing.

```csharp
app.MapPost("/billing/paddle/webhook", async (HttpRequest request, IBillingProvider billing) =>
{
    using var reader = new StreamReader(request.Body);
    var body = await reader.ReadToEndAsync();

    switch (billing.ReadWebhook(WebhookHeaders.From(request.Headers), body, DateTimeOffset.UtcNow))
    {
        case WebhookReading.Event read:
            // read.BillingEvent: its EventId, EventType and OccurredAt, and a Subscription, a Purchase or neither.
            return Results.Ok();
        case WebhookReading.Unreadable:
            return Results.BadRequest();
        default:
            return Results.Unauthorized();
    }
});
```

- Pass the **raw body**, exactly as received: the signature is of those bytes, and a body that was parsed and
  written again need not match it. `WebhookHeaders.From` takes the request's headers as the host has them; the
  package finds `Paddle-Signature` under a name in any case.
- **Invalid**: the request is not Paddle's, or not of now. It has no `Paddle-Signature`, one that cannot be
  parsed, no `h1` that is the HMAC-SHA256 of `ts:body` under `{PREFIX}_PADDLE_WEBHOOK_SECRET`, or a `ts` more
  than five minutes from the time the route passes, either way.
- **Unreadable**: authentic, and not an event the package can report: not a JSON object, without `event_id`,
  `event_type` or a valid `occurred_at`, or about a subscription or a one-off purchase it cannot read.
- **Event**: a `subscription.*` event carries the subscription: its state (`trialing`, `active`, `past_due`,
  `paused` and `canceled`, one to one; any other status is Unknown) with Paddle's status as it wrote it, the
  plan code and cycle of its price, the quantity, the trial's and the billing period's end, and whether it is
  set to cancel when the period ends, with the date. A `transaction.completed` event of a transaction with no
  subscription carries a one-off purchase: the product code, the quantity, the amount in minor units and the
  currency. Any other event carries neither.
- The **reference** is reported only when its proof verifies. Paddle's client-side token is public, so anyone
  can open a checkout naming any reference; an event of such a checkout is read with no reference.
- A price id that is not in the price map is reported with no plan or product code, never a guess.
- Paddle expects a `200` within five seconds, sends an event again when it gets anything else, and does not
  promise the order of delivery: skip an event whose `EventId` was already applied, and compare `OccurredAt`
  before applying a change.

### The checkout page's Content-Security-Policy

The checkout page needs these sources in addition to the app's own policy:

| Directive | Sources |
|---|---|
| `script-src` | `https://cdn.paddle.com` (Paddle.js) |
| `style-src` | `https://cdn.paddle.com` (its stylesheet) |
| `frame-src` | `https://buy.paddle.com` and `https://sandbox-buy.paddle.com` (the checkout's frame) |
| `connect-src` | `https://*.paddle.com` |
| `img-src` | `https://*.paddle.com` |

Heimdall served them on its checkout document only, so every other page kept the stricter policy. The
list is the one Heimdall's checkout used in the sandbox; add any source the browser console reports as
blocked.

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

CI runs `ci/coverage.sh`, which first runs `ci/test.sh` (format check, Release build, no test without a
category), then every test once with coverage; [CONTRIBUTING.md](CONTRIBUTING.md) has the details.

The suite covers unit and functional tests: the functional test runs the end-to-end webhook path on
a minimal ASP.NET Core test host, and the conformance kit runs against the stubbed Paddle API. Every
use case is expected to ship with its tests before its pull request is opened.

## Roadmap

| Milestone | Delivers | Depends on | Issues | Status |
|---|---|---|---|---|
| [M-01 — Foundation](https://git.techcraftsmen.net/artur-rios/dotnet-billing-paddle/milestone/109) | The repository, solution, test project wired to the conformance kit, CI scripts, `yggdrasil.yml` and documentation site. | — | 1 | 1 / 1 closed |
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
| [#1](https://git.techcraftsmen.net/artur-rios/dotnet-billing-paddle/issues/1) | Project scaffold and initial infrastructure | [Operations & Infrastructure](docs/requirements/Operations%20%26%20Infrastructure%20Document.md) | done |

### M-02 — Registration and checkouts

| Issue | Work | Spec | Status |
|---|---|---|---|
| [#2](https://git.techcraftsmen.net/artur-rios/dotnet-billing-paddle/issues/2) | UC-01 — Register the provider | [Use Case Specification](docs/requirements/Use%20Case%20Specification%20Document.md) | done |
| [#3](https://git.techcraftsmen.net/artur-rios/dotnet-billing-paddle/issues/3) | UC-02 — Start a checkout | [Use Case Specification](docs/requirements/Use%20Case%20Specification%20Document.md) | done |
| [#4](https://git.techcraftsmen.net/artur-rios/dotnet-billing-paddle/issues/4) | UC-03 — Read a checkout's state | [Use Case Specification](docs/requirements/Use%20Case%20Specification%20Document.md) | done |
| [#5](https://git.techcraftsmen.net/artur-rios/dotnet-billing-paddle/issues/5) | UC-04 — Cancel a checkout | [Use Case Specification](docs/requirements/Use%20Case%20Specification%20Document.md) | done |

### M-03 — Webhooks

| Issue | Work | Spec | Status |
|---|---|---|---|
| [#6](https://git.techcraftsmen.net/artur-rios/dotnet-billing-paddle/issues/6) | UC-11 — Read a webhook | [Use Case Specification](docs/requirements/Use%20Case%20Specification%20Document.md) | done |

### M-04 — Subscription management

| Issue | Work | Spec | Status |
|---|---|---|---|
| [#7](https://git.techcraftsmen.net/artur-rios/dotnet-billing-paddle/issues/7) | UC-05 — Change a subscription's plan | [Use Case Specification](docs/requirements/Use%20Case%20Specification%20Document.md) | done |
| [#8](https://git.techcraftsmen.net/artur-rios/dotnet-billing-paddle/issues/8) | UC-06 — Change a subscription's quantity | [Use Case Specification](docs/requirements/Use%20Case%20Specification%20Document.md) | done |
| [#9](https://git.techcraftsmen.net/artur-rios/dotnet-billing-paddle/issues/9) | UC-07 — Cancel a subscription | [Use Case Specification](docs/requirements/Use%20Case%20Specification%20Document.md) | done |
| [#10](https://git.techcraftsmen.net/artur-rios/dotnet-billing-paddle/issues/10) | UC-08 — Read whether a subscription is canceled | [Use Case Specification](docs/requirements/Use%20Case%20Specification%20Document.md) | done |

### M-05 — Portal and prices

| Issue | Work | Spec | Status |
|---|---|---|---|
| [#11](https://git.techcraftsmen.net/artur-rios/dotnet-billing-paddle/issues/11) | UC-09 — Open the customer portal | [Use Case Specification](docs/requirements/Use%20Case%20Specification%20Document.md) | done |
| [#12](https://git.techcraftsmen.net/artur-rios/dotnet-billing-paddle/issues/12) | UC-10 — Read prices | [Use Case Specification](docs/requirements/Use%20Case%20Specification%20Document.md) | done |

## Contributing

One use case = one branch = one issue = one pull request. The full process — branch naming, issue
status lifecycle, the testing gate, and the Definition of Done — is in the [Development Workflow
Document](docs/requirements/Development%20Workflow%20Document.md); building, testing and releasing are
in [CONTRIBUTING.md](CONTRIBUTING.md).

The home of this repository is Forgejo, at
https://git.techcraftsmen.net/artur-rios/dotnet-billing-paddle. A GitHub mirror, when there is one,
is read-only.

## Versioning

Releases follow [Semantic Versioning](https://semver.org/), starting at `0.1.0`, and notable changes
are recorded in `CHANGELOG.md` ([Keep a Changelog](https://keepachangelog.com/)). A release is
published to nuget.org as `ArturRios.Billing.Paddle` by the owner's version tag.

## Legal Details

This project is licensed under the [Artur Rios Attribution License](LICENSE). It is free and open source: you may view, use, fork, modify, and extend it,
provided you credit the author, Artur Rios, with a link to
[artur-rios.tech](https://artur-rios.tech) or
[github.com/artur-rios](https://github.com/artur-rios).
