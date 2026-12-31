# Use Case Specification Document — ArturRios.Billing.Paddle

## 1. Introduction

### 1.1 Purpose

This document specifies the use cases for **ArturRios.Billing.Paddle**. Each use case describes actor
interactions, preconditions, postconditions, main flows, and alternative/exception flows.

Every id in these flows — a checkout's, a subscription's, a customer's — is Paddle's own id, passed
through the contract as an opaque string (see
[System Requirements Document](System%20Requirements%20Document.md) §4.0). A checkout's id is its
transaction's id.

Every use case that calls Paddle shares the client's outcomes (FR-CL-01 to FR-CL-07): a 4xx is
Rejected with Paddle's error code, so an unknown id is Rejected (`not_found` class) and a wrong or
revoked API key is Rejected (`authentication` class); a 5xx, a timeout, a network failure or an
unreadable answer is Unavailable. Those flows are listed once per use case as AF rows.

### 1.2 Actors

| Actor | Description |
| --- | --- |
| **Consuming app** | A .NET app that registers the package and calls `IBillingProvider`; it holds every operation. |
| **App operator** | Whoever deploys the app: sets the `{PREFIX}_PADDLE_*` settings and configures Paddle's dashboard. |
| **Paddle** | External system: answers the package's API calls and sends signed webhooks to the app, which hands them to the package. |

### 1.3 Use Case Overview

```mermaid
graph LR
    subgraph Actors
        APP(("Consuming app"))
        OPS(("App operator"))
        PAD(("Paddle"))
    end

    subgraph "Registration"
        UC01[UC-01: Register the provider]
    end

    subgraph "Checkouts"
        UC02[UC-02: Start a checkout]
        UC03[UC-03: Read a checkout's state]
        UC04[UC-04: Cancel a checkout]
    end

    subgraph "Subscriptions"
        UC05[UC-05: Change a subscription's plan]
        UC06[UC-06: Change a subscription's quantity]
        UC07[UC-07: Cancel a subscription]
        UC08[UC-08: Read whether a subscription is canceled]
    end

    subgraph "Portal and prices"
        UC09[UC-09: Open the customer portal]
        UC10[UC-10: Read prices]
    end

    subgraph "Webhooks"
        UC11[UC-11: Read a webhook]
    end

    OPS --> UC01
    APP --> UC01
    APP --> UC02
    APP --> UC03
    APP --> UC04
    APP --> UC05
    APP --> UC06
    APP --> UC07
    APP --> UC08
    APP --> UC09
    APP --> UC10
    PAD --> UC11
    APP --> UC11
```

---

## 2. Use Case Specifications

---

### UC-01: Register the provider

| Field | Value |
| --- | --- |
| **ID** | UC-01 |
| **Name** | Register the provider |
| **Actors** | Consuming app, App operator |
| **Description** | The app registers Paddle as its `IBillingProvider` at start-up, from settings read under its own prefix or from a ready options object, so a wrong setting stops the app before it serves anyone. |
| **Preconditions** | The operator has set the `{PREFIX}_PADDLE_*` settings, or the app has built a `PaddleOptions`. |
| **Postconditions** | `IBillingProvider` resolves to the Paddle provider, named `paddle`, with its typed HTTP client configured for the environment; no call to Paddle was made. |
| **Requirements** | FR-RG-01, FR-RG-02, FR-RG-03, FR-RG-04, FR-RG-05, FR-RG-06, FR-RG-07, FR-RG-08, FR-RG-09, FR-RG-10, FR-RG-11, FR-RG-12, FR-RG-13, FR-RG-14, FR-RG-15, FR-RG-16, FR-CL-08, FR-CL-11, FR-CL-12 |

**Main Flow**

1. The app calls `AddPaddleBilling(read, prefix, options)`.
2. The system reads `{prefix}_PADDLE_ENVIRONMENT`, `_API_KEY`, `_WEBHOOK_SECRET`, `_PRICE_IDS`,
   `_CHECKOUT_URL` and `_COUPON_IDS`.
