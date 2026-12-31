# Changelog

All notable changes to `ArturRios.Billing.Paddle` are recorded in this file.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/), and this project adheres to
[Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## [Unreleased]

### Added

- The repository's foundation (#1): the solution, the package project referencing `ArturRios.Billing` 0.3.0, the test
  project with the conformance kit (`ArturRios.Billing.Testing` 0.4.0) and the ASP.NET Core test host for the webhook
  test, Paddle's stub and the capability declaration, the CI scripts and `yggdrasil.yml`, and the documentation site.
- Registration (UC-01, #2): `AddPaddleBilling` reads the `{PREFIX}_PADDLE_*` settings, or takes a ready
  `PaddleOptions`, checks them, and registers `PaddleBillingProvider` as `IBillingProvider` under the name `paddle`,
  with Paddle's API client (the sandbox's or the live account's address, the API key as a bearer token, a 15-second
  timeout, no logging by the client factory). A missing or wrong setting fails start-up, naming it and never its
  value: an environment that is neither `sandbox` nor `production`, a key of the other account, a checkout page that
  is not `https` (or `http` on localhost), a malformed or repeating price or coupon map, or a price map that lacks a
  plan code the app requires. `PaddleRegistrationOptions` takes the app's required plan codes and its
  `ReferenceProofOptions`. The test project now runs the conformance kit `ArturRios.Billing.Testing` 0.5.0 and its
  settings suite.
- Starting a checkout (UC-02, #3): `CreateCheckoutAsync` creates a Paddle transaction for the price the plan code and
  cycle, or the one-off product code, map to, with the quantity, the discount of the coupon code, and the reference
  with its proof in `custom_data`, under the app's `ReferenceProofOptions`. It answers a session in the embedded
  style: the transaction's id and its checkout address, the app's checkout page with `_ptxn`, which that page opens
  with Paddle.js. A request with a customer email and no customer id gets the Paddle customer with that email, found
  among the active and archived ones or created. A missing or over-long idempotency key, a request
  `CheckoutRequestValidator` refuses (the reference, the quantity, the cycle, an unknown plan, product or coupon, a
  malformed email) and the hosted style are Rejected with the library's `billing.` codes before Paddle is called.
  Paddle's refusal is Rejected with Paddle's error code; a failure, a timeout, an unreachable Paddle, and an answer
  without an id or a checkout address are Unavailable, and nothing is thrown but the caller's own cancellation.
  Paddle's API takes no idempotency key, so the key is checked and not sent: a checkout started again after a
  timeout creates a second draft transaction, and the first is never paid.
- Reading a checkout's state (UC-03, #4): `GetCheckoutStateAsync` reads the checkout's Paddle transaction and
  answers its neutral state with Paddle's status exactly as Paddle reported it: `draft` and `ready` are Open;
  `billed`, `paid`, `completed` and `past_due` are Paid; `canceled` is Canceled. An id Paddle does not know and a
  refused API key are Rejected with Paddle's error code; a failure, a timeout, an unreachable Paddle and an answer
  without a status are Unavailable. Any other status is Unavailable too, never a guess, and is logged as a warning
  with the path template and that status, without the transaction's id.
- Canceling a checkout (UC-04, #5): `CancelCheckoutAsync` reads the checkout's Paddle transaction and, while it is
  still open (`draft` or `ready`), sets its status to `canceled`, answering Canceled. A transaction already
  `canceled` answers Canceled, and one that is `billed`, `paid`, `completed` or `past_due` answers AlreadyPaid, with
  nothing changed; Paddle's transactions do not expire, so a cancel never answers AlreadyExpired or NotCancelable.
  A missing or over-long idempotency key is Rejected with the library's `billing.` code before Paddle is called, and
  the key is not sent, since Paddle takes none: a cancel repeated after a timeout reads the transaction canceled and
  changes nothing again. An id that is empty, `.` or `..`, which names no transaction, is Rejected with no error
  code before Paddle is called. Paddle's refusal of the read, as for an id it does not know, or of the cancel, as
  for a transaction it created for a subscription, is Rejected with Paddle's error code; a failure, a timeout and
  an unreachable Paddle are Unavailable, and so is a transaction in any other status, which is logged and never
  guessed. The test project now runs the conformance kit's checkout suite.
- Reading a webhook (UC-11, #6): `ReadWebhook` authenticates a request of Paddle's and reads it into a neutral
  event, acting on nothing. The request is authentic when its `Paddle-Signature` header, found under a name in any
  case, carries an `h1` equal to the HMAC-SHA256 of `ts:body` under the webhook secret, with `ts` within five
  minutes of the `now` the app passes, either way; every `h1` is compared, in constant time, so a secret can be
  rotated. A request with no such header, one that cannot be parsed, a wrong signature or a stale time is Invalid,
  and nothing throws. An authentic body that is not a JSON object, or lacks `event_id`, `event_type` or a valid
  `occurred_at`, is Unreadable. Every `subscription.*` event carries its subscription: Paddle's status mapped one
  to one (`trialing`, `active`, `past_due`, `paused`, `canceled`) and kept as Paddle wrote it, any other status
  being Unknown; the plan code and cycle of its first item's price, and none for a price the price map does not
  hold; that item's quantity and trial end; the billing period's end; and a scheduled cancellation, reported as
  canceling at period end with its date. A `transaction.completed` event whose transaction has no subscription
  carries a one-off purchase: its id, the customer, the product code, the quantity, the grand total in minor units
  and the currency. Any other event carries neither. A subscription event without an id, a status or a first item
  with a quantity of at least one, and a one-off purchase without an id, such an item, a grand total or a
  three-letter currency, are Unreadable. The reference is reported only when `custom_data` holds it with a proof
  that verifies under the app's `ReferenceProofOptions`, and an event without one is still read, with no
  reference. Reading calls nothing at Paddle and logs nothing. The test project now runs the conformance kit's
  webhook and reference proof suites, and the README says what an app's webhook route does.
- Changing a subscription's plan (UC-05, #7): `ChangePlanAsync` moves a subscription to the price the plan code and
  cycle map to, keeping its quantity. It reads the subscription for the seats of its first item, then replaces the
  subscription's items with the new price at those seats, with `proration_billing_mode` `prorated_immediately`:
  prorated and charged at once. Paddle replaces the whole item list, so an item the subscription holds beside its
  first is not kept. A missing or over-long idempotency key is Rejected with the library's `billing.` code, and a
  plan code and cycle the price map does not hold as a plan's with `billing.unknown_plan`, before Paddle is called;
  the key is not sent, since Paddle takes none, and a change repeated after a timeout asks for the same items again.
  An id that is empty, `.` or `..`, which names no subscription, is Rejected with no error code before Paddle is
  called. Paddle's refusal of the read, as for an id it does not know, or of the change, as for a canceled
  subscription or one within 30 minutes of its next billing, is Rejected with Paddle's error code; a failure, a
  timeout and an unreachable Paddle, on the read or on the change, are Unavailable, and so is a subscription read
  without a first item of a price and at least one seat. The subscription's status is not held against the change:
  whether it may be changed is Paddle's to say.
- Changing a subscription's quantity (UC-06, #8): `ChangeQuantityAsync` changes how many seats a subscription pays
  for, keeping its plan. It reads the subscription for the price of its first item, then replaces the
  subscription's items with that price, exactly as Paddle reported it, at the new quantity, with
  `proration_billing_mode` `prorated_immediately`: prorated and charged at once. Paddle replaces the whole item
  list, so an item the subscription holds beside its first is not kept. The quantity is the number of seats to end
  at, never a number to add. A missing or over-long idempotency key is Rejected with the library's `billing.` code,
  and a quantity below one with `billing.quantity_invalid`, before Paddle is called; the key is not sent, since
  Paddle takes none, and a change repeated after a timeout asks for the same items again. An id that is empty, `.`
  or `..`, which names no subscription, is Rejected with no error code before Paddle is called. Paddle's refusal of
  the read, as for an id it does not know, or of the change, as for a quantity outside the range the price allows
  (`subscription_quantity_not_valid`), a canceled subscription or one within 30 minutes of its next billing, is
  Rejected with Paddle's error code; a failure, a timeout and an unreachable Paddle, on the read or on the change,
  are Unavailable, and so is a subscription read without a first item of a price and at least one seat. Neither the
  price's range nor the subscription's status is held against the change: both are Paddle's to say.
- Canceling a subscription (UC-07, #9): `CancelSubscriptionAsync` asks Paddle to cancel a subscription, with one
  request and without reading it first: Immediately with `effective_from` `immediately`, so Paddle takes no further
  payment, or AtPeriodEnd with `next_billing_period`, which Paddle records as a scheduled change, keeping the
  subscription's status until its period ends. Both answer Ok with `true`. A missing or over-long idempotency key
  is Rejected with the library's `billing.` code before Paddle is called; the key is not sent, since Paddle takes
  none, and a cancellation repeated after a timeout asks Paddle again. An id that is empty, `.` or `..`, which
  names no subscription, is Rejected with no error code before Paddle is called. Every refusal of Paddle's is
  Rejected with Paddle's error code, as for a subscription that is canceled already or within 30 minutes of its
  next billing, or an id it does not know: none is read as canceled, and the app can ask whether the subscription
  is. A failure, a timeout and an unreachable Paddle are Unavailable, and so is a timing that is neither
  Immediately nor AtPeriodEnd, for which Paddle is not called.
- Reading whether a subscription is canceled (UC-08, #10): `GetSubscriptionStateAsync` reads the subscription and
  answers from its status alone: Canceled for `canceled`, and NotCanceled for `active`, `trialing`, `past_due` and
  `paused`, in which Paddle may still take a payment. A subscription canceled at the end of its period keeps its
  status until then, so it is NotCanceled until Paddle ends it. The operation never answers Rejected: any 4xx of
  Paddle's, as for an id it does not know or a refused API key, is Unavailable, like a failure, a timeout, an
  unreachable Paddle and an answer without a status, since a subscription that cannot be read, read as canceled,
  could suspend a customer who still pays. Any other status is Unavailable too, never a guess, and is logged as a
  warning with the path template and that status, without the subscription's id. The test project now runs the
  conformance kit's subscription suite.
- Opening the customer portal (UC-09, #11): `CreatePortalSessionAsync` creates a Paddle customer portal session for
  a customer, naming the subscription in `subscription_ids` when the app gives one, and answers the session's general
  overview address, whether a subscription is named or not. That address carries a temporary token that lets its
  holder into the customer's billing: the app sends the customer to it at once and does not store it, and the
  package neither keeps nor logs it, and asks Paddle for a new session on every call. A customer or a subscription
  Paddle does not know, and an API key without the permission to create portal sessions, are Rejected with Paddle's
  error code; a failure, a timeout, an unreachable Paddle and an answer without an overview address that is an
  absolute web address are Unavailable. A customer id that is empty, `.` or `..` names no customer and is Rejected
  with no code before Paddle is called.
- Reading prices (UC-10, #12): `GetPricesAsync` asks Paddle for the prices of every id in the price map
  (`GET /prices` filtered by `id`), following Paddle's pages until none is left, and answers a `Price` for each one
  Paddle lists: under the plan code and cycle, or the one-off product code, its id maps to, a product's with no
  cycle, with one amount, the `unit_price`'s whole number of minor units in its currency. The amounts Paddle
  overrides a price with for a country are not reported, and a price of the map Paddle does not list, as one that
  is archived, is not in the answer. A listed price whose id the map does not hold is left out without being read;
  a listed price without an id, and a price of the map without an amount that is a string of digits or a currency
  of three letters, make the whole read Unavailable. An API key Paddle refuses is Rejected with Paddle's error
  code; a failure, a timeout and an unreachable Paddle, on any page, are Unavailable, and no price of the pages
  read before is answered. A map of more than fifty ids is read with more than one request, fifty ids to each, and
  a map that holds no price is answered Ok with none, without calling Paddle. The next page is asked for after the
  last price of the one before; the address Paddle gives for it is never requested. The package now needs
  `ArturRios.Billing` 0.4.0, whose `PlanMap` lists its provider ids. With this last use case every operation of
  `IBillingProvider` is built, and the test project derives all seven of the conformance kit's provider suites.
- Logging: a call Paddle refuses or fails, or that times out, cannot be reached or cannot be read, is logged once as
  a warning with its method, its path template, the HTTP status and Paddle's error code, and never a key, a secret,
  a body, a reference, an email or an id.

[Unreleased]: https://git.techcraftsmen.net/artur-rios/dotnet-billing-paddle/commits/branch/develop
