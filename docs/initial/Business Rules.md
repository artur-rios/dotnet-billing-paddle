# Business Rules — ArturRios.Billing.Paddle

The rules of `ArturRios.Billing` (its `docs/initial/Business Rules.md`) all apply here. These are the
rules specific to Paddle. Where Heimdall's behaviour is ported, the rule says so: a port keeps it, and
any change comes in its own later pull request.

## Domain Entities

| Entity | What it represents |
|---|---|
| **Paddle environment** | Which Paddle account the API talks to: Sandbox or Production, each with its own keys and prices. |
| **Paddle settings** | Environment, API key, webhook secret, price-id map and checkout page address, read under the app's prefix. |
| **Transaction** | Paddle's checkout: what `CreateCheckoutAsync` creates, carrying the price, quantity, discount and custom data. |
| **Price id** | Paddle's `pri_…` id of a plan and cycle, or of a one-off product. |
| **Discount** | Paddle's coupon, applied to a transaction by its code. |
| **Subscription** | Paddle's subscription, read and changed by id. |
| **Customer portal session** | A Paddle portal link for a customer, optionally focused on one subscription. |
| **Webhook notification** | Paddle's signed event: `event_id`, `event_type`, `occurred_at` and `data`. |
| **Custom data** | The transaction's free-form data, carrying the reference and its proof, and returned in events. |

## Relationships

| From | To | Cardinality |
|---|---|---|
| Plan code + cycle, or product code | Price id | exactly one, each way |
| Transaction | Price id | one item; a quantity |
| Transaction | Subscription | zero (one-off) or one, once paid |
| Subscription | Customer | one |
| Webhook notification | Subscription or one-off purchase | zero or one |

## Rules