3. The system checks the environment, the key's prefix against it, and the checkout page address.
4. The system parses the price map and the coupon map, and checks them against the required plan codes.
5. The system registers its options, the reference-proof options, the typed HTTP client (base address
   for the environment, 15-second timeout, bearer key, factory loggers removed) and the provider.

**Alternative Flows**

| ID | Condition | Outcome |
| --- | --- | --- |
| AF-01 | A required setting is missing | Registration fails, naming every missing setting and no value. |
| AF-02 | The environment is neither `sandbox` nor `production` | Registration fails, naming the setting. |
| AF-03 | A `pdl_sdbx_` key in production, or a `pdl_live_` key in the sandbox | Registration fails, naming both settings and no value. |
| AF-04 | The checkout page address is not `https`, nor `http` on localhost | Registration fails, naming the setting. |
| AF-05 | The price map is malformed, or repeats a code or a price id | Registration fails; a repeated price id is named. |
| AF-06 | Required plan codes are given and the price map lacks some | Registration fails, naming the missing codes. |
| AF-07 | The coupon map is malformed, or repeats a code or a discount id | Registration fails, naming the setting. |
| AF-08 | The app registers from a `PaddleOptions` object | The same checks run on the object; the main flow continues at step 5. |

---

### UC-02: Start a checkout

| Field | Value |
| --- | --- |
| **ID** | UC-02 |
| **Name** | Start a checkout |
| **Actors** | Consuming app, Paddle |
| **Description** | The app starts a checkout for a subscription to a plan and cycle, or for a one-off product, with a quantity and optionally a coupon, and gets back what its checkout page needs to open it with Paddle.js. |
| **Preconditions** | The provider is registered (UC-01). |
| **Postconditions** | Paddle holds a new transaction carrying the price, quantity, discount, the reference and its proof; the app holds its id and checkout address. |
| **Requirements** | FR-CK-01, FR-CK-02, FR-CK-03, FR-CK-04, FR-CK-05, FR-CK-06, FR-CK-07, FR-CK-08, FR-CK-09, FR-CK-10, FR-CK-11, FR-CK-12, FR-CK-13, FR-CL-01, FR-CL-02, FR-CL-03, FR-CL-04, FR-CL-05, FR-CL-06, FR-CL-07, FR-CL-09, FR-CL-10, FR-CK-21, FR-CL-13 |

**Main Flow**

1. The app calls `CreateCheckoutAsync` with a `CheckoutRequest` in the embedded style.
2. The system checks the request with `CheckoutRequestValidator`.
3. The system resolves the plan code and cycle, or the product code, to a price id, and the coupon
   code, if any, to a discount id.
4. The system signs the reference with `ReferenceProof`.
5. The system creates a transaction with the item, `custom_data`, `checkout.url`, and the customer and
   discount when given.
6. The system answers Ok with a `CheckoutSession` in the embedded style: the transaction's id and its
   `checkout.url`.

**Alternative Flows**

| ID | Condition | Outcome |
| --- | --- | --- |
| AF-01 | The reference is missing or over 200 characters, the quantity is below one, or the kind and cycle don't agree | Rejected with the validator's library error code; Paddle is not called. |
| AF-02 | The request asks for the hosted style | Rejected with `billing.style_not_supported`; Paddle is not called. |
| AF-03 | The plan code and cycle, or the product code, is not in the price map | Rejected with `billing.unknown_plan` or `billing.unknown_product`; Paddle is not called. |
| AF-04 | The coupon code is not in the coupon map | Rejected with `billing.unknown_coupon`; Paddle is not called. |
| AF-05 | Paddle refuses the discount (expired, used up, not eligible) | Rejected with Paddle's error code. |
| AF-06 | The customer id is unknown to Paddle | Rejected with Paddle's error code. |
| AF-07 | Paddle refuses the API key | Rejected with Paddle's error code. |
| AF-08 | Paddle fails, times out or cannot be reached, or answers without an id or `checkout.url` | Unavailable, logged by path template. |
| AF-09 | The request allows customer coupons | The transaction is created as in the main flow; the app's page decides whether Paddle.js shows the discount field. |
| AF-10 | The idempotency key is missing or longer than 255 characters | Rejected with the core's code; Paddle is not called. |
| AF-11 | The request carries a customer email and no customer id | The system finds the Paddle customer with that email, or creates one, and sets the transaction's `customer_id`; a failed find or create is answered as the checkout's result. |
| AF-12 | The app repeats the call with the same key after a timeout | Paddle takes no key, so a second draft transaction is created; the first never reached the customer and is never paid (BR-26). |

