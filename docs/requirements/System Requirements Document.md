# System Requirements Document — ArturRios.Billing.Paddle

## 1. Introduction

### 1.1 Purpose

This document specifies the functional and non-functional requirements for
**ArturRios.Billing.Paddle**.

The concrete technology stack — platform and language versions, libraries, and tooling — is defined
in the [Technology Stack Document](Technology%20Stack%20Document.md). This document states
requirements and refers to that one for specific technologies and versions rather than restating
them.

The neutral types and helpers named here (`IBillingProvider`, `BillingResult<T>`, `CheckoutRequest`,
`CheckoutRequestValidator`, `ReferenceProof`, `PlanMap`, `CouponMap`, `BillingErrorCodes` and the
rest) belong to `ArturRios.Billing`. Rules cited as **core BR-xx** are those of
`dotnet-billing/docs/initial/Business Rules.md`; rules cited as **BR-xx** are this package's own, in
[Business Rules](../initial/Business%20Rules.md).

### 1.2 Scope

The package covers seven areas: registration and settings, the Paddle client, checkouts, subscription
management, the customer portal, prices, and webhook reading. It stores nothing and acts on no event.

### 1.3 Definitions

| Term | Definition |
| --- | --- |
| **Library error code** | A `billing.`-prefixed code from `BillingErrorCodes`, used when the package refuses a request before calling Paddle (core BR-29). |
| **Paddle error code** | The `error.code` of a Paddle error body, carried by a Rejected result. |
| **Path template** | A request path with its ids replaced by `{id}`, such as `transactions/{id}`: the only form in which a path is logged. |
| **Prefix** | The app-chosen start of every setting name, such as `HEIMDALL`, giving `HEIMDALL_PADDLE_API_KEY`. |
| **Required plan codes** | The app's own list of plan codes, which the price map must cover when the app passes it. |

The domain terms are defined in the [Vision Document](Vision%20Document.md) §1.3.

---

## 2. System Overview

```mermaid
graph LR
    subgraph Clients
        APP[Consuming app]
    end

    subgraph ArturRios.Billing.Paddle
        REG[Registration and options]
        PROV[PaddleBillingProvider]
        CLI[PaddleClient]
        SIG[PaddleSignature]
        RDR[PaddleWebhookReader]
    end

    subgraph Infrastructure
        CORE[ArturRios.Billing]
        API[Paddle Billing API]
    end

    APP --> REG
    APP --> PROV
    PROV --> CLI
    PROV --> RDR
    RDR --> SIG
    PROV --> CORE
    RDR --> CORE
    CLI --> API
```

---

## 3. Functional Requirements

### 3.1 Registration and Settings (RG)

| ID | Requirement |
| --- | --- |
| FR-RG-01 | The system shall register Paddle as the `IBillingProvider` through `AddPaddleBilling(read, prefix, options)`, reading every setting as `{prefix}_PADDLE_{NAME}`. |
| FR-RG-02 | The system shall register Paddle from a ready `PaddleOptions` object, applying the same checks as when reading settings. |
| FR-RG-03 | The system shall accept `sandbox` or `production`, in any case, as the environment, and fail registration for any other value. |
| FR-RG-04 | The system shall fail registration when the API key starts `pdl_sdbx_` and the environment is production. |
| FR-RG-05 | The system shall fail registration when the API key starts `pdl_live_` and the environment is sandbox. |
| FR-RG-06 | The system shall fail registration unless the checkout page address is an absolute `https` address, or an `http` address on localhost or a loopback host. |
| FR-RG-07 | The system shall read the price map through the core's `PlanMap`: `plan:monthlyPriceId:yearlyPriceId` entries for plans and `product:priceId` entries for one-off products, comma-separated, with codes matched case-insensitively. |
| FR-RG-08 | The system shall fail registration when the price map names a plan or product code twice. |
| FR-RG-09 | The system shall fail registration when the price map gives a price id twice, naming the price id. |
| FR-RG-10 | The system shall fail registration when the app passes required plan codes and the price map lacks any of them, naming the missing codes. |
| FR-RG-11 | The system shall read the optional coupon map through the core's `CouponMap`, as `code:discountId` entries, comma-separated, and fail registration when a code or a discount id repeats. |
| FR-RG-12 | The system shall fail registration when the environment, API key, webhook secret, price map or checkout page address is missing, naming every missing setting and never a value. |
| FR-RG-13 | The system shall make no network call while registering. |
| FR-RG-14 | The system shall send its calls to `https://sandbox-api.paddle.com` in the sandbox and `https://api.paddle.com` in production. |
| FR-RG-15 | The system shall name the provider `paddle`. |
| FR-RG-16 | The system shall pass the app's `ReferenceProofOptions` to every signing and verification of a reference, using the core's defaults when the app gives none. |

