# Testing Specification Document — ArturRios.Billing.Paddle

## 1. Purpose

This document defines **how a use case is tested once it has been implemented**. It is a standard to
be followed by any human or agent that builds tests for this project, so that every use case in the
[Use Case Specification Document](Use%20Case%20Specification%20Document.md) receives the same shape
of testing, with the same tools, naming, and structure.

The rule is simple:

> **After a use case is developed, tests are built for it in the same change — before it is
> considered done.** A use case without its tests is incomplete. Tests are written first, failing,
> and the code follows.

The tools and versions used are defined in the
[Technology Stack Document](Technology%20Stack%20Document.md); when the tests run in the delivery flow
is defined in the [Development Workflow Document](Development%20Workflow%20Document.md).

## 2. Testing philosophy

1. **Behavior-driven.** Tests describe *behavior* — what an operation answers for what Paddle says —
   not implementation.
2. **Test at the right layer.** Settings, the signature check, the reader's mapping, the client's
   outcome mapping and the provider's resolution of codes are unit-tested; the path from an HTTP
   request to a webhook reading is tested once, end to end, on a test host.
3. **Isolation in unit tests.** Paddle's API is replaced by `PaddleStub`, a stub HTTP server; time is
   the `now` the test passes; nothing reaches the network.
4. **Realism in functional tests.** The end-to-end webhook test sends a real HTTP request, with a
   real `Paddle-Signature`, through a minimal ASP.NET Core host to `ReadWebhook`.
5. **The port is the baseline.** Heimdall's Paddle tests are ported with the code and keep passing;
   new behaviour gets new tests beside them.
6. **Same pattern every time.** The workflow in §8 is applied identically to every use case.

## 3. What to test for each use case

| Artifact produced | Test kind | Test location |
| --- | --- | --- |
| `PaddleOptions` reading and checks | Unit | `PaddleOptionsTests` |
| `AddPaddleBilling` registration | Unit | `PaddleRegistrationTests` |
| `PaddleClient` calls and outcome mapping | Unit | `PaddleClientTests` |
| Log lines of `PaddleClient` | Unit | `PaddleHttpLoggingTests` |
| `PaddleBillingProvider` operations | Unit | `PaddleBillingProviderTests` |
| `PaddleSignature` | Unit | `PaddleSignatureTests` |
| `PaddleWebhookReader` | Unit | `PaddleWebhookReaderTests` |
| Webhook request to reading | Functional | `PaddleWebhookEndToEndTests` |
| The contract as a whole | Unit (kit) | `PaddleConformanceTests` |

| Use case | Tests |
| --- | --- |
| UC-01 | `PaddleOptionsTests`, `PaddleRegistrationTests`, `PaddleHttpLoggingTests` |
| UC-02 – UC-10 | `PaddleClientTests`, `PaddleBillingProviderTests`, `PaddleHttpLoggingTests` |
| UC-11 | `PaddleSignatureTests`, `PaddleWebhookReaderTests`, `PaddleWebhookEndToEndTests` |
| Every use case | The kit's suites it completes, derived in `PaddleConformanceTests` |

No tests for: the neutral records and the core helpers, which `ArturRios.Billing` tests; plain
settings types with no behaviour beyond their checks, which the options tests cover.

`PaddleConformanceTests` derives the conformance kit's suites, each with one empty class over
`PaddleFixture`, with nothing overridden and no check left out. A suite is derived in the use case after
which everything it calls exists: UC-01 derives `SettingsConformance`, UC-04 `CheckoutConformance`, UC-11
`WebhookConformance` and `ReferenceProofConformance`, UC-08 `SubscriptionConformance`, and UC-10, the last use
case built, `PortalAndPriceConformance` and `BillingResultConformance`. All seven are derived, and no check of
the package's own stands in for one of the kit's. Every check of every suite also fails when the provider
logged an id, a reference, a key, a secret or a webhook body.

`PaddleFixture` holds the capability declaration (NFR-07). It declares that Paddle takes no idempotency
keys (BR-26): the kit checks that a missing or over-long key is refused, and does not expect a key to
reach the stub. It declares one currency, the one `PaddleStub` lists its prices in: a Paddle price is
reported with the one amount of its `unit_price` (FR-PR-04), so the kit looks for that one currency in
every price.

## 4. Test project layout

The test project mirrors the package, one test class per production class, named `<Class>Tests`.
Heimdall's classes keep their names; only the namespace changes. What the conformance kit needs, its
suites and the fixture, is in `Conformance/`.

```
src/
├── ArturRios.Billing.Paddle.sln
└── ArturRios.Billing.Paddle.csproj
    ├── PaddleBillingProvider.cs
    ├── PaddleBillingRegistration.cs
    ├── PaddleClient.cs
    ├── PaddleOptions.cs
    ├── PaddleRegistrationOptions.cs
    ├── PaddleSignature.cs
    └── PaddleWebhookReader.cs
tests/
└── ArturRios.Billing.Paddle.Tests.csproj
    ├── PaddleBillingProviderTests.cs
    ├── PaddleClientTests.cs
    ├── PaddleHttpLoggingTests.cs
    ├── PaddleOptionsTests.cs
    ├── PaddleRegistrationTests.cs
    ├── PaddleSignatureTests.cs
    ├── PaddleWebhookEndToEndTests.cs
    ├── PaddleWebhookReaderTests.cs
    ├── Conformance/
    │   ├── PaddleConformanceTests.cs
    │   └── PaddleFixture.cs
    └── Support/
        ├── PaddleEvents.cs
        ├── PaddleSettings.cs
        └── PaddleStub.cs
```