---

### UC-03: Read a checkout's state

| Field | Value |
| --- | --- |
| **ID** | UC-03 |
| **Name** | Read a checkout's state |
| **Actors** | Consuming app, Paddle |
| **Description** | The app asks where a checkout stands, to decide whether a newer one may start or whether the customer has paid. |
| **Preconditions** | The provider is registered; the app holds a transaction id. |
| **Postconditions** | None at Paddle; the app knows the checkout's neutral state and raw status. |
| **Requirements** | FR-CK-14, FR-CK-15, FR-CK-16, FR-CL-01, FR-CL-02, FR-CL-03, FR-CL-04, FR-CL-05, FR-CL-06, FR-CL-07, FR-CL-09, FR-CL-10 |

**Main Flow**

1. The app calls `GetCheckoutStateAsync` with the transaction id.
2. The system reads the transaction.
3. The system maps its status: `draft`, `ready` → Open; `billed`, `paid`, `completed`, `past_due` →
   Paid; `canceled` → Canceled.
4. The system answers Ok with the `CheckoutStatus` and the raw status.

**Alternative Flows**

| ID | Condition | Outcome |
| --- | --- | --- |
| AF-01 | The transaction id is unknown to Paddle | Rejected with Paddle's error code. |
| AF-02 | Paddle refuses the API key | Rejected with Paddle's error code. |
| AF-03 | Paddle answers a status the package does not map | Unavailable; the status is logged with the path template. |
| AF-04 | Paddle fails, times out or cannot be reached | Unavailable. |

---

### UC-04: Cancel a checkout

| Field | Value |
| --- | --- |
| **ID** | UC-04 |
| **Name** | Cancel a checkout |
| **Actors** | Consuming app, Paddle |
| **Description** | The app cancels a checkout it no longer wants paid, such as when the customer starts a newer one, and learns how the cancel ended. |
| **Preconditions** | The provider is registered; the app holds a transaction id. |
| **Postconditions** | An unpaid transaction is `canceled` at Paddle; a paid one is unchanged. |
| **Requirements** | FR-CK-17, FR-CK-18, FR-CK-19, FR-CK-20, FR-CL-01, FR-CL-02, FR-CL-03, FR-CL-04, FR-CL-05, FR-CL-06, FR-CL-07, FR-CL-09, FR-CL-10, FR-CL-13 |

**Main Flow**

1. The app calls `CancelCheckoutAsync` with the transaction id.
2. The system reads the transaction; it is `draft` or `ready`.
3. The system sets its status to `canceled`.
4. The system answers Ok with `CheckoutCancellation` Canceled.

**Alternative Flows**

| ID | Condition | Outcome |
| --- | --- | --- |
| AF-01 | The transaction is `billed`, `paid`, `completed` or `past_due` | Ok with AlreadyPaid; nothing is changed. |
| AF-02 | The transaction is already `canceled` | Ok with Canceled; nothing is changed. |
| AF-03 | Paddle refuses the cancel (for example, a transaction Paddle created for a subscription) | Rejected with Paddle's error code. |
| AF-04 | The transaction id is unknown to Paddle | Rejected with Paddle's error code. |
| AF-05 | The transaction's status is one the package does not map | Unavailable, logged. |
| AF-06 | Paddle fails, times out or cannot be reached | Unavailable. |
| AF-07 | The idempotency key is missing or longer than 255 characters | Rejected with the core's code; Paddle is not called. |

---

### UC-05: Change a subscription's plan

