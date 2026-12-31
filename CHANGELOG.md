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

[Unreleased]: https://git.techcraftsmen.net/artur-rios/dotnet-billing-paddle/commits/branch/develop
