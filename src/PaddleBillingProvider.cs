namespace ArturRios.Billing.Paddle;

/// <summary>
///     Paddle behind <see cref="IBillingProvider" />: plan, product and coupon codes in, Paddle's price and discount ids
///     on the wire, codes back.
/// </summary>
/// <remarks>
///     <para>
///         <see cref="PaddleBillingRegistration" /> registers it. Each operation comes with its use case (UC-02 to
///         UC-11); until then it throws <see cref="NotSupportedException" />, naming the use case.
///     </para>
///     <para>
///         A built operation never throws for anything Paddle or the network does: it answers Rejected, with Paddle's
///         error code or one of <see cref="BillingErrorCodes" />, or Unavailable. Only the caller's own cancellation
///         token ends a call, with <see cref="OperationCanceledException" />.
///     </para>
///     <para>
///         Paddle's API takes no idempotency key, so the key of a creating or changing call is checked and not sent:
///         a checkout started again with the same key, after a timeout for instance, creates a second draft
///         transaction, and the first, which no customer was sent to, is never paid.
///     </para>
/// </remarks>
public sealed class PaddleBillingProvider : IBillingProvider
{
    // Paddle's code for a customer created with an email another customer already has.
    private const string CustomerAlreadyExists = "customer_already_exists";

    // Paddle serves no checkout page of its own: a transaction opens on the app's page, with Paddle.js.
    private static readonly CheckoutStyles[] s_styles = [CheckoutStyles.Embedded];

    /// <summary>Creates the provider; registration does it, from the app's checked settings.</summary>
    /// <param name="client">Paddle's API, over the registration's HTTP client.</param>
    /// <param name="options">The checked settings.</param>
    /// <param name="proofOptions">How references are signed and verified.</param>
    internal PaddleBillingProvider(PaddleClient client, PaddleOptions options, ReferenceProofOptions proofOptions)
    {
        Client = client;
        Options = options;
        ProofOptions = proofOptions;
    }

    /// <summary>Paddle's API, over the registration's HTTP client.</summary>
    internal PaddleClient Client { get; }

    /// <summary>The checked settings.</summary>
    internal PaddleOptions Options { get; }

    /// <summary>How references are signed and verified.</summary>
    internal ReferenceProofOptions ProofOptions { get; }

    /// <inheritdoc />
    public string Name => PaddleBillingRegistration.ProviderName;

    /// <summary>
    ///     Starts a checkout as a Paddle transaction, for the price the plan code and cycle, or the product code, map
    ///     to, with the reference and its proof in <c>custom_data</c>, opening on the app's checkout page.
    /// </summary>
    /// <remarks>
    ///     A request with a customer email and no customer id is given the Paddle customer with that email, found or
    ///     created first. Whether the customer may enter a coupon is the app's page's to decide, through Paddle.js:
    ///     <see cref="CheckoutRequest.AllowCustomerCoupons" /> changes nothing in the transaction.
    /// </remarks>
    /// <param name="request">The checkout to start, in the embedded style.</param>
    /// <param name="idempotencyKey">The app's key, checked and not sent: Paddle takes none.</param>
    /// <param name="cancellationToken">The caller's token; cancelling it is the only way the call throws.</param>
    /// <returns>
    ///     Ok with a session in the embedded style: the transaction's id and its checkout address, the app's page
    ///     with <c>_ptxn</c>. Rejected with a <see cref="BillingErrorCodes" /> code, Paddle not called, for a missing
    ///     or over-long key, a request <see cref="CheckoutRequestValidator" /> refuses, or the hosted style; Rejected
    ///     with Paddle's error code when Paddle refuses; Unavailable when Paddle fails, times out, cannot be reached,
    ///     or answers without an id or a checkout address.
    /// </returns>
    /// <exception cref="ArgumentNullException"><paramref name="request" /> is null.</exception>
    public async Task<BillingResult<CheckoutSession>> CreateCheckoutAsync(CheckoutRequest request,
        string idempotencyKey, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (IdempotencyKeys.Validate(idempotencyKey) is { } keyRefused)
        {
            return BillingResult<CheckoutSession>.Rejected(keyRefused);
        }

        if (CheckoutRequestValidator.AsResult<CheckoutSession>(request, Options.Prices, Options.Coupons, s_styles) is
            { } refused)
        {
            return refused;
        }

        var customerId = request.CustomerId;

        if (customerId is null && request.CustomerEmail is { } email)
        {
            var customer = await CustomerWithAsync(email, cancellationToken);

            if (customer.Outcome != BillingOutcomes.Ok)
            {
                return Failed<string, CheckoutSession>(customer);
            }

            customerId = customer.Value;
        }

        return await Client.CreateCheckoutAsync(
            new PaddleCheckout(
                Options.Prices.IdFor(request.Code, request.Cycle)!,
                request.Quantity,
                ReferenceProof.Fields(request.Reference, Options.WebhookSecret, ProofOptions),
                Options.CheckoutUrl,
                customerId,
                request.CouponCode is null ? null : Options.Coupons.IdFor(request.CouponCode)),
            cancellationToken);
    }

