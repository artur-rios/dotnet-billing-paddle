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
- Logging: a call Paddle refuses or fails, or that times out, cannot be reached or cannot be read, is logged once as
  a warning with its method, its path template, the HTTP status and Paddle's error code, and never a key, a secret,
  a body, a reference, an email or an id.

[Unreleased]: https://git.techcraftsmen.net/artur-rios/dotnet-billing-paddle/commits/branch/develop
