# ArturRios.Billing.Paddle — brainstorm

> Status: **idea only, no code yet.** Written on 2026-12-10, at the start of the project, so that a later session
> (human or Claude) can pick the work up. Nothing here is decided until the owner confirms it. Read
> `dotnet-billing/docs/initial/Brainstorm.md` first: it describes the whole family and the contract this package
> implements.

## The idea

`ArturRios.Billing.Paddle` implements `ArturRios.Billing`'s `IBillingProvider` with
**Paddle Billing**. Paddle is a merchant of record: it sells to the customer, charges and pays out sales tax and VAT,
and issues the invoice, so the app's owner doesn't have to register for tax in every country.

This is an **extraction**: a working implementation already exists in Heimdall and is covered by tests. The job is
to move it out, take Heimdall's names out of it, and keep its behaviour.

## Where it comes from

`heimdall-api`, branch `develop` (commit `fe19831e`, release 8.3.0, at the time of writing), in the local checkout at
`/mnt/hd/Repositories/heimdall-api`, or at <https://git.techcraftsmen.net/artur-rios/heimdall-api>. Run `git fetch`
first.

**Source:** `src/Infrastructure/ArturRios.Heimdall.Billing.Paddle/`, about 940 lines:

| File | What it does |
|---|---|
| `PaddleBillingProvider.cs` | `IBillingProvider` over `PaddleClient` |
| `PaddleClient.cs` | Typed `HttpClient` for Paddle's API. Its logs use a path template, never the real ids |
| `PaddleOptions.cs` | Settings, validated at start-up. The API key must match the environment: `pdl_sdbx_` for sandbox, `pdl_live_` for live |
| `PaddleSignature.cs` | Checks the `Paddle-Signature` header (`ts=<unix>;h1=<hex>`): HMAC-SHA256 of `"{ts}:{body}"`, with `ts` within 5 minutes |
| `PaddleWebhookReader.cs` | Authenticates a webhook and maps `subscription.*` events through `data.status` (active, trialing, past_due, paused, canceled) to the neutral `SubscriptionStates` |
| `PaddleAccountProof.cs` | An HMAC of the account id sent in the checkout's custom data. Paddle's client token is public, so anyone could open a checkout naming any account. An event is credited to an account only when its proof verifies |
| `PaddleBillingRegistration.cs` | `AddPaddleBilling(services, read)`: sandbox or production base URL, client timeout, removes the factory's loggers |

**Tests:** `tests/Presentation/ArturRios.Heimdall.WebApi.Tests/Billing/Paddle/`:
- `PaddleBillingProviderTests`
- `PaddleClientTests`
- `PaddleHttpLoggingTests`
- `PaddleOptionsTests`
- `PaddleRegistrationTests`
- `PaddleSignatureTests`
- `PaddleWebhookReaderTests`
- `PaddleWebhookEndToEndTests`: this one needs Heimdall's web host. It stays in Heimdall, or becomes a smaller
  host-free test here.
- `Support/PaddleEvents.cs` and `Support/PaddleStub.cs`: sample payloads and a stub HTTP server.

**Settings today, all Heimdall-prefixed:**
- `HEIMDALL_PADDLE_ENVIRONMENT`: sandbox or production.
- `HEIMDALL_PADDLE_API_KEY`.
- `HEIMDALL_PADDLE_WEBHOOK_SECRET`.
- `HEIMDALL_PADDLE_PRICE_IDS`: the map from plan code and cycle to Paddle's `pri_…` ids.
- `HEIMDALL_PADDLE_CHECKOUT_URL`: the app's own page that opens Paddle.js with the transaction. In Heimdall that is
  the UI's `/checkout`.

**UI counterpart:** in `heimdall-ui`, `lib/features/checkout/paddle/` opens Paddle.js's overlay checkout on the web,
and `docker/nginx.conf`'s `location = /checkout` allows Paddle's domains in its Content-Security-Policy. That is
Flutter, not part of this package, but its README should tell app authors what their checkout page needs.

## Scope

**In:**
- Port the seven source files and their unit tests, renamed to `ArturRios.Billing.Paddle`.
- Make the settings app-neutral: an options object, plus a reader that takes a variable prefix, so Heimdall keeps
  `HEIMDALL_PADDLE_*` and another app can use its own.
- Turn `PaddleAccountProof` into a general signed reference, if the core package decides that. See its open
  question 1.
- A README covering:
  - setting up Paddle: sandbox and live accounts, API key, webhook destination and secret;
  - the price-id map;
  - which webhook events to subscribe to;
  - what the app's checkout page must do: load Paddle.js and open the transaction;
  - the Content-Security-Policy that page needs.

**Out:** anything Heimdall-specific, such as storing customer accounts, the billing pass, or grace periods.

## Mapping the contract onto Paddle

How Heimdall does it today. Check each against `PaddleClient.cs` while porting:

| `IBillingProvider` | Paddle |
|---|---|
| `CreateCheckoutAsync` | Create a transaction for the plan's price, with the signed reference in `custom_data`. The checkout URL is the app's checkout page with the transaction id |
| `GetCheckoutStateAsync` / `CancelCheckoutAsync` | Read the transaction's status / cancel the transaction |
| `ChangePlanAsync` | Update the subscription's items to the new price |
| `CancelSubscriptionAsync` | Cancel the subscription immediately |
| `GetSubscriptionStateAsync` | Read the subscription. Only a documented `canceled` answers Canceled |
| `CreatePortalSessionAsync` | Create a customer portal session |
| `GetPricesAsync` | Read the configured prices |
| `ReadWebhook` | `PaddleSignature`, then `PaddleWebhookReader` |

## Open questions

1. The core package's open questions (correlation id, one-time payments, trials) decide parts of this one. Settle
   those first.
2. Should the end-to-end webhook test move here as a minimal ASP.NET test host, or stay only in Heimdall?
3. Paddle hasn't approved Heimdall's production domain yet (rejected on 2026-12-10, with a resubmission after
   release 4.5.0 of heimdall-ui). Until it does, only the sandbox has been exercised. Note that in the README.

## Instructions for the next session

1. Read `dotnet-billing/docs/initial/Brainstorm.md` first, and its "Instructions for the next session": the
   conventions, Forgejo, the API token rules and CI all apply here too. This repository's home is
   <https://git.techcraftsmen.net/artur-rios/dotnet-billing-paddle>. Only `main` exists, holding this file. Create
   `develop` before the first feature.
2. Start only after `ArturRios.Billing` has a first version this package can reference.
3. Port tests together with code. A port is done when Heimdall's Paddle tests pass here, renamed, and Heimdall's
   own suite passes with the package in place of its project.
4. Don't change behaviour while porting, such as the signature tolerance, the status mapping, the logging rules or
   the account proof. Put changes in their own later pull requests.
