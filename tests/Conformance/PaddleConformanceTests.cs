using ArturRios.Billing.Testing;

namespace ArturRios.Billing.Paddle.Tests.Conformance;

/// <summary>
///     The conformance kit's suites for Paddle. Each suite is derived here once, over <see cref="PaddleFixture" />, with
///     nothing overridden and no check left out, in the use case after which everything the suite calls exists; xUnit
///     runs every check a derived class inherits.
/// </summary>
/// <remarks>
///     Until a suite can be derived, the use cases it waits for cover their part of the contract with checks of their
///     own, over the kit's <c>CheckAsync</c>: the provider is built from the fixture for each check, every request must
///     reach the stub, and no log line may carry an id, a reference, a key or a secret. Each class of such checks
///     names the suite that replaces it, and is deleted when that suite is derived.
/// </remarks>
public static class PaddleConformanceTests
{
    /// <summary>
    ///     UC-01: the settings are read under the app's prefix, a missing one fails registration by name, no failure
    ///     shows a value, registering calls nothing, and the provider's name is a path segment.
    /// </summary>
    public sealed class Settings : SettingsConformance<PaddleFixture>;

    /// <summary>
    ///     UC-02's part of the checkout suite. <c>CheckoutConformance&lt;PaddleFixture&gt;</c> also reads and cancels a
    ///     checkout, so UC-04 derives it and deletes this class.
    /// </summary>
    public sealed class StartingACheckout : ConformanceSuite<PaddleFixture>
    {
        [Fact]
        public Task GivenTheDeclaredEmbeddedStyle_WhenTheKitStartsACheckout_ThenTheSessionCarriesAUrl() =>
            CheckAsync(async check =>
            {
                Assert.Equal(CheckoutStyles.Embedded, Assert.Single(check.Capabilities.Styles));

                foreach (var request in new[] { Subscription(check), Purchase(check) })
                {
                    check.Stub.Answer(ProviderOperations.CreateCheckout, StubAnswer.Ok());

                    var result = await StartAsync(check, request);

                    Assert.Equal(BillingOutcomes.Ok, result.Outcome);
                    Assert.Equal(CheckoutStyles.Embedded, result.Value!.Style);
                    Assert.NotNull(result.Value.Url);
                }

                Assert.Equal(2, check.Stub.Calls.Count);
            });

        [Fact]
        public Task GivenTheUndeclaredHostedStyle_WhenTheKitStartsACheckout_ThenItIsRejectedBeforeAnyStubCall() =>
            CheckAsync(check => RefusedBeforeAnyStubCallAsync(check,
                Subscription(check) with { Style = CheckoutStyles.Hosted }, BillingErrorCodes.StyleNotSupported));

        [Fact]
        public Task GivenACouponTheCouponMapLacks_WhenTheKitStartsACheckout_ThenItIsRejectedBeforeAnyStubCall() =>
            CheckAsync(check => RefusedBeforeAnyStubCallAsync(check,
                Subscription(check) with { CouponCode = "kit-coupon-of-no-map" }, BillingErrorCodes.UnknownCoupon));

        [Fact]
        public Task GivenAReferenceOf201Characters_WhenTheKitStartsACheckout_ThenItIsRejectedBeforeAnyStubCall() =>
            CheckAsync(check => RefusedBeforeAnyStubCallAsync(check,
                Subscription(check) with
                {
                    Reference = Reference(check).PadRight(CheckoutRequestValidator.MaxReferenceLength + 1, 'r')
                }, BillingErrorCodes.ReferenceTooLong));

        [Fact]
        public Task GivenAQuantityOfZero_WhenTheKitStartsACheckout_ThenItIsRejectedBeforeAnyStubCall() =>
            CheckAsync(check => RefusedBeforeAnyStubCallAsync(check, Subscription(check) with { Quantity = 0 },
                BillingErrorCodes.QuantityInvalid));

        [Fact]
        public Task GivenCodesThePriceMapLacks_WhenTheKitStartsACheckout_ThenTheyAreRejectedBeforeAnyStubCall() =>
            CheckAsync(async check =>
            {
                await RefusedBeforeAnyStubCallAsync(check, Subscription(check) with { Code = "kit-plan-of-no-map" },
                    BillingErrorCodes.UnknownPlan);
                await RefusedBeforeAnyStubCallAsync(check, Purchase(check) with { Code = "kit-product-of-no-map" },
                    BillingErrorCodes.UnknownProduct);
            });

        [Fact]
        public Task GivenAMalformedCustomerEmail_WhenTheKitStartsACheckout_ThenItIsRejectedBeforeAnyStubCall() =>
            CheckAsync(check => RefusedBeforeAnyStubCallAsync(check,
                Subscription(check) with { CustomerEmail = "kit-mailbox-with-no-at" }, BillingErrorCodes.EmailInvalid));