| Field | Value |
| --- | --- |
| **ID** | UC-05 |
| **Name** | Change a subscription's plan |
| **Actors** | Consuming app, Paddle |
| **Description** | The app moves a subscription to another plan or cycle, keeping its quantity, prorated and charged at once. |
| **Preconditions** | The provider is registered; the app holds a subscription id. |
| **Postconditions** | The subscription's item is the new price at the same quantity. |
| **Requirements** | FR-SU-01, FR-SU-02, FR-SU-05, FR-CL-01, FR-CL-02, FR-CL-03, FR-CL-04, FR-CL-05, FR-CL-06, FR-CL-07, FR-CL-09, FR-CL-10, FR-CL-13 |

**Main Flow**

1. The app calls `ChangePlanAsync` with the subscription id, plan code and cycle.
2. The system resolves the plan code and cycle to a price id.
3. The system reads the subscription's current quantity.
4. The system replaces its items with the new price at that quantity, `prorated_immediately`.
5. The system answers Ok with `true`.

**Alternative Flows**

| ID | Condition | Outcome |
| --- | --- | --- |
| AF-01 | The plan code and cycle are not in the price map | Rejected with `billing.unknown_plan`; Paddle is not called. |
| AF-02 | The subscription id is unknown to Paddle | Rejected with Paddle's error code. |
| AF-03 | Paddle refuses the change (canceled subscription, a change within 30 minutes of the next billing) | Rejected with Paddle's error code. |
| AF-04 | Reading the subscription fails | That read's result: Rejected or Unavailable. |
| AF-05 | Paddle fails, times out or cannot be reached | Unavailable. |
| AF-06 | The idempotency key is missing or longer than 255 characters | Rejected with the core's code; Paddle is not called. |

---

### UC-06: Change a subscription's quantity

| Field | Value |
| --- | --- |
| **ID** | UC-06 |
| **Name** | Change a subscription's quantity |
| **Actors** | Consuming app, Paddle |
| **Description** | The app changes how many seats a subscription pays for, keeping its plan, prorated and charged at once. |
| **Preconditions** | The provider is registered; the app holds a subscription id. |
| **Postconditions** | The subscription's item is the same price at the new quantity. |
| **Requirements** | FR-SU-03, FR-SU-04, FR-SU-05, FR-CL-01, FR-CL-02, FR-CL-03, FR-CL-04, FR-CL-05, FR-CL-06, FR-CL-07, FR-CL-09, FR-CL-10, FR-CL-13 |

**Main Flow**

1. The app calls `ChangeQuantityAsync` with the subscription id and the quantity.
2. The system checks the quantity is at least one.
3. The system reads the subscription's current price id.
4. The system replaces its items with that price at the new quantity, `prorated_immediately`.
5. The system answers Ok with `true`.

**Alternative Flows**

| ID | Condition | Outcome |
| --- | --- | --- |
| AF-01 | The quantity is below one | Rejected with `billing.quantity_invalid`; Paddle is not called. |
| AF-02 | The quantity is outside the price's allowed range at Paddle | Rejected with Paddle's error code. |
| AF-03 | The subscription id is unknown to Paddle | Rejected with Paddle's error code. |
| AF-04 | Reading the subscription fails | That read's result: Rejected or Unavailable. |
| AF-05 | Paddle fails, times out or cannot be reached | Unavailable. |
| AF-06 | The idempotency key is missing or longer than 255 characters | Rejected with the core's code; Paddle is not called. |

---

### UC-07: Cancel a subscription

| Field | Value |
| --- | --- |
| **ID** | UC-07 |
| **Name** | Cancel a subscription |
| **Actors** | Consuming app, Paddle |
| **Description** | The app cancels a subscription at once, so Paddle takes no further payment, or at the end of its period, so the customer keeps what was paid for. |
| **Preconditions** | The provider is registered; the app holds a subscription id. |
| **Postconditions** | The subscription is `canceled` at Paddle. |
| **Requirements** | FR-SU-06, FR-CL-01, FR-CL-02, FR-CL-03, FR-CL-04, FR-CL-05, FR-CL-06, FR-CL-07, FR-CL-09, FR-CL-10, FR-SU-10, FR-CL-13 |

**Main Flow**

1. The app calls `CancelSubscriptionAsync` with the subscription id, Immediately, and an idempotency key.
2. The system asks Paddle to cancel it with `effective_from` `immediately`.
3. The system answers Ok with `true`.

