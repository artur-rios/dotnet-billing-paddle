namespace ArturRios.Billing.Paddle;

/// <summary>
///     Paddle behind <see cref="IBillingProvider" />: plan, product and coupon codes in, Paddle's price and discount ids
///     on the wire, codes back.
/// </summary>
/// <remarks>
///     <para>
///         <see cref="PaddleBillingRegistration" /> registers it, with every operation of the contract: checkouts,
///         changes and cancellations of a subscription, the read of whether one is canceled, the customer portal,
///         the prices, and the reading of a webhook.
///     </para>
///     <para>
///         An operation never throws for anything Paddle or the network does: it answers Rejected, with Paddle's
///         error code or one of <see cref="BillingErrorCodes" />, or Unavailable. Only the caller's own cancellation
///         token ends a call, with <see cref="OperationCanceledException" />.
///     </para>
///     <para>
///         <see cref="ReadWebhook" /> authenticates a webhook request of Paddle's and reads it into a neutral event;
///         it calls nothing, and never throws either.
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

    private readonly PaddleWebhookReader _webhooks;

    /// <summary>Creates the provider; registration does it, from the app's checked settings.</summary>
    /// <param name="client">Paddle's API, over the registration's HTTP client.</param>
    /// <param name="options">The checked settings.</param>
    /// <param name="proofOptions">How references are signed and verified.</param>
    internal PaddleBillingProvider(PaddleClient client, PaddleOptions options, ReferenceProofOptions proofOptions)
    {
        Client = client;
        Options = options;
        ProofOptions = proofOptions;
        _webhooks = new PaddleWebhookReader(options, proofOptions);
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

    /// <summary>
    ///     Cancels a checkout the app no longer wants paid: reads its Paddle transaction and, while it is still open
    ///     (<c>draft</c> or <c>ready</c>), sets its status to <c>canceled</c>.
    /// </summary>
    /// <remarks>
    ///     A repeat changes nothing again: the transaction is read canceled, and no second request is sent to cancel
    ///     it. Paddle documents no expiry for a transaction, so a cancel never ends AlreadyExpired or NotCancelable.
    /// </remarks>
    /// <param name="checkoutId">
    ///     The checkout's id, which is its transaction's: the <see cref="CheckoutSession.Id" /> the checkout started
    ///     with.
    /// </param>
    /// <param name="idempotencyKey">The app's key, checked and not sent: Paddle takes none.</param>
    /// <param name="cancellationToken">The caller's token; cancelling it is the only way the call throws.</param>
    /// <returns>
    ///     Ok with Canceled when the transaction was open and Paddle canceled it, or was canceled already; Ok with
    ///     AlreadyPaid, nothing changed, when it is <c>billed</c>, <c>paid</c>, <c>completed</c> or
    ///     <c>past_due</c>. Rejected with a <see cref="BillingErrorCodes" /> code, Paddle not called, for a missing or
    ///     over-long key; Rejected with no code, Paddle not called, for an id that is empty, <c>.</c> or <c>..</c>,
    ///     which names no transaction; Rejected with Paddle's error code when Paddle refuses the read, as it does an
    ///     id it does not know, or the cancel, as it does for a transaction it created for a subscription.
    ///     Unavailable when Paddle fails, times out or cannot be reached, and for a transaction in any other status,
    ///     which is logged and never guessed.
    /// </returns>
    /// <exception cref="ArgumentNullException"><paramref name="checkoutId" /> is null.</exception>
    public async Task<BillingResult<CheckoutCancellation>> CancelCheckoutAsync(string checkoutId,
        string idempotencyKey, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(checkoutId);

        if (IdempotencyKeys.Validate(idempotencyKey) is { } keyRefused)
        {
            return BillingResult<CheckoutCancellation>.Rejected(keyRefused);
        }

        // Such an id's address is the list of transactions or the API's root, not a transaction: nothing is asked
        // of it, least of all a change. It is refused with no code: none is Paddle's, and the contract has none.
        if (!PaddleClient.IsOneSegment(checkoutId))
        {
            return BillingResult<CheckoutCancellation>.Rejected(null);
        }

        var read = await Client.GetCheckoutStateAsync(checkoutId, cancellationToken);

        if (read.Outcome != BillingOutcomes.Ok)
        {
            return Failed<CheckoutStatus, CheckoutCancellation>(read);
        }

        return read.Value!.State switch
        {
            CheckoutStates.Paid => Ended(CheckoutCancellationStates.AlreadyPaid),
            CheckoutStates.Canceled => Ended(CheckoutCancellationStates.Canceled),
            // Open: the read answers a transaction no other state (FR-CK-14).
            _ => await Client.CancelCheckoutAsync(checkoutId, cancellationToken)
        };

        static BillingResult<CheckoutCancellation> Ended(CheckoutCancellationStates state) =>
            BillingResult<CheckoutCancellation>.Ok(new CheckoutCancellation(state));
    }

    /// <summary>
    ///     Moves a subscription to another plan or cycle, keeping its quantity: reads the subscription for the seats
    ///     of its first item, then replaces its items with the price the plan code and cycle map to, at those seats,
    ///     prorated and charged at once (<c>proration_billing_mode</c> <c>prorated_immediately</c>).
    /// </summary>
    /// <remarks>
    ///     Paddle replaces a subscription's whole item list, which is why the quantity is read and sent again; an
    ///     item the subscription holds beside its first is not sent, and so is removed. A repeat reads the
    ///     subscription again and asks for the same items, which changes nothing again. Whether a subscription may be
    ///     changed is Paddle's to say: its status is not held against it here.
    /// </remarks>
    /// <param name="subscriptionId">Paddle's id of the subscription.</param>
    /// <param name="planCode">The app's plan code to move to, in any case.</param>
    /// <param name="cycle">The cycle to move to.</param>
    /// <param name="idempotencyKey">The app's key, checked and not sent: Paddle takes none.</param>
    /// <param name="cancellationToken">The caller's token; cancelling it is the only way the call throws.</param>
    /// <returns>
    ///     Ok with true when Paddle replaced the items. Rejected with a <see cref="BillingErrorCodes" /> code, Paddle
    ///     not called, for a missing or over-long key, and with <see cref="BillingErrorCodes.UnknownPlan" /> for a
    ///     plan code and cycle the price map does not hold as a plan's; Rejected with no code, Paddle not called, for
    ///     an id that is empty, <c>.</c> or <c>..</c>, which names no subscription; Rejected with Paddle's error code
    ///     when Paddle refuses the read, as it does an id it does not know, or the change, as it does for a canceled
    ///     subscription or one within 30 minutes of its next billing. Unavailable when Paddle fails, times out or
    ///     cannot be reached, on the read or on the change, and when the subscription read holds no first item with
    ///     a price and at least one seat.
    /// </returns>
    /// <exception cref="ArgumentNullException"><paramref name="subscriptionId" /> is null.</exception>
    public async Task<BillingResult<bool>> ChangePlanAsync(string subscriptionId, string planCode,
        BillingCycles cycle, string idempotencyKey, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(subscriptionId);

        if (IdempotencyKeys.Validate(idempotencyKey) is { } keyRefused)
        {
            return BillingResult<bool>.Rejected(keyRefused);
        }

        // Only a plan's price, under its cycle: a one-off product's is no plan to move to (FR-SU-01).
        if (Options.Prices.IdFor(planCode, cycle) is not { } priceId)
        {
            return BillingResult<bool>.Rejected(BillingErrorCodes.UnknownPlan);
        }

        // Such an id's address is the list of subscriptions or the API's root, not a subscription: nothing is asked
        // of it, least of all a change. It is refused with no code: none is Paddle's, and the contract has none.
        if (!PaddleClient.IsOneSegment(subscriptionId))
        {
            return BillingResult<bool>.Rejected(null);
        }

        var read = await Client.GetSubscriptionItemAsync(subscriptionId, cancellationToken);

        if (read.Outcome != BillingOutcomes.Ok)
        {
            return Failed<PaddleSubscriptionItem, bool>(read);
        }

        return await Client.ReplaceSubscriptionItemAsync(subscriptionId, read.Value! with { PriceId = priceId },
            cancellationToken);
    }

    /// <summary>
    ///     Changes how many seats a subscription pays for, keeping its plan: reads the subscription for the price of
    ///     its first item, then replaces its items with that price at the new quantity, prorated and charged at once
    ///     (<c>proration_billing_mode</c> <c>prorated_immediately</c>).
    /// </summary>
    /// <remarks>
    ///     Paddle replaces a subscription's whole item list, which is why the price is read and sent again, exactly as
    ///     Paddle reported it, whether the price map holds it or not; an item the subscription holds beside its first
    ///     is not sent, and so is removed. The quantity is the number of seats to end at, never a number to add: a
    ///     repeat reads the subscription again and asks for the same items, which changes nothing again. Whether the
    ///     price allows that many seats, and whether the subscription may be changed, are Paddle's to say: neither
    ///     the range nor the subscription's status is held against the change here.
    /// </remarks>
    /// <param name="subscriptionId">Paddle's id of the subscription.</param>
    /// <param name="quantity">The number of seats the subscription pays for from now on: at least one.</param>
    /// <param name="idempotencyKey">The app's key, checked and not sent: Paddle takes none.</param>
    /// <param name="cancellationToken">The caller's token; cancelling it is the only way the call throws.</param>
    /// <returns>
    ///     Ok with true when Paddle replaced the items. Rejected with a <see cref="BillingErrorCodes" /> code, Paddle
    ///     not called, for a missing or over-long key, and with <see cref="BillingErrorCodes.QuantityInvalid" /> for a
    ///     quantity below one; Rejected with no code, Paddle not called, for an id that is empty, <c>.</c> or
    ///     <c>..</c>, which names no subscription; Rejected with Paddle's error code when Paddle refuses the read, as
    ///     it does an id it does not know, or the change, as it does for a quantity outside the range the price
    ///     allows, a canceled subscription or one within 30 minutes of its next billing. Unavailable when Paddle
    ///     fails, times out or cannot be reached, on the read or on the change, and when the subscription read holds
    ///     no first item with a price and at least one seat.
    /// </returns>
    /// <exception cref="ArgumentNullException"><paramref name="subscriptionId" /> is null.</exception>
    public async Task<BillingResult<bool>> ChangeQuantityAsync(string subscriptionId, int quantity,
        string idempotencyKey, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(subscriptionId);

        if (IdempotencyKeys.Validate(idempotencyKey) is { } keyRefused)
        {
            return BillingResult<bool>.Rejected(keyRefused);
        }

        // No subscription is for less than one seat (FR-SU-03); more than the price allows is Paddle's to refuse.
        if (quantity < 1)
        {
            return BillingResult<bool>.Rejected(BillingErrorCodes.QuantityInvalid);
        }

        // Such an id's address is the list of subscriptions or the API's root, not a subscription: nothing is asked
        // of it, least of all a change. It is refused with no code: none is Paddle's, and the contract has none.
        if (!PaddleClient.IsOneSegment(subscriptionId))
        {
            return BillingResult<bool>.Rejected(null);
        }

        var read = await Client.GetSubscriptionItemAsync(subscriptionId, cancellationToken);

        if (read.Outcome != BillingOutcomes.Ok)
        {
            return Failed<PaddleSubscriptionItem, bool>(read);
        }

        return await Client.ReplaceSubscriptionItemAsync(subscriptionId, read.Value! with { Quantity = quantity },
            cancellationToken);
    }

    /// <summary>
    ///     Cancels a subscription, with the one request that asks Paddle to: at once
    ///     (<c>effective_from</c> <c>immediately</c>), so that Paddle takes no further payment, or at the end of its
    ///     billing period (<c>next_billing_period</c>), so that the customer keeps what was paid for.
    /// </summary>
    /// <remarks>
    ///     Canceled at the end of its period, the subscription keeps its status at Paddle, with the cancellation as
    ///     its scheduled change: until Paddle ends it, its events report it canceling at period end, with the date,
    ///     and it is not canceled yet. The subscription is not read first: whether it can be canceled, and when, is
    ///     Paddle's to say, which refuses, for one, to schedule the cancellation of a paused subscription. A repeat
    ///     asks Paddle again, which changes nothing again: Paddle refuses to cancel a subscription that is canceled
    ///     already, and that refusal is answered Rejected, never Ok on a guess; the app can ask whether the
    ///     subscription is canceled.
    /// </remarks>
    /// <param name="subscriptionId">Paddle's id of the subscription.</param>
    /// <param name="timing">Immediately, or at the end of the current billing period.</param>
    /// <param name="idempotencyKey">The app's key, checked and not sent: Paddle takes none.</param>
    /// <param name="cancellationToken">The caller's token; cancelling it is the only way the call throws.</param>
    /// <returns>
    ///     Ok with true when Paddle canceled the subscription, or scheduled its cancellation. Rejected with a
    ///     <see cref="BillingErrorCodes" /> code, Paddle not called, for a missing or over-long key; Rejected with no
    ///     code, Paddle not called, for an id that is empty, <c>.</c> or <c>..</c>, which names no subscription;
    ///     Rejected with Paddle's error code for every refusal of Paddle's, as for a subscription that is canceled
    ///     already or within 30 minutes of its next billing, or an id it does not know. Unavailable when Paddle
    ///     fails, times out or cannot be reached, and, Paddle not called, for a timing that is neither Immediately
    ///     nor AtPeriodEnd, which is never guessed into either.
    /// </returns>
    /// <exception cref="ArgumentNullException"><paramref name="subscriptionId" /> is null.</exception>
    public async Task<BillingResult<bool>> CancelSubscriptionAsync(string subscriptionId,
        SubscriptionCancellationTimings timing, string idempotencyKey, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(subscriptionId);

        if (IdempotencyKeys.Validate(idempotencyKey) is { } keyRefused)
        {
            return BillingResult<bool>.Rejected(keyRefused);
        }

        // When Paddle is asked to cancel, in its words (FR-SU-06, FR-SU-10).
        var effectiveFrom = timing switch
        {
            SubscriptionCancellationTimings.Immediately => PaddleClient.Immediately,
            SubscriptionCancellationTimings.AtPeriodEnd => PaddleClient.NextBillingPeriod,
            _ => null
        };

        // A timing the contract does not define, which only a cast makes: sent as either of Paddle's, it would end
        // a subscription on a guess, so nothing is asked of Paddle.
        if (effectiveFrom is null)
        {
            return BillingResult<bool>.Unavailable();
        }

        // Such an id's address is no subscription's cancellation: an empty id leaves /subscriptions//cancel, "."
        // resolves to /subscriptions/cancel, and ".." to /cancel, outside the subscriptions altogether. Nothing is
        // asked of it, least of all a change. It is refused with no code: none is Paddle's, and the contract has none.
        if (!PaddleClient.IsOneSegment(subscriptionId))
        {
            return BillingResult<bool>.Rejected(null);
        }

        return await Client.CancelSubscriptionAsync(subscriptionId, effectiveFrom, cancellationToken);
    }

    /// <summary>
    ///     Reads whether Paddle has canceled a subscription, from the status of the subscription alone:
    ///     <c>canceled</c> is Canceled; <c>active</c>, <c>trialing</c>, <c>past_due</c> and <c>paused</c> are
    ///     NotCanceled, since Paddle may still take a payment in each.
    /// </summary>
    /// <remarks>
    ///     It is what an app asks after a cancellation Paddle refused, since an earlier one, whose answer was lost,
    ///     may have ended the subscription already. A subscription canceled at the end of its billing period keeps
    ///     its status until then, with the cancellation as its scheduled change: it is NotCanceled until Paddle ends
    ///     it. Nothing but Paddle's own word answers Canceled: a subscription that cannot be read is Unavailable,
    ///     whatever kept it from being read, since read as canceled it could suspend a customer who still pays.
    /// </remarks>
    /// <param name="subscriptionId">Paddle's id of the subscription.</param>
    /// <param name="cancellationToken">The caller's token; cancelling it is the only way the call throws.</param>
    /// <returns>
    ///     Ok with Canceled or NotCanceled. Never Rejected: Unavailable when Paddle refuses the read with any 4xx, as
    ///     it does an id it does not know or the API key; when Paddle fails, times out or cannot be reached; when its
    ///     answer holds no status; and for a status that is none of those five, which is logged and never guessed.
    /// </returns>
    /// <exception cref="ArgumentNullException"><paramref name="subscriptionId" /> is null.</exception>
    public Task<BillingResult<SubscriptionCancellationStates>> GetSubscriptionStateAsync(string subscriptionId,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(subscriptionId);

        return Client.GetSubscriptionStateAsync(subscriptionId, cancellationToken);
    }

    /// <summary>
    ///     Opens Paddle's customer portal for a customer: creates a portal session, naming the subscription when one
    ///     is given, and answers the session's general overview address.
    /// </summary>
    /// <remarks>
    ///     <para>
    ///         The address answered is the general overview's, whether a subscription is named or not: naming one
    ///         makes Paddle add that subscription's own links to the session, which are not answered.
    ///     </para>
    ///     <para>
    ///         A session is temporary, and its address carries a token that lets whoever holds it into the
    ///         customer's billing: send the customer to it at once, and neither store it nor log it. The package
    ///         does neither, and asks Paddle for a new session on every call. The contract gives the operation no
    ///         idempotency key: a call repeated after a timeout creates another session, which changes nothing of
    ///         the customer's.
    ///     </para>
    /// </remarks>
    /// <param name="customerId">Paddle's id of the customer.</param>
    /// <param name="subscriptionId">
    ///     Paddle's id of a subscription of the customer's, sent to Paddle exactly as given; null to name none.
    /// </param>
    /// <param name="cancellationToken">The caller's token; cancelling it is the only way the call throws.</param>
    /// <returns>
    ///     Ok with the portal's general overview address, an absolute web address, as Paddle wrote it. Rejected with
    ///     no code, Paddle not called, for a customer id that is empty, <c>.</c> or <c>..</c>, which names no
    ///     customer; Rejected with Paddle's error code when Paddle refuses, as it does a customer or a subscription
    ///     it does not know, or an API key without the permission to create portal sessions. Unavailable when Paddle
    ///     fails, times out or cannot be reached, and when its answer holds no general overview address.
    /// </returns>
    /// <exception cref="ArgumentNullException"><paramref name="customerId" /> is null.</exception>
    public Task<BillingResult<Uri>> CreatePortalSessionAsync(string customerId, string? subscriptionId,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(customerId);

        // Such an id's address is no customer's portal sessions: an empty id leaves /customers//portal-sessions, "."
        // resolves to /customers/portal-sessions, and ".." to /portal-sessions, outside the customers altogether.
        // Nothing is created there. It is refused with no code: none is Paddle's, and the contract has none.
        if (!PaddleClient.IsOneSegment(customerId))
        {
            return Task.FromResult(BillingResult<Uri>.Rejected(null));
        }

        return Client.CreatePortalSessionAsync(customerId, subscriptionId, cancellationToken);
    }

    /// <summary>
    ///     Reads what every plan and cycle, and every one-off product, of the price map costs: Paddle is asked for
    ///     the prices of the map's ids, page by page, and each price it lists is reported under the plan code and
    ///     cycle, or the product code, its id maps to.
    /// </summary>
    /// <remarks>
    ///     <para>
    ///         A Paddle price has one <c>unit_price</c>, in one currency: each <see cref="Price" /> carries that one
    ///         amount, in the currency's minor units. The amounts Paddle overrides a price with for a country are
    ///         not reported. Paddle lists the prices that are active: one of the map that is archived, or that the
    ///         account does not have, is not in the answer, which is still Ok.
    ///     </para>
    ///     <para>
    ///         Nothing changes at Paddle, and the app may keep the prices for as long as it likes. A map of more
    ///         than fifty ids is read with more than one request, fifty ids to each, and a request that is refused or
    ///         fails is the whole read's answer.
    ///     </para>
    /// </remarks>
    /// <param name="cancellationToken">The caller's token; cancelling it is the only way the call throws.</param>
    /// <returns>
    ///     Ok with the prices, in the order Paddle listed them, a one-off product's with no cycle; a price Paddle
    ///     lists whose id the map does not hold is left out. Ok with none, Paddle not called, for a map that holds
    ///     no price. Rejected with Paddle's error code when Paddle refuses, as it does an API key it does not take
    ///     or one without the permission to read prices. Unavailable when Paddle fails, times out or cannot be
    ///     reached, on any page, and when a listed price has no id or a price of the map has no amount that is a
    ///     whole number of minor units, or no currency of three letters.
    /// </returns>
    public Task<BillingResult<IReadOnlyList<Price>>> GetPricesAsync(CancellationToken cancellationToken) =>
        Client.GetPricesAsync(Options.Prices, cancellationToken);

    /// <summary>
    ///     Authenticates a webhook request of Paddle's and reads it into a neutral event, without acting on it. The
    ///     request is authentic when its <c>Paddle-Signature</c> header, found under a name in any case, carries an
    ///     <c>h1</c> that is the HMAC-SHA256 of <c>"{ts}:{body}"</c> under the webhook secret, with <c>ts</c> within
    ///     five minutes of <paramref name="now" />, either way. The body is parsed only then.
    /// </summary>
    /// <remarks>
    ///     <para>
    ///         Every <c>subscription.*</c> event carries its subscription: Paddle's status, mapped one to one
    ///         (<c>trialing</c>, <c>active</c>, <c>past_due</c>, <c>paused</c>, <c>canceled</c>) and kept as Paddle
    ///         wrote it, with any other status Unknown; the plan code and cycle of its first item's price, when the
    ///         price map holds it as a plan's; that item's quantity and trial end; the end of the billing period; and
    ///         a scheduled cancellation, as canceling at period end with its date. A <c>transaction.completed</c>
    ///         event whose transaction belongs to no subscription carries a one-off purchase: the product code of
    ///         its first item's price, that item's quantity, the grand total in minor units and its currency. Any
    ///         other event carries neither.
    ///     </para>
    ///     <para>
    ///         The reference is reported only when the custom data holds it with a proof that verifies under the
    ///         webhook secret and the app's <see cref="ReferenceProofOptions" />: anyone can open a checkout of their
    ///         own naming any reference. Without it the event is still read, about no reference.
    ///     </para>
    ///     <para>
    ///         Reading calls nothing at Paddle, logs nothing and never throws. Paddle delivers an event more than
    ///         once, and not always in order: the app de-duplicates by the event's id.
    ///     </para>
    /// </remarks>
    /// <param name="headers">
    ///     The request's headers; <see cref="WebhookHeaders" /> builds the dictionary from a host's own.
    /// </param>
    /// <param name="body">The request's raw body, exactly as received: a body parsed and written again fails.</param>
    /// <param name="now">The current time, held against the signature's; the package never reads the clock.</param>
    /// <returns>
    ///     Invalid for a request with no signature header, one that cannot be parsed, a signature that does not match,
    ///     or a time more than five minutes from <paramref name="now" />. Unreadable for an authentic request whose
    ///     body is not a JSON object, lacks <c>event_id</c>, <c>event_type</c> or a valid <c>occurred_at</c>, or is
    ///     about a subscription or a one-off purchase that cannot be read: a subscription without an id, a status or
    ///     a first item with a quantity of at least one, or a purchase without an id, such an item, a grand total or a
    ///     three-letter currency. One Event otherwise.
    /// </returns>
    public WebhookReading ReadWebhook(IReadOnlyDictionary<string, string> headers, string body, DateTimeOffset now) =>
        _webhooks.Read(headers, body, now);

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