        [Fact]
        public Task GivenACustomerEmailAndNoCustomerId_WhenTheKitStartsACheckout_ThenTheEmailReachesTheStub() =>
            CheckAsync(async check =>
            {
                const string email = "kit-mailbox@kit.example";
                check.Stub.Answer(ProviderOperations.CreateCheckout, StubAnswer.Ok());

                var result = await StartAsync(check, Subscription(check) with { CustomerEmail = email });

                Assert.Equal(BillingOutcomes.Ok, result.Outcome);
                Assert.NotEmpty(check.Stub.Calls);
                Assert.All(check.Stub.Calls, call =>
                    Assert.Equal((ProviderOperations.CreateCheckout, email), (call.Operation, call.CustomerEmail)));
            });
    }

    /// <summary>
    ///     UC-03's part of the checkout suite: a checkout's status maps to its declared neutral state, and one the
    ///     declaration does not list is never guessed. UC-04 derives <c>CheckoutConformance&lt;PaddleFixture&gt;</c>
    ///     and deletes this class with <see cref="StartingACheckout" />.
    /// </summary>
    public sealed class ReadingACheckoutsState : ConformanceSuite<PaddleFixture>
    {
        [Fact]
        public Task GivenEveryDeclaredCheckoutStatus_WhenTheKitReadsACheckout_ThenItMapsToItsDeclaredState() =>
            CheckAsync(async check =>
            {
                Assert.Equal(["draft", "ready", "billed", "paid", "completed", "past_due", "canceled"],
                    check.Capabilities.CheckoutStatuses.Select(status => status.RawStatus));

                foreach (var status in check.Capabilities.CheckoutStatuses)
                {
                    check.Stub.Answer(ProviderOperations.GetCheckoutState, StubAnswer.Status(status.RawStatus));

                    var result = await ReadAsync(check);

                    Assert.Equal(BillingOutcomes.Ok, result.Outcome);
                    Assert.Equal((status.State, status.RawStatus), (result.Value!.State, result.Value.RawStatus));
                }

                Assert.Equal(Enumerable.Repeat(ProviderOperations.GetCheckoutState, 7),
                    check.Stub.Calls.Select(call => call.Operation));
            });

        [Fact]
        public Task GivenAStatusTheDeclarationDoesNotList_WhenTheKitReadsACheckout_ThenItIsUnavailable() =>
            CheckAsync(async check =>
            {
                var undeclared = $"kit_status_{check.Sentinels.Tag}";
                Assert.DoesNotContain(check.Capabilities.CheckoutStatuses, status => status.RawStatus == undeclared);
                check.Stub.Answer(ProviderOperations.GetCheckoutState, StubAnswer.Status(undeclared));

                var result = await ReadAsync(check);

                Assert.Equal(BillingOutcomes.Unavailable, result.Outcome);
                Assert.Equal(ProviderOperations.GetCheckoutState, Assert.Single(check.Stub.Calls).Operation);
            });
    }

    /// <summary>
    ///     UC-02's part of the reference proof suite. <c>ReferenceProofConformance&lt;PaddleFixture&gt;</c> also reads
    ///     signed events, so UC-11 derives it and deletes this class.
    /// </summary>
    public sealed class ProvingACheckoutsReference : ConformanceSuite<PaddleFixture>
    {
        [Fact]
        public Task GivenASubscriptionAndAPurchase_WhenTheKitStartsEach_ThenItsReferenceReachesTheStubWithAProof() =>
            CheckAsync(async check =>
            {
                foreach (var request in new[] { Subscription(check), Purchase(check) })
                {
                    check.Stub.Answer(ProviderOperations.CreateCheckout, StubAnswer.Ok());
                    var mark = check.Stub.Calls.Count;

                    await StartAsync(check, request);

                    var call = Assert.Single(check.Stub.Calls.Skip(mark));
                    Assert.Equal(request.Reference, call.Reference);
                    Assert.True(ReferenceProof.Verifies(call.Reference, call.Proof, check.Fixture.WebhookSecret));
                }
            });
    }

    /// <summary>
    ///     UC-02's and UC-03's part of the result suite. <c>BillingResultConformance&lt;PaddleFixture&gt;</c> calls
    ///     all nine operations, so UC-10 derives it and deletes this class.
    /// </summary>
    public sealed class AnsweringACheckout : ConformanceSuite<PaddleFixture>
    {
        [Fact]
        public Task GivenTheStubRefusesWithACode_WhenTheKitStartsACheckout_ThenItIsRejectedWithThatCode() =>
            CheckAsync(async check =>
            {
                var code = $"kit_refused_{check.Sentinels.Tag}";
                check.Stub.Answer(ProviderOperations.CreateCheckout, StubAnswer.ClientError(code));

                var result = await StartAsync(check, Subscription(check));

                Assert.Equal((BillingOutcomes.Rejected, code), (result.Outcome, result.ErrorCode));
            });

        [Fact]
        public Task GivenTheStubFailsInEveryWay_WhenTheKitStartsACheckout_ThenItIsUnavailableAndNeverThrows() =>
            CheckAsync(async check =>
            {
                StubAnswer[] failures =
                [
                    StubAnswer.ServerError(), StubAnswer.Timeout(), StubAnswer.NetworkFailure(),
                    StubAnswer.NotWhatWasAsked()
                ];

                foreach (var failure in failures)
                {
                    check.Stub.Answer(ProviderOperations.CreateCheckout, failure);

                    var result = await StartAsync(check, Subscription(check));

                    Assert.Equal(BillingOutcomes.Unavailable, result.Outcome);
                }
            });