### 3.2 Paddle Client (CL)

| ID | Requirement |
| --- | --- |
| FR-CL-01 | The system shall answer Ok when Paddle answers a 2xx status with the body the operation expects. |
| FR-CL-02 | The system shall answer Rejected, carrying Paddle's `error.code` when the body gives one, when Paddle answers a 4xx status. |
| FR-CL-03 | The system shall answer Unavailable when Paddle answers a 5xx status. |
| FR-CL-04 | The system shall answer Unavailable when a call times out. |
| FR-CL-05 | The system shall answer Unavailable when a call fails at the network level. |
| FR-CL-06 | The system shall answer Unavailable when Paddle answers a 2xx status with a body the operation cannot read. |
| FR-CL-07 | The system shall not throw for any answer from Paddle or any network failure. |
| FR-CL-08 | The system shall end every call after 15 seconds. |
| FR-CL-09 | The system shall log a refused, failed, timed-out, unreachable or unreadable call as a warning carrying only the method, the path template, the HTTP status and Paddle's error code. |
| FR-CL-10 | The system shall never log the API key, the webhook secret, a request or response body, a reference, or a path with its ids. |
| FR-CL-11 | The system shall remove `IHttpClientFactory`'s default loggers from its HTTP client. |
| FR-CL-12 | The system shall authenticate every call with the API key as a bearer token. |
| FR-CL-13 | The system shall check a creating or changing call's idempotency key with the core's `IdempotencyKeys` before anything else, answering Rejected with its code without calling Paddle, and shall send Paddle no key, since Paddle documents none; that it still takes none is confirmed against Paddle's documentation at implementation time. |

### 3.3 Checkouts (CK)

