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
    ///     UC-02 to UC-04: a checkout opens in the embedded style, the declared one, and the hosted style is refused;
    ///     the library's refusals are answered before any call; a customer's email reaches Paddle; every transaction
    ///     status maps to its declared state and no other is guessed; and a cancel ends Canceled for an open
    ///     checkout and AlreadyPaid for a paid one. The checks for a provider that cannot cancel a checkout, and for
    ///     an expired checkout, are moot by the declaration: Paddle cancels a transaction, and expires none.
    /// </summary>
    public sealed class Checkout : CheckoutConformance<PaddleFixture>;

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
    ///     UC-02's, UC-03's and UC-04's part of the result suite. <c>BillingResultConformance&lt;PaddleFixture&gt;</c>
    ///     calls all nine operations, so UC-10 derives it and deletes this class.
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

        [Fact]
        public Task GivenTheStubAnswersOk_WhenTheKitCancelsACheckout_ThenItIsOkWithACancellation() =>
            CheckAsync(async check =>
            {
                Assert.True(check.Capabilities.CanCancelCheckout);
                check.Stub.Answer(ProviderOperations.CancelCheckout, StubAnswer.Ok());

                var result = await CancelAsync(check);

                Assert.Equal(BillingOutcomes.Ok, result.Outcome);
                Assert.Equal(CheckoutCancellationStates.Canceled, result.Value!.State);
                Assert.NotEmpty(check.Stub.Calls);
                Assert.All(check.Stub.Calls, call => Assert.Equal(ProviderOperations.CancelCheckout, call.Operation));
            });

        [Fact]
        public Task GivenTheStubRefusesWithACode_WhenTheKitCancelsACheckout_ThenItIsRejectedWithThatCode() =>
            CheckAsync(async check =>
            {
                var code = $"kit_refused_{check.Sentinels.Tag}";
                check.Stub.Answer(ProviderOperations.CancelCheckout, StubAnswer.ClientError(code));

                var result = await CancelAsync(check);

                Assert.Equal((BillingOutcomes.Rejected, code), (result.Outcome, result.ErrorCode));
            });

        [Fact]
        public Task GivenTheStubFailsInEveryWay_WhenTheKitCancelsACheckout_ThenItIsUnavailableAndNeverThrows() =>
            CheckAsync(async check =>
            {
                StubAnswer[] failures =
                [
                    StubAnswer.ServerError(), StubAnswer.Timeout(), StubAnswer.NetworkFailure(),
                    StubAnswer.NotWhatWasAsked()
                ];

                foreach (var failure in failures)
                {
                    check.Stub.Answer(ProviderOperations.CancelCheckout, failure);

                    var result = await CancelAsync(check);

                    Assert.Equal(BillingOutcomes.Unavailable, result.Outcome);
                }
            });

        [Fact]
        public Task GivenAMissingOrOverLongKey_WhenTheKitCancelsACheckout_ThenItIsRejectedBeforeAnyStubCall() =>
            CheckAsync(async check =>
            {
                var id = check.Sentinels.Next(SentinelKinds.CheckoutId);
                var tooLong = check.Sentinels.Next(SentinelKinds.Key).PadRight(IdempotencyKeys.MaxLength + 1, 'k');

                var missing = await check.Provider.CancelCheckoutAsync(id, "", check.CancellationToken);
                var overLong = await check.Provider.CancelCheckoutAsync(id, tooLong, check.CancellationToken);

                Assert.Equal((BillingOutcomes.Rejected, BillingErrorCodes.IdempotencyKeyMissing),
                    (missing.Outcome, missing.ErrorCode));
                Assert.Equal((BillingOutcomes.Rejected, BillingErrorCodes.IdempotencyKeyTooLong),
                    (overLong.Outcome, overLong.ErrorCode));
                Assert.Empty(check.Stub.Calls);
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

    // A cancel of a checkout the stub was never told of, under an id and a key of the check's own, which no log line
    // may carry.
    private static Task<BillingResult<CheckoutCancellation>> CancelAsync(CheckContext check) =>
        check.Provider.CancelCheckoutAsync(check.Sentinels.Next(SentinelKinds.CheckoutId),
            check.Sentinels.Next(SentinelKinds.Key), check.CancellationToken);
}
