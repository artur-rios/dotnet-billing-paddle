namespace ArturRios.Billing.Paddle;

/// <summary>
///     Paddle behind <see cref="IBillingProvider" />: plan, product and coupon codes in, Paddle's price and discount ids
///     on the wire, codes back.
/// </summary>
/// <remarks>
///     <see cref="PaddleBillingRegistration" /> registers it. Each operation comes with its use case (UC-02 to UC-11);
///     until then it throws <see cref="NotSupportedException" />, naming the use case.
/// </remarks>
public sealed class PaddleBillingProvider : IBillingProvider
{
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

    /// <inheritdoc />
    public Task<BillingResult<CheckoutSession>> CreateCheckoutAsync(CheckoutRequest request, string idempotencyKey,
        CancellationToken cancellationToken) => throw new NotSupportedException("UC-02 starts a checkout.");

    /// <inheritdoc />
    public Task<BillingResult<CheckoutStatus>> GetCheckoutStateAsync(string checkoutId,
        CancellationToken cancellationToken) => throw new NotSupportedException("UC-03 reads a checkout's state.");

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
}