| ID | Requirement |
| --- | --- |
| FR-CK-01 | The system shall check every checkout request with the core's `CheckoutRequestValidator` before calling Paddle, and answer Rejected with the validator's library error code when it fails. |
| FR-CK-02 | The system shall answer Rejected with `billing.style_not_supported`, without calling Paddle, for a checkout in the hosted style. |
| FR-CK-03 | The system shall resolve a subscription checkout's plan code and cycle to a price id, and answer Rejected with `billing.unknown_plan`, without calling Paddle, when the price map has none. |
| FR-CK-04 | The system shall resolve a one-off checkout's product code to a price id, and answer Rejected with `billing.unknown_product`, without calling Paddle, when the price map has none. |
| FR-CK-05 | The system shall resolve a checkout's coupon code to a discount id, and answer Rejected with `billing.unknown_coupon`, without calling Paddle, when the coupon map has none. |
| FR-CK-06 | The system shall start a checkout by creating a transaction (`POST /transactions`) with one item: the resolved price id and the request's quantity. |
| FR-CK-07 | The system shall put the reference and its proof in the transaction's `custom_data`, under the field names of `ReferenceProofOptions`. |
| FR-CK-08 | The system shall set the transaction's `checkout.url` to the app's checkout page address. |
| FR-CK-09 | The system shall set the transaction's `customer_id` when the request names a customer. |
| FR-CK-10 | The system shall set the transaction's `discount_id` when the request carries a coupon code. |
| FR-CK-11 | The system shall answer a created transaction with a `CheckoutSession` in the embedded style, carrying the transaction's id and the `checkout.url` Paddle returns. |
| FR-CK-12 | The system shall accept a request that allows customer coupons, and leave showing the discount field to the app's checkout page, which Paddle.js controls. |
| FR-CK-13 | The system shall answer Rejected with Paddle's error code when Paddle refuses the discount, such as `discount_expired` or `discount_usage_limit_exceeded`. |
| FR-CK-14 | The system shall read a checkout's state from its transaction (`GET /transactions/{id}`), mapping `draft` and `ready` to Open, `billed`, `paid`, `completed` and `past_due` to Paid, and `canceled` to Canceled. |
| FR-CK-15 | The system shall carry the transaction's raw status in every checkout state it reports. |
| FR-CK-16 | The system shall answer Unavailable for a transaction status it does not map, and log it with the path template and the status. |
| FR-CK-17 | The system shall answer a cancel request for a transaction already `billed`, `paid`, `completed` or `past_due` with AlreadyPaid, without changing it. |
| FR-CK-18 | The system shall cancel a `draft` or `ready` transaction by setting its status to `canceled` (`PATCH /transactions/{id}`), and answer Canceled. |
| FR-CK-19 | The system shall answer a cancel request for a transaction already `canceled` with Canceled, without changing it. |
| FR-CK-20 | The system shall answer Rejected with Paddle's error code when Paddle refuses to cancel a transaction. |
| FR-CK-21 | The system shall, for a request with a customer email and no customer id, find the Paddle customer with exactly that email (`GET /customers` with `email` and `status` `active,archived`), create one (`POST /customers`) when none exists, read again when the create answers 409 `customer_already_exists`, and set the transaction's `customer_id` to the customer found; a failed find or create is answered as the checkout's result. |

### 3.4 Subscription Management (SU)

| ID | Requirement |
| --- | --- |
| FR-SU-01 | The system shall resolve a plan change's plan code and cycle to a price id, and answer Rejected with `billing.unknown_plan`, without calling Paddle, when the price map has none. |
| FR-SU-02 | The system shall change a subscription's plan by replacing its items with the new price id at the subscription's current quantity (`PATCH /subscriptions/{id}`), with `proration_billing_mode` `prorated_immediately`. |
| FR-SU-03 | The system shall answer Rejected with `billing.quantity_invalid`, without calling Paddle, for a quantity change below one. |
| FR-SU-04 | The system shall change a subscription's quantity by replacing its items with its current price id at the new quantity (`PATCH /subscriptions/{id}`), with `proration_billing_mode` `prorated_immediately`. |
| FR-SU-05 | The system shall read the subscription (`GET /subscriptions/{id}`) for its current price id and quantity before a plan or quantity change, and answer that read's failure as the change's result. |
| FR-SU-06 | The system shall cancel a subscription asked Immediately (`POST /subscriptions/{id}/cancel` with `effective_from` `immediately`), answering every 4xx as Rejected. |
| FR-SU-07 | The system shall answer whether a subscription is canceled from its status (`GET /subscriptions/{id}`): Canceled for `canceled`, NotCanceled for `active`, `trialing`, `past_due` and `paused`. |
| FR-SU-08 | The system shall answer Unavailable, a 4xx included, when it cannot read a subscription whose cancellation it is asked about. |
| FR-SU-09 | The system shall answer Unavailable for a subscription status it does not know when asked whether it is canceled, and log it with the path template and the status. |
| FR-SU-10 | The system shall cancel a subscription asked AtPeriodEnd with `POST /subscriptions/{id}/cancel` and `effective_from` `next_billing_period`, which Paddle records as a scheduled change, and answer Ok with true. |