| ID | Rule | Rationale |
|---|---|---|
| BR-01 | The environment is `sandbox` or `production`; nothing else is accepted. | Two accounts, nothing in between. |
| BR-02 | The API key must match the environment: a `pdl_sdbx_` key is refused in production, and a `pdl_live_` key in the sandbox. | Ported. A live key in the sandbox, or the reverse, fails late and confusingly. |
| BR-03 | The checkout page address is `https`, or `http` only on localhost. | Ported. A payment page is never served in clear text outside a developer's machine. |
| BR-04 | The price-id map takes `code:monthlyPriceId:yearlyPriceId` entries, comma-separated; plan codes are matched case-insensitively. One-off products are mapped in the same setting. | Ported for plans; extended for one-off products. |
| BR-05 | A price id appears once in the map, and a plan code once; a repeat fails start-up, naming the price id. | Ported. An event naming a price id must resolve to one plan; a price id is not a secret. |
| BR-06 | When the app passes its list of plan codes, the map must cover every one of them; the package itself knows no plan. | Heimdall checked against its own seeded plans; the check stays, the plan list moves to the app. |
| BR-07 | Settings are read under the app's prefix: `{PREFIX}_PADDLE_ENVIRONMENT`, `_API_KEY`, `_WEBHOOK_SECRET`, `_PRICE_IDS`, `_CHECKOUT_URL` and `_COUPON_IDS`. | Heimdall passes `HEIMDALL` and keeps its names. |
| BR-08 | A Paddle answer maps to the contract's outcomes: 2xx Ok; 4xx Rejected with Paddle's error code; 5xx, a timeout or a network failure Unavailable; a 2xx that is not what was asked Unavailable. | Ported. |
| BR-09 | Every call times out after 15 seconds. | Ported. |
| BR-10 | A webhook is authentic only when `Paddle-Signature` (`ts=<unix>;h1=<hex>[;h1=<hex>]`) carries some `h1` equal to the HMAC-SHA256 of `"{ts}:{body}"` under the webhook secret, and `ts` is within 5 minutes of `now`, either way. Every `h1` is compared in constant time. An unparsable header is invalid; it never throws. | Ported. Several `h1` values allow secret rotation. |
| BR-11 | An authentic webhook whose payload lacks `event_id`, `event_type` or a valid `occurred_at` is unreadable. | Ported. |
| BR-12 | Every `subscription.*` event is read through `data.status`, mapped one to one: `trialing` Trialing, `active` Active, `past_due` PastDue, `paused` Paused, `canceled` Canceled; any other status Unknown. The raw status is kept, and a scheduled cancellation is reported as canceling at period end. | Heimdall mapped `trialing` to Active and `paused` to Ended; the core's full state set keeps them apart. |
| BR-13 | A completed one-off transaction is reported as a purchase; any other event carries neither a subscription nor a purchase. | One-off purchases are part of the first version. |
| BR-14 | The reference and its proof travel in the transaction's `custom_data`; the reference is reported only when its proof verifies. | Paddle's client token is public, so anyone can open a checkout naming any reference. |
| BR-15 | A transaction's state maps to the checkout states: `draft` and `ready` Open; `billed`, `paid`, `completed` and `past_due` Paid; `canceled` Canceled. Any other status is Unavailable and is logged by path template. | Ported; read as closed, an unknown status could let a second checkout through. |
| BR-16 | Cancelling a checkout sets the transaction's status to `canceled`; a transaction already paid answers AlreadyPaid. | The contract reports how the cancel ended. |
| BR-17 | A plan change updates the subscription's items to the new price, prorated immediately (`prorated_immediately`). | Ported. |
| BR-18 | Cancelling a subscription takes effect immediately (`effective_from: immediately`). | Ported. |
| BR-19 | Only a documented `canceled` status answers Canceled when the app asks whether a subscription is canceled; any status Paddle does not document is Unavailable. | Ported. |
| BR-20 | Paddle supports the embedded style only: the checkout address is the app's checkout page with the transaction's id, and that page opens it with Paddle.js. A request for the hosted style is Rejected with the library's error code. | Paddle has no checkout page of its own: its `checkout.url` is the seller's default payment link with `?_ptxn=`. |
| BR-21 | A setting that is missing or wrong fails start-up, naming the setting and never its value. Registering makes no network call. | Ported. |
| BR-22 | A coupon is applied by its Paddle `discount_id`, looked up in the coupon map (`{PREFIX}_PADDLE_COUPON_IDS`, `code:discountId` entries, comma-separated); Paddle's refusal (`discount_expired`, `discount_usage_limit_exceeded`, a discount not found or not eligible) is Rejected with Paddle's code. | Paddle's API takes the discount's id. |
| BR-23 | Trials come from the Paddle price's `trial_period`; the package reports them and sets none per checkout. | Paddle has no per-transaction trial. |
| BR-24 | A quantity is the transaction item's `quantity`; a quantity change sends the subscription's complete item list with the new quantity, prorated immediately. | Paddle replaces the whole item list on update. |
| BR-25 | The webhook timestamp tolerance stays at Heimdall's 5 minutes, though Paddle's own SDKs default to 5 seconds. | Ported; a change comes in its own pull request. |
| BR-26 | Paddle's API documents no idempotency key (checked 2026-12-12), so the package checks the app's key and sends none, keeping each call harmless to repeat as the core's BR-47 describes: a repeated checkout leaves a second draft transaction, never paid, and a repeated change or cancellation changes nothing again. A checkout with a customer email and no customer id is given the Paddle customer with that email, found or created. A subscription is cancelled at once with `effective_from` `immediately`, or at the end of its period with `next_billing_period`. Each price is reported in its one `unit_price` currency. | The core's BR-47, BR-48 and BR-49; Paddle takes a customer on a transaction only by id. |

## Validation Constraints

| Field | Constraints |
|---|---|
| `_ENVIRONMENT` | Required; `sandbox` or `production`, case-insensitive. |
| `_API_KEY` | Required; its prefix must not contradict the environment. |
| `_WEBHOOK_SECRET` | Required; never logged. |
| `_PRICE_IDS` | Required; well-formed entries; no repeated plan code or price id; covers the app's plan codes when given. |
| `_CHECKOUT_URL` | Required; absolute; `https`, or `http` on localhost. |
| `_COUPON_IDS` | Optional; well-formed entries; no repeated code or discount id. |

## Permissions

None beyond the core's: the webhook signature, the reference proof, and the key matching its
environment.

## Lifecycle

- **Transaction:** created `draft` or `ready` (Open) → `billed`/`paid`/`completed` (Paid), or
  `canceled` (Canceled).
- **Subscription:** `trialing` → `active` ⇄ `past_due`, `paused` ⇄ `active`, any → `canceled`; each is
  reported, never acted on, by the package.
- **Deletion:** not applicable; the package stores nothing.

## Prohibitions

- Never log the API key, the webhook secret, a request or response body, or a real path with ids:
  `PaddleClient` logs a path template. The factory's own loggers stay removed.
- Never change ported behaviour in the port itself — the signature tolerance, the status mapping, the
  logging rules or the reference proof — beyond what the new contract requires: a `string` reference
  in place of the account `Guid`, the core's signing feature in place of `PaddleAccountProof`, and the
  core's full state set in place of Heimdall's three states. Everything else comes in its own pull
  request.
- Never use a live key in tests.
- Never leave a Heimdall name in the package.