**Alternative Flows**

| ID | Condition | Outcome |
| --- | --- | --- |
| AF-01 | Paddle refuses (already canceled, within 30 minutes of the next billing, unknown id) | Rejected with Paddle's error code; the app may ask UC-08 whether it is already canceled. |
| AF-02 | Paddle fails, times out or cannot be reached | Unavailable. |
| AF-03 | The app asks AtPeriodEnd | The system sends `effective_from` `next_billing_period` and answers Ok with `true`; Paddle keeps the subscription `active` with a scheduled cancellation. |
| AF-04 | The idempotency key is missing or longer than 255 characters | Rejected with the core's code; Paddle is not called. |

---

### UC-08: Read whether a subscription is canceled

| Field | Value |
| --- | --- |
| **ID** | UC-08 |
| **Name** | Read whether a subscription is canceled |
| **Actors** | Consuming app, Paddle |
| **Description** | The app asks whether Paddle has canceled a subscription, typically after a cancel was refused, since an earlier run may already have canceled it. |
| **Preconditions** | The provider is registered; the app holds a subscription id. |
| **Postconditions** | None at Paddle. |
| **Requirements** | FR-SU-07, FR-SU-08, FR-SU-09, FR-CL-01, FR-CL-03, FR-CL-04, FR-CL-05, FR-CL-06, FR-CL-07, FR-CL-09, FR-CL-10 |

**Main Flow**

1. The app calls `GetSubscriptionStateAsync` with the subscription id.
2. The system reads the subscription.
3. The system answers Ok with Canceled for `canceled`, or NotCanceled for `active`, `trialing`,
   `past_due` and `paused`.

**Alternative Flows**

| ID | Condition | Outcome |
| --- | --- | --- |
| AF-01 | Paddle answers any 4xx, an unknown id included | Unavailable: read as canceled, it could suspend a customer who still pays. |
| AF-02 | Paddle answers a status the package does not know | Unavailable; the status is logged with the path template. |
| AF-03 | Paddle fails, times out or cannot be reached | Unavailable. |

---

### UC-09: Open the customer portal

| Field | Value |
| --- | --- |
| **ID** | UC-09 |
| **Name** | Open the customer portal |
| **Actors** | Consuming app, Paddle |
| **Description** | The app sends a customer to Paddle's portal, to update a payment method, see invoices or cancel, optionally focused on one subscription. |
| **Preconditions** | The provider is registered; the app holds the customer's Paddle id. |
| **Postconditions** | Paddle holds a temporary portal session; the app holds its address, which it does not cache. |
| **Requirements** | FR-PT-01, FR-PT-02, FR-CL-01, FR-CL-02, FR-CL-03, FR-CL-04, FR-CL-05, FR-CL-06, FR-CL-07, FR-CL-09, FR-CL-10 |

**Main Flow**

1. The app calls `CreatePortalSessionAsync` with the customer id and, optionally, a subscription id.
2. The system creates a portal session, with `subscription_ids` when a subscription id is given.
3. The system answers Ok with the general overview address.

**Alternative Flows**

| ID | Condition | Outcome |
| --- | --- | --- |
| AF-01 | The customer or subscription id is unknown to Paddle | Rejected with Paddle's error code. |
| AF-02 | The API key lacks the portal permission | Rejected with Paddle's error code. |
| AF-03 | Paddle answers without an overview address | Unavailable. |
| AF-04 | Paddle fails, times out or cannot be reached | Unavailable. |

---

### UC-10: Read prices

| Field | Value |
| --- | --- |
| **ID** | UC-10 |
| **Name** | Read prices |
| **Actors** | Consuming app, Paddle |
| **Description** | The app reads what every mapped plan and cycle, and every one-off product, costs, to show them. |
| **Preconditions** | The provider is registered. |
| **Postconditions** | None at Paddle; the app may cache the prices. |
| **Requirements** | FR-PR-01, FR-PR-02, FR-PR-03, FR-PR-04, FR-PR-05, FR-CL-01, FR-CL-02, FR-CL-03, FR-CL-04, FR-CL-05, FR-CL-06, FR-CL-07, FR-CL-09, FR-CL-10 |