        [Fact]
        public Task GivenAMissingOrOverLongKey_WhenTheKitStartsACheckout_ThenItIsRejectedBeforeAnyStubCall() =>
            CheckAsync(async check =>
            {
                var tooLong = check.Sentinels.Next(SentinelKinds.Key).PadRight(IdempotencyKeys.MaxLength + 1, 'k');

                var missing = await check.Provider.CreateCheckoutAsync(Subscription(check), "",
                    check.CancellationToken);
                var overLong = await check.Provider.CreateCheckoutAsync(Subscription(check), tooLong,
                    check.CancellationToken);

                Assert.Equal((BillingOutcomes.Rejected, BillingErrorCodes.IdempotencyKeyMissing),
                    (missing.Outcome, missing.ErrorCode));
                Assert.Equal((BillingOutcomes.Rejected, BillingErrorCodes.IdempotencyKeyTooLong),
                    (overLong.Outcome, overLong.ErrorCode));
                Assert.Empty(check.Stub.Calls);
            });

        [Fact]
        public Task GivenPaddleTakesNoIdempotencyKey_WhenTheKitStartsACheckout_ThenNoKeyReachesTheStub() =>
            CheckAsync(async check =>
            {
                Assert.False(check.Capabilities.TakesIdempotencyKeys);
                check.Stub.Answer(ProviderOperations.CreateCheckout, StubAnswer.Ok());

                await StartAsync(check, Subscription(check));

                Assert.Null(Assert.Single(check.Stub.Calls).IdempotencyKey);
            });

        [Fact]
        public Task GivenTheStubAnswersOk_WhenTheKitReadsACheckout_ThenItIsOkWithADeclaredStatus() =>
            CheckAsync(async check =>
            {
                check.Stub.Answer(ProviderOperations.GetCheckoutState, StubAnswer.Ok());

                var result = await ReadAsync(check);

                Assert.Equal(BillingOutcomes.Ok, result.Outcome);
                Assert.Contains(check.Capabilities.CheckoutStatuses, status =>
                    (status.State, status.RawStatus) == (result.Value!.State, result.Value.RawStatus));
            });

        [Fact]
        public Task GivenTheStubRefusesWithACode_WhenTheKitReadsACheckout_ThenItIsRejectedWithThatCode() =>
            CheckAsync(async check =>
            {
                var code = $"kit_refused_{check.Sentinels.Tag}";
                check.Stub.Answer(ProviderOperations.GetCheckoutState, StubAnswer.ClientError(code));

                var result = await ReadAsync(check);

                Assert.Equal((BillingOutcomes.Rejected, code), (result.Outcome, result.ErrorCode));
            });

        [Fact]
        public Task GivenTheStubFailsInEveryWay_WhenTheKitReadsACheckout_ThenItIsUnavailableAndNeverThrows() =>
            CheckAsync(async check =>
            {
                StubAnswer[] failures =
                [
                    StubAnswer.ServerError(), StubAnswer.Timeout(), StubAnswer.NetworkFailure(),
                    StubAnswer.NotWhatWasAsked()
                ];

                foreach (var failure in failures)
                {
                    check.Stub.Answer(ProviderOperations.GetCheckoutState, failure);

                    var result = await ReadAsync(check);

                    Assert.Equal(BillingOutcomes.Unavailable, result.Outcome);
                }
            });
    }

    // The checkouts the kit opens: a subscription to the catalog plan, monthly, and a one-off purchase of the catalog
    // product, each for one unit, with a reference of the check's own, which no log line may carry.
    private static CheckoutRequest Subscription(CheckContext check) => CheckoutRequest.ForSubscription(
        check.Catalog.PlanCode, check.Catalog.PlanCycles[0], Reference(check), CheckoutStyles.Embedded);

    private static CheckoutRequest Purchase(CheckContext check) => CheckoutRequest.ForPurchase(
        check.Catalog.ProductCode, Reference(check), CheckoutStyles.Embedded);

    private static string Reference(CheckContext check) => check.Sentinels.Next(SentinelKinds.Reference);

    private static Task<BillingResult<CheckoutSession>> StartAsync(CheckContext check, CheckoutRequest request) =>
        check.Provider.CreateCheckoutAsync(request, check.Sentinels.Next(SentinelKinds.Key), check.CancellationToken);

    // A read of a checkout the stub was never told of, under an id of the check's own, which no log line may carry.
    private static Task<BillingResult<CheckoutStatus>> ReadAsync(CheckContext check) =>
        check.Provider.GetCheckoutStateAsync(check.Sentinels.Next(SentinelKinds.CheckoutId), check.CancellationToken);

    private static async Task RefusedBeforeAnyStubCallAsync(CheckContext check, CheckoutRequest request, string code)
    {
        var result = await StartAsync(check, request);

        Assert.Equal((BillingOutcomes.Rejected, code), (result.Outcome, result.ErrorCode));
        Assert.Empty(check.Stub.Calls);
    }
}
