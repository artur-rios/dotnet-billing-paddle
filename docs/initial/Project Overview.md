# Project Overview — ArturRios.Billing.Paddle

## What This Is

`ArturRios.Billing.Paddle` implements `ArturRios.Billing`'s `IBillingProvider` with **Paddle Billing**.
Paddle is a merchant of record: it sells to the customer, charges and pays out sales tax and VAT, and
issues the invoice, so the app's owner doesn't have to register for tax in every country.

It is an **extraction**: a working, tested implementation exists in Heimdall
(`heimdall-api`, branch `develop`, commit `fe19831e`, release 8.3.0,
`src/Infrastructure/ArturRios.Heimdall.Billing.Paddle/`, about 940 lines). The job is to move it out,
take Heimdall's names out of it, keep its behaviour, and then extend it to the full contract of
`ArturRios.Billing`'s first version.

## The Problem

- Heimdall's Paddle integration is locked inside Heimdall: its settings are `HEIMDALL_PADDLE_*`, its
  price map is checked against Heimdall's own plans, and its account proof signs a Heimdall `Guid`.
  Another app can't use it without copying it.
- It covers only what Heimdall needed: subscriptions, one checkout style (Paddle.js opened on
  Heimdall's own page), and three subscription states. The next apps also need one-off purchases,
  trials, seats, coupons and a hosted checkout.

## Who It's For

| Consumer | What it needs |
|---|---|
| **Heimdall** | The same Paddle behaviour it has today, under its own `HEIMDALL_PADDLE_*` names, once it moves onto the package in its own session. |
| **The owner's other .NET APIs** (Fortuna, Cerberus and the ones after them) | Paddle behind `IBillingProvider`, under their own setting prefix. |
| **App authors** | A README that says how to set up Paddle and what their checkout page must do. |

## What It Does

- Implements every operation of `IBillingProvider` over Paddle's REST API: checkouts (as Paddle
  transactions), plan and quantity changes, cancellation, subscription reads, the customer portal,
  prices, and webhooks.
- Sells subscriptions and one-off purchases, with trials, quantities and coupons.
- Offers the **embedded** checkout style — Paddle.js opened on the app's own checkout page, as
  Heimdall does today. Paddle serves no checkout page of its own: a transaction's checkout link is the
  seller's own page, so a request for the hosted style is Rejected.
- Verifies the `Paddle-Signature` header and maps every documented Paddle status to the neutral states.
- Sends the app's reference with its proof in the transaction's custom data, and reports the reference
  only when the proof verifies, through the core's signing feature.
- Reads its settings under a prefix the app chooses, and fails start-up on a missing or wrong one.
- Never logs ids, secrets or bodies.
- Ships a README covering Paddle's sandbox and live accounts, the API key, the webhook destination and
  secret, the price-id map, the webhook events to subscribe to, what the app's checkout page must do
  (load Paddle.js and open the transaction), the default payment link Paddle requires, and the Content-Security-Policy that
  page needs.

## What It Doesn't Do

- Store customer accounts, subscriptions or processed events, run a billing pass, or apply grace
  periods: those stay in each app.
- Provide the UI. Heimdall's Flutter checkout (`heimdall-ui`, `lib/features/checkout/paddle/`) stays in
  the app or a future Dart package; the README only describes what the checkout page needs.
- Move Heimdall onto the package. That is Heimdall's own work, in its own session.

## How Success Is Measured

- Heimdall's Paddle tests pass here, renamed: `PaddleBillingProviderTests`, `PaddleClientTests`,
  `PaddleHttpLoggingTests`, `PaddleOptionsTests`, `PaddleRegistrationTests`, `PaddleSignatureTests` and
  `PaddleWebhookReaderTests`, with their sample payloads and stub server.
- `PaddleWebhookEndToEndTests` runs here against a minimal ASP.NET Core test host instead of Heimdall's
  web host.
- The package passes the `ArturRios.Billing.Testing` conformance kit.
- `0.1.0` is published on nuget.org with every capability above.
- The README notes that, as of 2026-12-10, Paddle has not approved Heimdall's production domain
  (rejected that day, with a resubmission after `heimdall-ui` 4.5.0), so only Paddle's sandbox has been
  exercised.