## 5. Naming & structure

Every test is named with the **Given-When-Then** pattern:

```
GivenATransactionThatIsPaid_WhenTheCheckoutIsCanceled_ThenItAnswersAlreadyPaid
```

Every test class carries its category, and every test body follows the Given/When/Then shape:

```csharp
[Trait("Category", "Unit")]
public class PaddleBillingProviderTests
{
    [Fact]
    public async Task GivenAHostedStyle_WhenACheckoutStarts_ThenItIsRejectedWithoutCallingPaddle()
    {
        // Given: a provider over a stub that records every request
        using var stub = PaddleStub.Start();
        var provider = stub.Provider();
        var request = CheckoutRequest.ForSubscription("starter", BillingCycles.Monthly, "order-1",
            CheckoutStyles.Hosted);

        // When
        var result = await provider.CreateCheckoutAsync(request, "checkout-key-1",
            TestContext.Current.CancellationToken);

        // Then
        Assert.Equal(BillingOutcomes.Rejected, result.Outcome);
        Assert.Equal(BillingErrorCodes.StyleNotSupported, result.ErrorCode);
        Assert.Empty(stub.Requests);
    }
}
```

## 6. Unit testing standard

### 6.1 Scope of a unit test

One test exercises one operation of one class against one stubbed answer or one input. It never
reaches the network, the system clock or an environment variable: settings come from an in-memory
reader, time from the `now` the test passes.

### 6.2 Test doubles

- `PaddleStub` answers Paddle's API: it serves the canned answer a test programs and records every
  request, so a test can assert what was sent — and that nothing was sent.
- `PaddleEvents` holds Paddle's sample webhook payloads, signed by the test with a known secret.
- `PaddleStub` also implements the conformance kit's stub interface, so the kit programs it in neutral
  terms.
- A log capture records every log line for `PaddleHttpLoggingTests`.
- No mocking library is introduced; the stub and the capture are the only doubles.

### 6.3 Coverage per unit

For each operation, test:

- the happy path, asserting both the answer and the request Paddle received (path, method, body);
- each library refusal (`billing.` codes) and that Paddle was not called;
- a 4xx with an error code (Rejected with that code) and without one;
- a 5xx, a timeout and a network failure (Unavailable);
- a 2xx the operation cannot read (Unavailable);
- every status the operation maps, and one it does not;
- that no log line carries an id, a reference, the key, the secret or a body.

For the webhook reader and signature: a valid signature, a wrong one, several `h1` values, a missing or
unparsable header, a header name in another case, `ts` exactly at and just beyond 5 minutes on either
side of `now`, an unreadable body, a valid, missing and wrong proof, and each event kind.

## 7. Functional testing standard

### 7.1 Scope

`PaddleWebhookEndToEndTests` exercises the whole path of a webhook: an HTTP `POST` with Paddle's
headers and raw body reaches a minimal ASP.NET Core endpoint on a test host, which passes the headers,
body and a fixed `now` to `ReadWebhook` and returns what it read. It replaces Heimdall's version,
which needed Heimdall's web host.

### 7.2 External dependencies

The host is an in-process ASP.NET Core test server; Paddle is represented only by signed sample
payloads. No container, sandbox or network is used.

### 7.3 Coverage per entry point

The main flow of UC-11 and each of its `AF-xx`: an authentic subscription event, an authentic
one-off purchase, an invalid signature, a stale timestamp, an unreadable body, a missing proof, and an
unmapped price. Each asserts the reading the endpoint returned.

## 8. Per-use-case workflow

Apply this every time:

1. Read the use case's main flow and every `AF-xx`.
2. Write the failing tests for them, in the classes of §3, named Given-When-Then.
3. Implement until they pass.
4. Derive in `PaddleConformanceTests` each kit suite the use case completes. Until a suite can be
   derived, cover the use case's part of the contract with checks of its own there, over the kit's
   `ConformanceSuite<PaddleFixture>.CheckAsync`, and remove each once a derived suite covers it.
5. Run the whole suite, both categories, and fix until green.
6. Confirm every test carries a `Category` trait and none is skipped.

## 9. Running the suites

```bash
dotnet test src/ArturRios.Billing.Paddle.sln
```

| Suite | Command |
| --- | --- |
| Unit | `dotnet test src/ArturRios.Billing.Paddle.sln --filter "Category=Unit"` |
| Functional | `dotnet test src/ArturRios.Billing.Paddle.sln --filter "Category=Functional"` |
| CI, as Jenkins runs it | `ci/test.sh`, then `ci/coverage.sh` |

Categories are separated by the `[Trait("Category", …)]` on every test class. `ci/test.sh` fails when
a test carries neither `Unit` nor `Functional`; `ci/coverage.sh` runs every test once with coverage
and fails when any test is skipped. There is no coverage threshold: every test must run and pass.
