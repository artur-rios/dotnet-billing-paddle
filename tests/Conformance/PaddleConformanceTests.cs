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
    ///     UC-11: a webhook is read only when its <c>Paddle-Signature</c> verifies under the provider's own secret,
    ///     against the <c>now</c> the caller passes and within the declared five minutes, at their edges; a signed
    ///     body that is no event of Paddle's is Unreadable; the header is found under a name in any case; and reading
    ///     never throws, whatever the body and the headers.
    /// </summary>
    public sealed class Webhook : WebhookConformance<PaddleFixture>;

    /// <summary>
    ///     UC-02 and UC-11: a checkout, for a subscription and for a one-off purchase, reaches Paddle with its
    ///     reference and a proof the library verifies; a signed event reports its reference only with a valid proof,
    ///     and none for a missing, malformed or wrong one; and a provider registered with other reference proof
    ///     options signs and verifies with them, under their field names.
    /// </summary>
    public sealed class ReferenceProof : ReferenceProofConformance<PaddleFixture>;

    /// <summary>
    ///     UC-05 to UC-08 and UC-11: every subscription status Paddle documents, read from a signed event, maps to its
    ///     declared state and keeps the raw status, and any other is Unknown; a price outside the price map names no
    ///     plan; a scheduled cancellation is reported with its time; only Paddle's <c>canceled</c> answers Canceled
    ///     when the app asks, and a status Paddle does not document is Unavailable; the library's own refusal of a
    ///     plan change, and of a quantity change, is answered before any call; and a cancellation reaches Paddle
    ///     with the timing asked.
    /// </summary>
    public sealed class Subscription : SubscriptionConformance<PaddleFixture>;

    /// <summary>
    ///     UC-02's to UC-09's part of the result suite, and UC-09's of the portal and price suite.
    ///     <c>BillingResultConformance&lt;PaddleFixture&gt;</c> calls all nine operations, and
    ///     <c>PortalAndPriceConformance&lt;PaddleFixture&gt;</c> reads the prices too, so UC-10 derives both and
    ///     deletes this class.
    /// </summary>
    public sealed class AnsweringACheckout : ConformanceSuite<PaddleFixture>
    {
        [Fact]
        public Task GivenTheStubRefusesWithACode_WhenTheKitStartsACheckout_ThenItIsRejectedWithThatCode() =>
            CheckAsync(async check =>
            {
                var code = $"kit_refused_{check.Sentinels.Tag}";
                check.Stub.Answer(ProviderOperations.CreateCheckout, StubAnswer.ClientError(code));

                var result = await StartAsync(check, PlanCheckout(check));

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

                    var result = await StartAsync(check, PlanCheckout(check));

                    Assert.Equal(BillingOutcomes.Unavailable, result.Outcome);
                }
            });

        [Fact]
        public Task GivenAMissingOrOverLongKey_WhenTheKitStartsACheckout_ThenItIsRejectedBeforeAnyStubCall() =>
            CheckAsync(async check =>
            {
                var tooLong = check.Sentinels.Next(SentinelKinds.Key).PadRight(IdempotencyKeys.MaxLength + 1, 'k');

                var missing = await check.Provider.CreateCheckoutAsync(PlanCheckout(check), "",
                    check.CancellationToken);
                var overLong = await check.Provider.CreateCheckoutAsync(PlanCheckout(check), tooLong,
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

                await StartAsync(check, PlanCheckout(check));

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

        [Fact]
        public Task GivenTheStubAnswersOk_WhenTheKitChangesAPlan_ThenItIsOkWithTrue() =>
            CheckAsync(async check =>
            {
                check.Stub.Answer(ProviderOperations.ChangePlan, StubAnswer.Ok());

                var result = await ChangePlanAsync(check);

                Assert.Equal((BillingOutcomes.Ok, true), (result.Outcome, result.Value));
                Assert.NotEmpty(check.Stub.Calls);
                Assert.All(check.Stub.Calls, call => Assert.Equal(new StubCall(ProviderOperations.ChangePlan), call));
            });

        [Fact]
        public Task GivenTheStubRefusesWithACode_WhenTheKitChangesAPlan_ThenItIsRejectedWithThatCode() =>
            CheckAsync(async check =>
            {
                var code = $"kit_refused_{check.Sentinels.Tag}";
                check.Stub.Answer(ProviderOperations.ChangePlan, StubAnswer.ClientError(code));

                var result = await ChangePlanAsync(check);

                Assert.Equal((BillingOutcomes.Rejected, code), (result.Outcome, result.ErrorCode));
            });

        [Fact]
        public Task GivenTheStubFailsInEveryWay_WhenTheKitChangesAPlan_ThenItIsUnavailableAndNeverThrows() =>
            CheckAsync(async check =>
            {
                StubAnswer[] failures =
                [
                    StubAnswer.ServerError(), StubAnswer.Timeout(), StubAnswer.NetworkFailure(),
                    StubAnswer.NotWhatWasAsked()
                ];

                foreach (var failure in failures)
                {
                    check.Stub.Answer(ProviderOperations.ChangePlan, failure);

                    var result = await ChangePlanAsync(check);

                    Assert.Equal(BillingOutcomes.Unavailable, result.Outcome);
                }
            });

        [Fact]
        public Task GivenAMissingOrOverLongKey_WhenTheKitChangesAPlan_ThenItIsRejectedBeforeAnyStubCall() =>
            CheckAsync(async check =>
            {
                var id = check.Sentinels.Next(SentinelKinds.SubscriptionId);
                var tooLong = check.Sentinels.Next(SentinelKinds.Key).PadRight(IdempotencyKeys.MaxLength + 1, 'k');

                var missing = await check.Provider.ChangePlanAsync(id, check.Catalog.PlanCode,
                    check.Catalog.PlanCycles[0], "", check.CancellationToken);
                var overLong = await check.Provider.ChangePlanAsync(id, check.Catalog.PlanCode,
                    check.Catalog.PlanCycles[0], tooLong, check.CancellationToken);

                Assert.Equal((BillingOutcomes.Rejected, BillingErrorCodes.IdempotencyKeyMissing),
                    (missing.Outcome, missing.ErrorCode));
                Assert.Equal((BillingOutcomes.Rejected, BillingErrorCodes.IdempotencyKeyTooLong),
                    (overLong.Outcome, overLong.ErrorCode));
                Assert.Empty(check.Stub.Calls);
            });

        [Fact]
        public Task GivenTheStubAnswersOk_WhenTheKitChangesAQuantity_ThenItIsOkWithTrue() =>
            CheckAsync(async check =>
            {
                check.Stub.Answer(ProviderOperations.ChangeQuantity, StubAnswer.Ok());

                var result = await ChangeQuantityAsync(check);

                Assert.Equal((BillingOutcomes.Ok, true), (result.Outcome, result.Value));
                Assert.NotEmpty(check.Stub.Calls);
                Assert.All(check.Stub.Calls,
                    call => Assert.Equal(new StubCall(ProviderOperations.ChangeQuantity), call));
            });

        [Fact]
        public Task GivenTheStubRefusesWithACode_WhenTheKitChangesAQuantity_ThenItIsRejectedWithThatCode() =>
            CheckAsync(async check =>
            {
                var code = $"kit_refused_{check.Sentinels.Tag}";
                check.Stub.Answer(ProviderOperations.ChangeQuantity, StubAnswer.ClientError(code));

                var result = await ChangeQuantityAsync(check);

                Assert.Equal((BillingOutcomes.Rejected, code), (result.Outcome, result.ErrorCode));
            });

        [Fact]
        public Task GivenTheStubFailsInEveryWay_WhenTheKitChangesAQuantity_ThenItIsUnavailableAndNeverThrows() =>
            CheckAsync(async check =>
            {
                StubAnswer[] failures =
                [
                    StubAnswer.ServerError(), StubAnswer.Timeout(), StubAnswer.NetworkFailure(),
                    StubAnswer.NotWhatWasAsked()
                ];

                foreach (var failure in failures)
                {
                    check.Stub.Answer(ProviderOperations.ChangeQuantity, failure);

                    var result = await ChangeQuantityAsync(check);

                    Assert.Equal(BillingOutcomes.Unavailable, result.Outcome);
                }
            });

        [Fact]
        public Task GivenAMissingOrOverLongKey_WhenTheKitChangesAQuantity_ThenItIsRejectedBeforeAnyStubCall() =>
            CheckAsync(async check =>
            {
                var id = check.Sentinels.Next(SentinelKinds.SubscriptionId);
                var tooLong = check.Sentinels.Next(SentinelKinds.Key).PadRight(IdempotencyKeys.MaxLength + 1, 'k');

                var missing = await check.Provider.ChangeQuantityAsync(id, 2, "", check.CancellationToken);
                var overLong = await check.Provider.ChangeQuantityAsync(id, 2, tooLong, check.CancellationToken);

                Assert.Equal((BillingOutcomes.Rejected, BillingErrorCodes.IdempotencyKeyMissing),
                    (missing.Outcome, missing.ErrorCode));
                Assert.Equal((BillingOutcomes.Rejected, BillingErrorCodes.IdempotencyKeyTooLong),
                    (overLong.Outcome, overLong.ErrorCode));
                Assert.Empty(check.Stub.Calls);
            });

        [Fact]
        public Task GivenTheStubAnswersOk_WhenTheKitCancelsASubscription_ThenItIsOkWithTrue() =>
            CheckAsync(async check =>
            {
                check.Stub.Answer(ProviderOperations.CancelSubscription, StubAnswer.Ok());

                var result = await CancelSubscriptionAsync(check);

                Assert.Equal((BillingOutcomes.Ok, true), (result.Outcome, result.Value));
                Assert.Equal(
                    new StubCall(ProviderOperations.CancelSubscription)
                    {
                        CancellationTiming = SubscriptionCancellationTimings.Immediately
                    }, Assert.Single(check.Stub.Calls));
            });

        [Fact]
        public Task GivenTheStubRefusesWithACode_WhenTheKitCancelsASubscription_ThenItIsRejectedWithThatCode() =>
            CheckAsync(async check =>
            {
                var code = $"kit_refused_{check.Sentinels.Tag}";
                check.Stub.Answer(ProviderOperations.CancelSubscription, StubAnswer.ClientError(code));

                var result = await CancelSubscriptionAsync(check);

                Assert.Equal((BillingOutcomes.Rejected, code), (result.Outcome, result.ErrorCode));
            });

        [Fact]
        public Task GivenTheStubFailsInEveryWay_WhenTheKitCancelsASubscription_ThenItIsUnavailableAndNeverThrows() =>
            CheckAsync(async check =>
            {
                StubAnswer[] failures =
                [
                    StubAnswer.ServerError(), StubAnswer.Timeout(), StubAnswer.NetworkFailure(),
                    StubAnswer.NotWhatWasAsked()
                ];

                foreach (var failure in failures)
                {
                    check.Stub.Answer(ProviderOperations.CancelSubscription, failure);

                    var result = await CancelSubscriptionAsync(check);

                    Assert.Equal(BillingOutcomes.Unavailable, result.Outcome);
                }
            });

        [Fact]
        public Task GivenAMissingOrOverLongKey_WhenTheKitCancelsASubscription_ThenItIsRejectedBeforeAnyStubCall() =>
            CheckAsync(async check =>
            {
                var id = check.Sentinels.Next(SentinelKinds.SubscriptionId);
                var tooLong = check.Sentinels.Next(SentinelKinds.Key).PadRight(IdempotencyKeys.MaxLength + 1, 'k');

                var missing = await check.Provider.CancelSubscriptionAsync(id,
                    SubscriptionCancellationTimings.Immediately, "", check.CancellationToken);
                var overLong = await check.Provider.CancelSubscriptionAsync(id,
                    SubscriptionCancellationTimings.Immediately, tooLong, check.CancellationToken);

                Assert.Equal((BillingOutcomes.Rejected, BillingErrorCodes.IdempotencyKeyMissing),
                    (missing.Outcome, missing.ErrorCode));
                Assert.Equal((BillingOutcomes.Rejected, BillingErrorCodes.IdempotencyKeyTooLong),
                    (overLong.Outcome, overLong.ErrorCode));
                Assert.Empty(check.Stub.Calls);
            });

        [Fact]
        public Task GivenTheStubAnswersOk_WhenTheKitReadsASubscription_ThenItIsOkWithCanceledOrNotCanceled() =>
            CheckAsync(async check =>
            {
                check.Stub.Answer(ProviderOperations.GetSubscriptionState, StubAnswer.Ok());

                var result = await ReadSubscriptionAsync(check);

                Assert.Equal(BillingOutcomes.Ok, result.Outcome);
                Assert.True(Enum.IsDefined(result.Value));
                Assert.Equal(new StubCall(ProviderOperations.GetSubscriptionState), Assert.Single(check.Stub.Calls));
            });

        [Fact]
        public Task GivenTheStubRefusesWithACode_WhenTheKitReadsASubscription_ThenItIsUnavailableNotRejected() =>
            CheckAsync(async check =>
            {
                // Core BR-13: a subscription that cannot be read is never reported as refused, nor as canceled.
                check.Stub.Answer(ProviderOperations.GetSubscriptionState,
                    StubAnswer.ClientError($"kit_refused_{check.Sentinels.Tag}"));

                var result = await ReadSubscriptionAsync(check);

                Assert.Equal((BillingOutcomes.Unavailable, null), (result.Outcome, result.ErrorCode));
                Assert.Equal(new StubCall(ProviderOperations.GetSubscriptionState), Assert.Single(check.Stub.Calls));
            });

        [Fact]
        public Task GivenTheStubFailsInEveryWay_WhenTheKitReadsASubscription_ThenItIsUnavailableAndNeverThrows() =>
            CheckAsync(async check =>
            {
                StubAnswer[] failures =
                [
                    StubAnswer.ServerError(), StubAnswer.Timeout(), StubAnswer.NetworkFailure(),
                    StubAnswer.NotWhatWasAsked()
                ];

                foreach (var failure in failures)
                {
                    check.Stub.Answer(ProviderOperations.GetSubscriptionState, failure);

                    var result = await ReadSubscriptionAsync(check);

                    Assert.Equal(BillingOutcomes.Unavailable, result.Outcome);
                }
            });

        [Fact]
        public Task GivenTheStubAnswersOk_WhenTheKitOpensThePortal_ThenItIsOkWithAnAbsoluteAddress() =>
            CheckAsync(async check =>
            {
                check.Stub.Answer(ProviderOperations.CreatePortalSession, StubAnswer.Ok());

                var result = await OpenPortalAsync(check);

                Assert.Equal(BillingOutcomes.Ok, result.Outcome);
                Assert.True(result.Value!.IsAbsoluteUri);
                Assert.Equal(new StubCall(ProviderOperations.CreatePortalSession), Assert.Single(check.Stub.Calls));
            });

        [Fact]
        public Task GivenTheStubRefusesWithACode_WhenTheKitOpensThePortal_ThenItIsRejectedWithThatCode() =>
            CheckAsync(async check =>
            {
                var code = $"kit_refused_{check.Sentinels.Tag}";
                check.Stub.Answer(ProviderOperations.CreatePortalSession, StubAnswer.ClientError(code));

                var result = await OpenPortalAsync(check);

                Assert.Equal((BillingOutcomes.Rejected, code), (result.Outcome, result.ErrorCode));
            });

        [Fact]
        public Task GivenTheStubFailsInEveryWay_WhenTheKitOpensThePortal_ThenItIsUnavailableAndNeverThrows() =>
            CheckAsync(async check =>
            {
                StubAnswer[] failures =
                [
                    StubAnswer.ServerError(), StubAnswer.Timeout(), StubAnswer.NetworkFailure(),
                    StubAnswer.NotWhatWasAsked()
                ];

                foreach (var failure in failures)
                {
                    check.Stub.Answer(ProviderOperations.CreatePortalSession, failure);

                    var result = await OpenPortalAsync(check);

                    Assert.Equal(BillingOutcomes.Unavailable, result.Outcome);
                }
            });
    }

    // The checkout the kit opens: a subscription to the catalog plan, monthly, for one unit, with a reference of the
    // check's own, which no log line may carry.
    private static CheckoutRequest PlanCheckout(CheckContext check) => CheckoutRequest.ForSubscription(
        check.Catalog.PlanCode, check.Catalog.PlanCycles[0], Reference(check), CheckoutStyles.Embedded);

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

    // A change of plan, to the catalog plan, monthly, of a subscription the stub was never told of, under an id and a
    // key of the check's own, which no log line may carry.
    private static Task<BillingResult<bool>> ChangePlanAsync(CheckContext check) =>
        check.Provider.ChangePlanAsync(check.Sentinels.Next(SentinelKinds.SubscriptionId), check.Catalog.PlanCode,
            check.Catalog.PlanCycles[0], check.Sentinels.Next(SentinelKinds.Key), check.CancellationToken);

    // A change of quantity, to two seats as the kit asks, of a subscription the stub was never told of, under an id
    // and a key of the check's own, which no log line may carry.
    private static Task<BillingResult<bool>> ChangeQuantityAsync(CheckContext check) =>
        check.Provider.ChangeQuantityAsync(check.Sentinels.Next(SentinelKinds.SubscriptionId), 2,
            check.Sentinels.Next(SentinelKinds.Key), check.CancellationToken);

    // A cancellation, at once as the kit asks, of a subscription the stub was never told of, under an id and a key of
    // the check's own, which no log line may carry.
    private static Task<BillingResult<bool>> CancelSubscriptionAsync(CheckContext check) =>
        check.Provider.CancelSubscriptionAsync(check.Sentinels.Next(SentinelKinds.SubscriptionId),
            SubscriptionCancellationTimings.Immediately, check.Sentinels.Next(SentinelKinds.Key),
            check.CancellationToken);

    // A read of whether a subscription the stub was never told of is canceled, under an id of the check's own, which
    // no log line may carry.
    private static Task<BillingResult<SubscriptionCancellationStates>> ReadSubscriptionAsync(CheckContext check) =>
        check.Provider.GetSubscriptionStateAsync(check.Sentinels.Next(SentinelKinds.SubscriptionId),
            check.CancellationToken);

    // The portal of a customer the stub was never told of, on no subscription as the kit asks, under an id of the
    // check's own, which no log line may carry.
    private static Task<BillingResult<Uri>> OpenPortalAsync(CheckContext check) =>
        check.Provider.CreatePortalSessionAsync(check.Sentinels.Next(SentinelKinds.CustomerId), null,
            check.CancellationToken);
}