    /// <summary>
    ///     Reads where a checkout stands, from the status of its Paddle transaction: <c>draft</c> and <c>ready</c> are
    ///     Open; <c>billed</c>, <c>paid</c>, <c>completed</c> and <c>past_due</c> are Paid; <c>canceled</c> is
    ///     Canceled.
    /// </summary>
    /// <param name="checkoutId">
    ///     The checkout's id, which is its transaction's: the <see cref="CheckoutSession.Id" /> the checkout started
    ///     with.
    /// </param>
    /// <param name="cancellationToken">The caller's token; cancelling it is the only way the call throws.</param>
    /// <returns>
    ///     Ok with the neutral state and Paddle's status exactly as Paddle reported it. Rejected with Paddle's error
    ///     code when Paddle refuses, as it does an id it does not know or the API key. Unavailable when Paddle fails,
    ///     times out or cannot be reached, when its answer holds no status, and for any other status, which is
    ///     logged and never guessed: read as closed, it could let a paid checkout be paid again.
    /// </returns>
    /// <exception cref="ArgumentNullException"><paramref name="checkoutId" /> is null.</exception>
    public Task<BillingResult<CheckoutStatus>> GetCheckoutStateAsync(string checkoutId,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(checkoutId);

        return Client.GetCheckoutStateAsync(checkoutId, cancellationToken);
    }

    /// <inheritdoc />
    public Task<BillingResult<CheckoutCancellation>> CancelCheckoutAsync(string checkoutId, string idempotencyKey,
        CancellationToken cancellationToken) => throw new NotSupportedException("UC-04 cancels a checkout.");

    /// <inheritdoc />
    public Task<BillingResult<bool>> ChangePlanAsync(string subscriptionId, string planCode, BillingCycles cycle,
        string idempotencyKey, CancellationToken cancellationToken) =>
        throw new NotSupportedException("UC-05 changes a subscription's plan.");

    /// <inheritdoc />
    public Task<BillingResult<bool>> ChangeQuantityAsync(string subscriptionId, int quantity, string idempotencyKey,
        CancellationToken cancellationToken) =>
        throw new NotSupportedException("UC-06 changes a subscription's quantity.");

    /// <inheritdoc />
    public Task<BillingResult<bool>> CancelSubscriptionAsync(string subscriptionId,
        SubscriptionCancellationTimings timing, string idempotencyKey, CancellationToken cancellationToken) =>
        throw new NotSupportedException("UC-07 cancels a subscription.");

    /// <inheritdoc />
    public Task<BillingResult<SubscriptionCancellationStates>> GetSubscriptionStateAsync(string subscriptionId,
        CancellationToken cancellationToken) =>
        throw new NotSupportedException("UC-08 reads whether a subscription is canceled.");

    /// <inheritdoc />
    public Task<BillingResult<Uri>> CreatePortalSessionAsync(string customerId, string? subscriptionId,
        CancellationToken cancellationToken) => throw new NotSupportedException("UC-09 opens the customer portal.");

    /// <inheritdoc />
    public Task<BillingResult<IReadOnlyList<Price>>> GetPricesAsync(CancellationToken cancellationToken) =>
        throw new NotSupportedException("UC-10 reads prices.");

    /// <inheritdoc />
    public WebhookReading ReadWebhook(IReadOnlyDictionary<string, string> headers, string body, DateTimeOffset now) =>
        throw new NotSupportedException("UC-11 reads a webhook.");

    // The Paddle customer with an email, found or created (FR-CK-21): a transaction takes a customer only by id.
    // Another call may create the customer between the search and the create, which Paddle then refuses with a 409:
    // the customer is read again. A search or a create that fails is the checkout's result.
    private async Task<BillingResult<string>> CustomerWithAsync(string email, CancellationToken cancellationToken)
    {
        var found = await Client.FindCustomerAsync(email, cancellationToken);

        if (found.Outcome != BillingOutcomes.Ok)
        {
            return Failed<PaddleCustomerMatch, string>(found);
        }

        if (found.Value!.CustomerId is { } known)
        {
            return BillingResult<string>.Ok(known);
        }

        var created = await Client.CreateCustomerAsync(email, cancellationToken);

        if (created is not { Outcome: BillingOutcomes.Rejected, ErrorCode: CustomerAlreadyExists })
        {
            return created;
        }

        var again = await Client.FindCustomerAsync(email, cancellationToken);

        if (again.Outcome != BillingOutcomes.Ok)
        {
            return Failed<PaddleCustomerMatch, string>(again);
        }

        // Still not listed: the refused create stands, and no transaction is created without its customer.
        return again.Value!.CustomerId is { } appeared ? BillingResult<string>.Ok(appeared) : created;
    }

    // A result that is not Ok, as the result of the operation it failed.
    private static BillingResult<TTo> Failed<TFrom, TTo>(BillingResult<TFrom> result) =>
        result.Outcome == BillingOutcomes.Rejected
            ? BillingResult<TTo>.Rejected(result.ErrorCode)
            : BillingResult<TTo>.Unavailable();
}