### 3.5 Customer Portal (PT)

| ID | Requirement |
| --- | --- |
| FR-PT-01 | The system shall open a customer portal session (`POST /customers/{id}/portal-sessions`), sending `subscription_ids` with the one subscription id when the app gives one. |
| FR-PT-02 | The system shall answer the session's general overview address (`data.urls.general.overview`). |

### 3.6 Prices (PR)

| ID | Requirement |
| --- | --- |
| FR-PR-01 | The system shall read the prices of every price id in the price map (`GET /prices` filtered by id), following Paddle's pagination until every page is read. |
| FR-PR-02 | The system shall report each returned price under the plan code and cycle, or the one-off product code, its price id maps to, with no cycle for a one-off product. |
| FR-PR-03 | The system shall leave out a returned price whose id is not in the price map, whatever its amount and currency. |
| FR-PR-04 | The system shall report each price as a `Price` with one `PriceAmount`: `unit_price.amount` as a whole number of minor units, and `unit_price.currency_code` as the currency. |
| FR-PR-05 | The system shall answer Unavailable when a returned price lacks a readable id, or when a returned price whose id is in the price map lacks a readable amount or currency. |

### 3.7 Webhook Reading (WH)

| ID | Requirement |
| --- | --- |
| FR-WH-01 | The system shall find the `Paddle-Signature` header whatever the case of its name. |
| FR-WH-02 | The system shall read the header as `ts=<unix>` and one or more `h1=<hex>` parts separated by `;`. |
| FR-WH-03 | The system shall treat a webhook as authentic only when some `h1` equals the HMAC-SHA256 of `"{ts}:{body}"` under the webhook secret, comparing every `h1` in constant time. |
| FR-WH-04 | The system shall read as Invalid a webhook whose `ts` is more than 5 minutes before or after the `now` the caller passes. |
| FR-WH-05 | The system shall read as Invalid, without throwing, a webhook with no signature header, an unparsable header, no `ts`, no valid `h1`, or an empty secret. |
| FR-WH-06 | The system shall read as Unreadable an authentic webhook whose body is not a JSON object or lacks `event_id`, `event_type` or a valid `occurred_at`. |
| FR-WH-07 | The system shall read every `subscription.*` event as an event carrying the subscription in `data`. |
| FR-WH-08 | The system shall map a subscription's `data.status` one to one: `trialing` to Trialing, `active` to Active, `past_due` to PastDue, `paused` to Paused and `canceled` to Canceled, and any other status to Unknown. |
| FR-WH-09 | The system shall carry a subscription's raw status, id and `customer_id` in the event. |
| FR-WH-10 | The system shall report a subscription's plan code and cycle from its first item's price id, and none when the price map does not hold that id. |
| FR-WH-11 | The system shall report a subscription's quantity from its first item's `quantity`. |
| FR-WH-12 | The system shall report a subscription's period end from `current_billing_period.ends_at`. |
| FR-WH-13 | The system shall report a subscription as canceling at period end, with `scheduled_change.effective_at` as the date, when its `scheduled_change.action` is `cancel`. |
| FR-WH-14 | The system shall report a subscription's trial end from its first item's `trial_dates.ends_at`. |
| FR-WH-15 | The system shall report the reference from `custom_data` only when its proof verifies under `ReferenceProofOptions`, and no reference otherwise. |
| FR-WH-16 | The system shall read a `transaction.completed` event whose transaction has no `subscription_id` as a purchase: the transaction's id, `customer_id`, the product code its first item's price id maps to, the item's quantity, `details.totals.grand_total` as the amount and `currency_code`, and the verified reference. |
| FR-WH-17 | The system shall read every other authentic, readable event as an event carrying neither a subscription nor a purchase. |
| FR-WH-18 | The system shall carry each event's `event_id`, `event_type` and `occurred_at`. |

---

## 4. Data Model