**Main Flow**

1. The app calls `GetPricesAsync`.
2. The system reads every mapped price id from Paddle, page by page.
3. The system maps each price back to its plan code and cycle, or its product code.
4. The system answers Ok with the list of `Price`, each with one amount in minor units and its currency.

**Alternative Flows**

| ID | Condition | Outcome |
| --- | --- | --- |
| AF-01 | Paddle returns a price not in the map | It is left out, its amount and currency unread. |
| AF-02 | A returned price lacks an id, or a price of the map lacks an amount or currency | Unavailable. |
| AF-03 | Paddle refuses the API key | Rejected with Paddle's error code. |
| AF-04 | Paddle fails, times out or cannot be reached on any page | Unavailable. |

---

### UC-11: Read a webhook

| Field | Value |
| --- | --- |
| **ID** | UC-11 |
| **Name** | Read a webhook |
| **Actors** | Paddle, Consuming app |
| **Description** | Paddle notifies the app of a change; the app hands the request's headers, body and the current time to the package, which authenticates it and maps it to a neutral event, without acting on it. |
| **Preconditions** | The provider is registered; the app has received a request from Paddle's notification destination. |
| **Postconditions** | The app holds a `WebhookReading`; nothing has changed anywhere. |
| **Requirements** | FR-WH-01, FR-WH-02, FR-WH-03, FR-WH-04, FR-WH-05, FR-WH-06, FR-WH-07, FR-WH-08, FR-WH-09, FR-WH-10, FR-WH-11, FR-WH-12, FR-WH-13, FR-WH-14, FR-WH-15, FR-WH-16, FR-WH-17, FR-WH-18 |

**Main Flow**

1. The app calls `ReadWebhook` with the headers, the raw body and `now`.
2. The system finds `Paddle-Signature`, in any case, and verifies some `h1` against `"{ts}:{body}"`,
   with `ts` within 5 minutes of `now`.
3. The system parses the body and reads `event_id`, `event_type` and `occurred_at`.
4. For a `subscription.*` event, the system maps the subscription: state, raw status, plan code and
   cycle, quantity, trial end, period end, scheduled cancellation, and the reference when its proof
   verifies.
5. The system answers `WebhookReading.Event` with the neutral event.

**Alternative Flows**

| ID | Condition | Outcome |
| --- | --- | --- |
| AF-01 | No signature header, an unparsable one, a wrong signature, or an empty secret | Invalid. |
| AF-02 | `ts` is more than 5 minutes before or after `now` | Invalid. |
| AF-03 | The body is not JSON, or lacks `event_id`, `event_type` or a valid `occurred_at` | Unreadable. |
| AF-04 | The subscription's status is one Paddle did not document | The event carries the subscription in state Unknown, with its raw status. |
| AF-05 | The proof in `custom_data` is missing, malformed or wrong | The event carries no reference. |
| AF-06 | The price id is not in the price map | The event carries no plan code or cycle. |
| AF-07 | The event is `transaction.completed` for a transaction with no subscription | The event carries a purchase. |
| AF-08 | Any other event type | The event carries neither a subscription nor a purchase. |

---

## 3. Use Case — Requirements Traceability

| Use Case | Requirements |
| --- | --- |
| UC-01: Register the provider | FR-RG-01, FR-RG-02, FR-RG-03, FR-RG-04, FR-RG-05, FR-RG-06, FR-RG-07, FR-RG-08, FR-RG-09, FR-RG-10, FR-RG-11, FR-RG-12, FR-RG-13, FR-RG-14, FR-RG-15, FR-RG-16, FR-CL-08, FR-CL-11, FR-CL-12 |
| UC-02: Start a checkout | FR-CK-01, FR-CK-02, FR-CK-03, FR-CK-04, FR-CK-05, FR-CK-06, FR-CK-07, FR-CK-08, FR-CK-09, FR-CK-10, FR-CK-11, FR-CK-12, FR-CK-13, FR-CL-01, FR-CL-02, FR-CL-03, FR-CL-04, FR-CL-05, FR-CL-06, FR-CL-07, FR-CL-09, FR-CL-10, FR-CK-21, FR-CL-13 |
| UC-03: Read a checkout's state | FR-CK-14, FR-CK-15, FR-CK-16, FR-CL-01, FR-CL-02, FR-CL-03, FR-CL-04, FR-CL-05, FR-CL-06, FR-CL-07, FR-CL-09, FR-CL-10 |
| UC-04: Cancel a checkout | FR-CK-17, FR-CK-18, FR-CK-19, FR-CK-20, FR-CL-01, FR-CL-02, FR-CL-03, FR-CL-04, FR-CL-05, FR-CL-06, FR-CL-07, FR-CL-09, FR-CL-10, FR-CL-13 |
| UC-05: Change a subscription's plan | FR-SU-01, FR-SU-02, FR-SU-05, FR-CL-01, FR-CL-02, FR-CL-03, FR-CL-04, FR-CL-05, FR-CL-06, FR-CL-07, FR-CL-09, FR-CL-10, FR-CL-13 |
| UC-06: Change a subscription's quantity | FR-SU-03, FR-SU-04, FR-SU-05, FR-CL-01, FR-CL-02, FR-CL-03, FR-CL-04, FR-CL-05, FR-CL-06, FR-CL-07, FR-CL-09, FR-CL-10, FR-CL-13 |
| UC-07: Cancel a subscription | FR-SU-06, FR-CL-01, FR-CL-02, FR-CL-03, FR-CL-04, FR-CL-05, FR-CL-06, FR-CL-07, FR-CL-09, FR-CL-10, FR-SU-10, FR-CL-13 |
| UC-08: Read whether a subscription is canceled | FR-SU-07, FR-SU-08, FR-SU-09, FR-CL-01, FR-CL-03, FR-CL-04, FR-CL-05, FR-CL-06, FR-CL-07, FR-CL-09, FR-CL-10 |
| UC-09: Open the customer portal | FR-PT-01, FR-PT-02, FR-CL-01, FR-CL-02, FR-CL-03, FR-CL-04, FR-CL-05, FR-CL-06, FR-CL-07, FR-CL-09, FR-CL-10 |
| UC-10: Read prices | FR-PR-01, FR-PR-02, FR-PR-03, FR-PR-04, FR-PR-05, FR-CL-01, FR-CL-02, FR-CL-03, FR-CL-04, FR-CL-05, FR-CL-06, FR-CL-07, FR-CL-09, FR-CL-10 |
| UC-11: Read a webhook | FR-WH-01, FR-WH-02, FR-WH-03, FR-WH-04, FR-WH-05, FR-WH-06, FR-WH-07, FR-WH-08, FR-WH-09, FR-WH-10, FR-WH-11, FR-WH-12, FR-WH-13, FR-WH-14, FR-WH-15, FR-WH-16, FR-WH-17, FR-WH-18 |

---

## 4. State Diagrams

### 4.1 Transaction Lifecycle

Paddle's transaction statuses, with the neutral checkout state each maps to (FR-CK-14).

```mermaid
stateDiagram-v2
    [*] --> draft : POST /transactions
    draft --> ready : billing details complete
    draft --> canceled : UC-04
    ready --> canceled : UC-04
    ready --> billed : invoiced
    ready --> paid : customer pays
    billed --> paid : customer pays
    billed --> past_due : payment overdue
    past_due --> paid : customer pays
    paid --> completed : Paddle processes
    completed --> [*]
    canceled --> [*]
    note right of draft : Open
    note right of paid : Paid (billed, past_due and completed too)
    note right of canceled : Canceled
```

### 4.2 Subscription Lifecycle

Paddle's subscription statuses, each reported one to one (FR-WH-08).

```mermaid
stateDiagram-v2
    [*] --> trialing : created with a trial
    [*] --> active : created without a trial
    trialing --> active : trial ends, payment taken
    active --> past_due : renewal fails
    past_due --> active : payment recovered
    active --> paused : paused
    paused --> active : resumed
    trialing --> canceled : canceled
    active --> canceled : UC-07
    past_due --> canceled : dunning ends or UC-07
    paused --> canceled : canceled
    canceled --> [*]
```