### 4.0 Identifier Strategy

The package keeps no records, so it has no identifiers of its own. Paddle's ids — `txn_…`
transactions, `sub_…` subscriptions, `ctm_…` customers, `pri_…` prices, `dsc_…` discounts and `evt_…`
events — pass through the contract as opaque strings: a checkout's id is its transaction id. The app's
own plan, product and coupon codes are mapped to Paddle's ids by the price and coupon maps, and the
app's reference travels as an opaque string in `custom_data`.

### 4.1 Entity Relationship Diagram

```mermaid
erDiagram
    PADDLE_OPTIONS ||--|{ PRICE_MAP_ENTRY : holds
    PADDLE_OPTIONS ||--o{ COUPON_MAP_ENTRY : holds
    TRANSACTION ||--|| TRANSACTION_ITEM : has
    TRANSACTION_ITEM }o--|| PRICE_MAP_ENTRY : "priced by"
    TRANSACTION |o--o| SUBSCRIPTION : creates
    SUBSCRIPTION ||--|{ SUBSCRIPTION_ITEM : has
    WEBHOOK_NOTIFICATION }o--o| SUBSCRIPTION : "is about"
    WEBHOOK_NOTIFICATION }o--o| TRANSACTION : "is about"
```

### 4.2 PaddleOptions Fields

| Field | Type | Constraints | Description |
| --- | --- | --- | --- |
| Environment | `PaddleEnvironments` (Sandbox, Production) | required | Which Paddle account is called. Setting `_ENVIRONMENT`. |
| ApiKey | string | required; prefix matches the environment; never logged | The bearer key. Setting `_API_KEY`. |
| WebhookSecret | string | required; never logged | The notification destination's secret; also keys the reference proof. Setting `_WEBHOOK_SECRET`. |
| CheckoutUrl | string | required; absolute; `https`, or `http` on localhost | The app's checkout page, sent as each transaction's `checkout.url`. Setting `_CHECKOUT_URL`. |
| Prices | `PlanMap` | required; unique codes and price ids; covers the required plan codes | Plan code and cycle, or product code, to price id. Setting `_PRICE_IDS`. |
| Coupons | `CouponMap` | optional; unique codes and discount ids | Coupon code to discount id. Setting `_COUPON_IDS`. |

### 4.3 PaddleRegistrationOptions Fields

| Field | Type | Constraints | Description |
| --- | --- | --- | --- |
| RequiredPlanCodes | collection of string | optional | Plan codes the price map must cover. |
| ReferenceProof | `ReferenceProofOptions` | optional; core defaults when absent | Label and field names of the reference proof. |

### 4.4 Transaction Fields Used

| Field | Type | Constraints | Description |
| --- | --- | --- | --- |
| id | string | — | The checkout's id. |
| status | string | `draft`, `ready`, `billed`, `paid`, `completed`, `canceled`, `past_due` | Mapped by FR-CK-14. |
| items[0].price_id, items[0].quantity | string, integer | quantity ≥ 1 | Sent at creation. |
| custom_data | object | at least one key | Reference and proof. |
| checkout.url | string | — | The app's page with `?_ptxn=`. |
| customer_id, discount_id | string | optional | Sent when known. |
| subscription_id | string | null for a one-off transaction | Tells a purchase from a subscription's transaction. |
| details.totals.grand_total, currency_code | string, string | — | A purchase's amount and currency. |

### 4.5 Subscription Fields Used

| Field | Type | Constraints | Description |
| --- | --- | --- | --- |
| id, customer_id | string | — | Identity. |
| status | string | `active`, `trialing`, `past_due`, `paused`, `canceled` | Mapped by FR-WH-08 and FR-SU-07. |
| items[0].price.id, items[0].quantity | string, integer | — | Plan, cycle and quantity. |
| items[0].trial_dates.ends_at | timestamp | optional | Trial end. |
| current_billing_period.ends_at | timestamp | optional | Period end. |
| scheduled_change.action, scheduled_change.effective_at | string, timestamp | optional | A scheduled cancellation. |
| custom_data | object | optional | Reference and proof. |

### 4.6 Webhook Notification Fields Used

| Field | Type | Constraints | Description |
| --- | --- | --- | --- |
| Paddle-Signature header | string | `ts=…;h1=…[;h1=…]` | Authenticity. |
| event_id, event_type, occurred_at | string, string, timestamp | required | Carried in every event. |
| data | object | — | The subscription or transaction. |

---

## 5. Public API Surface

### 5.1 Registration

| Member | Description | Requirement |
| --- | --- | --- |
| `AddPaddleBilling(IServiceCollection, Func<string,string?> read, string prefix, PaddleRegistrationOptions? options)` | Reads settings under the prefix and registers the provider. | FR-RG-01, FR-RG-03 – FR-RG-16 |
| `AddPaddleBilling(IServiceCollection, PaddleOptions options, PaddleRegistrationOptions? registration)` | Registers from a ready options object. | FR-RG-02 |
| `PaddleOptions`, `PaddleEnvironments`, `PaddleRegistrationOptions` | Settings types. | FR-RG-02 – FR-RG-12 |

### 5.2 IBillingProvider Operations and Paddle Calls

| Operation | Paddle call | Requirement |
| --- | --- | --- |
| `Name` | — | FR-RG-15 |
| `CreateCheckoutAsync` | `POST /transactions` | FR-CK-01 – FR-CK-13 |
| `GetCheckoutStateAsync` | `GET /transactions/{id}` | FR-CK-14 – FR-CK-16 |
| `CancelCheckoutAsync` | `GET /transactions/{id}`, then `PATCH /transactions/{id}` | FR-CK-17 – FR-CK-20 |
| `ChangePlanAsync` | `GET /subscriptions/{id}`, then `PATCH /subscriptions/{id}` | FR-SU-01, FR-SU-02, FR-SU-05 |
| `ChangeQuantityAsync` | `GET /subscriptions/{id}`, then `PATCH /subscriptions/{id}` | FR-SU-03 – FR-SU-05 |
| `CancelSubscriptionAsync` | `POST /subscriptions/{id}/cancel` | FR-SU-06 |
| `GetSubscriptionStateAsync` | `GET /subscriptions/{id}` | FR-SU-07 – FR-SU-09 |
| `CreatePortalSessionAsync` | `POST /customers/{id}/portal-sessions` | FR-PT-01, FR-PT-02 |
| `GetPricesAsync` | `GET /prices?id=…` | FR-PR-01 – FR-PR-05 |
| `ReadWebhook` | — | FR-WH-01 – FR-WH-18 |

Every call goes through `PaddleClient`, under FR-CL-01 to FR-CL-12.

---

## 6. Non-Functional Requirements

| ID | Category | Requirement |
| --- | --- | --- |
| NFR-01 | Security | The system shall compare every signature and proof in constant time. |
| NFR-02 | Security | The system shall keep the API key, the webhook secret, request and response bodies, references and ids out of every log line and every exception message. |
| NFR-03 | Reliability | The system shall answer every operation with a billing result or a webhook reading, and never throw for Paddle's answers or the network. |
| NFR-04 | Performance | The system shall bound every Paddle call at 15 seconds; no other performance target is set for the first version. |
| NFR-05 | Compatibility | The system shall target the platform the [Technology Stack Document](Technology%20Stack%20Document.md) names. |
| NFR-06 | Maintainability | The system shall document every public member with XML documentation shipped in the package. |
| NFR-07 | Conformance | The system shall pass the `ArturRios.Billing.Testing` conformance kit, declaring the embedded style only, checkout cancellation supported, Paddle's documented subscription and transaction statuses, and a 5-minute webhook tolerance. |
| NFR-08 | Fidelity | The system shall pass Heimdall's ported Paddle tests, renamed, with only the changes the new contract requires. |
| NFR-09 | Neutrality | The system shall carry no Heimdall name, variable or plan code. |

---

## 7. Checkout and Subscription Lifecycle

The package stores nothing and deletes nothing; it reports what Paddle says and asks Paddle to change
state. The flowchart shows how a cancel request is answered from the transaction's state.

```mermaid
flowchart TD
    A[CancelCheckoutAsync] --> B[GET /transactions/id]
    B -->|failure| U[Result of the read: Rejected or Unavailable]
    B --> C{status}
    C -->|draft or ready| D[PATCH status canceled]
    D -->|2xx| E[Canceled]
    D -->|4xx| R[Rejected with Paddle's code]
    C -->|canceled| E
    C -->|billed, paid, completed, past_due| F[AlreadyPaid]
    C -->|other| G[Unavailable, logged]
```

Paddle documents no expiry for transactions, so the package never answers AlreadyExpired or
NotCancelable. A subscription moves `trialing` → `active` ⇄ `past_due`, `active` ⇄ `paused`, and any
→ `canceled`; the package reports each transition from webhooks (FR-WH-08) and asks Paddle to cancel
at once (FR-SU-06).

---

## 8. Traceability

| Feature | Requirements |
| --- | --- |
| F-01 Registration and settings | FR-RG-01 through FR-RG-16 |
| F-02 Paddle client | FR-CL-01 through FR-CL-13 |
| F-03 Checkouts | FR-CK-01 through FR-CK-21 |
| F-04 Subscription management | FR-SU-01 through FR-SU-10 |
| F-05 Customer portal | FR-PT-01 through FR-PT-02 |
| F-06 Prices | FR-PR-01 through FR-PR-05 |
| F-07 Webhook reading | FR-WH-01 through FR-WH-18 |

| Business Rule | Realized by |
| --- | --- |
| BR-01 | FR-RG-03 |
| BR-02 | FR-RG-04, FR-RG-05 |
| BR-03 | FR-RG-06 |
| BR-04 | FR-RG-07 |
| BR-05 | FR-RG-08, FR-RG-09 |
| BR-06 | FR-RG-10 |
| BR-07 | FR-RG-01 |
| BR-08 | FR-CL-01, FR-CL-02, FR-CL-03, FR-CL-04, FR-CL-05, FR-CL-06, FR-CL-07 |
| BR-09 | FR-CL-08 |
| BR-10 | FR-WH-01, FR-WH-02, FR-WH-03, FR-WH-04, FR-WH-05 |
| BR-11 | FR-WH-06 |
| BR-12 | FR-WH-07, FR-WH-08, FR-WH-09, FR-WH-13 |
| BR-13 | FR-WH-16, FR-WH-17 |
| BR-14 | FR-CK-07, FR-WH-15, FR-RG-16 |
| BR-15 | FR-CK-14, FR-CK-15, FR-CK-16 |
| BR-16 | FR-CK-17, FR-CK-18, FR-CK-19, FR-CK-20 |
| BR-17 | FR-SU-01, FR-SU-02 |
| BR-18 | FR-SU-06 |
| BR-19 | FR-SU-07, FR-SU-08, FR-SU-09 |
| BR-20 | FR-CK-02, FR-CK-08, FR-CK-11 |
| BR-21 | FR-RG-12, FR-RG-13 |
| BR-22 | FR-RG-11, FR-CK-05, FR-CK-10, FR-CK-12, FR-CK-13 |
| BR-23 | FR-WH-14 |
| BR-24 | FR-CK-06, FR-SU-03, FR-SU-04, FR-SU-05, FR-WH-11 |
| BR-25 | FR-WH-04 |
| BR-26 | FR-CL-13, FR-CK-21, FR-SU-06, FR-SU-10, FR-PR-04 |
