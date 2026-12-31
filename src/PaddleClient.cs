using System.Globalization;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;

namespace ArturRios.Billing.Paddle;

/// <summary>A checkout as Paddle takes it: one price, a quantity, and what the transaction carries.</summary>
/// <param name="PriceId">Paddle's id of the price sold.</param>
/// <param name="Quantity">How many seats or units.</param>
/// <param name="CustomData">The transaction's <c>custom_data</c>: the reference and its proof.</param>
/// <param name="CheckoutUrl">The app's checkout page, sent as <c>checkout.url</c>.</param>
/// <param name="CustomerId">Paddle's id of the customer, when known.</param>
/// <param name="DiscountId">Paddle's id of the discount to apply, when there is one.</param>
internal sealed record PaddleCheckout(
    string PriceId,
    int Quantity,
    IReadOnlyDictionary<string, string> CustomData,
    string CheckoutUrl,
    string? CustomerId = null,
    string? DiscountId = null);

/// <summary>What a search for a customer by email found.</summary>
/// <param name="CustomerId">Paddle's id of the customer with that email; null when Paddle has none.</param>
internal sealed record PaddleCustomerMatch(string? CustomerId);

/// <summary>The item a subscription is billed for: the first of its items, the one the package sold.</summary>
/// <param name="PriceId">Paddle's id of the item's price.</param>
/// <param name="Quantity">How many seats the item is for: at least one.</param>
internal sealed record PaddleSubscriptionItem(string PriceId, int Quantity);

/// <summary>One page of a listing of prices.</summary>
/// <param name="Prices">The page's prices that the price map holds, in the order Paddle listed them.</param>
/// <param name="After">
///     The id of the page's last price, in the map or not, when Paddle says another page follows: the next page is
///     asked for after it. Null on the last page.
/// </param>
internal sealed record PaddlePricePage(IReadOnlyList<Price> Prices, string? After);

/// <summary>
///     Paddle's REST API: the calls billing makes, through the <see cref="HttpClient" /> the registration configures
///     with the environment's address, the timeout and the API key as a bearer token.
/// </summary>
/// <remarks>
///     <para>
///         A 2xx with what the call asked for is Ok; a 4xx is Rejected with Paddle's <c>error.code</c>, when the body
///         gives one; a 5xx, a timeout, a network failure and a 2xx the call cannot read are Unavailable (FR-CL-01 –
///         FR-CL-06). The read of whether a subscription is canceled is the one call whose 4xx is Unavailable too
///         (FR-SU-08). The read of the prices is the one made of several requests of the same kind: the first that
///         is not Ok is its answer. A call never throws for what Paddle or the network does: only the caller's own
///         cancellation ends it with <see cref="OperationCanceledException" /> (FR-CL-07). No call is retried, and
///         none carries an idempotency key, since Paddle's API takes none (FR-CL-13).
///     </para>
///     <para>
///         A call that is not Ok is logged as a warning with its method, its path template, the HTTP status and
///         Paddle's error code only: never the key, a secret, a body, a reference, an email or a path with its ids
///         (FR-CL-09, FR-CL-10). A status the package does not map is logged with the path template too (FR-CK-16,
///         FR-SU-09). What a call answers is never logged: a portal session's address, which lets its holder into
///         the customer's billing, least of all.
///     </para>
/// </remarks>
/// <param name="http">The registration's client.</param>
/// <param name="logger">Where a refused, failed or unreadable call is logged.</param>
internal sealed class PaddleClient(HttpClient http, ILogger<PaddleClient> logger)
{
    /// <summary>How long a call may take.</summary>
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(15);

    private const string TransactionsPath = "transactions";

    // One transaction's path as it is logged: never with the id.
    private const string TransactionPath = "transactions/{id}";

    private const string CustomersPath = "customers";

    // The path a customer's portal session is created at, as it is logged: never with the id.
    private const string PortalSessionsPath = "customers/{id}/portal-sessions";

    private const string SubscriptionsPath = "subscriptions";

    // One subscription's path as it is logged: never with the id.
    private const string SubscriptionPath = "subscriptions/{id}";

    // The path a subscription is canceled at, as it is logged: never with the id.
    private const string SubscriptionCancelPath = "subscriptions/{id}/cancel";

    // Where prices are listed. It is logged as it is, without its query: the ids a listing asks for and the id it
    // asks the next page after.
    private const string PricesPath = "prices";

    /// <summary>
    ///     How many prices a page of a listing is asked to hold, Paddle's own default, and the most ids one listing
    ///     asks for: Paddle documents no limit to the ids of a filter, and an address has one.
    /// </summary>
    public const int PricesPerRequest = 50;

    /// <summary>
    ///     Paddle's word, in <c>effective_from</c>, for a cancellation that takes effect at once: the subscription is
    ///     <c>canceled</c>, and no further payment is taken.
    /// </summary>
    public const string Immediately = "immediately";

    /// <summary>
    ///     Paddle's word, in <c>effective_from</c>, for a cancellation at the end of the billing period: the
    ///     subscription stays as it is, with the cancellation as its scheduled change, until then.
    /// </summary>
    public const string NextBillingPeriod = "next_billing_period";

    /// <summary>The address the calls go to.</summary>
    public Uri? BaseAddress => http.BaseAddress;

    /// <summary>
    ///     Creates the transaction of a checkout (<c>POST /transactions</c>): one item, the custom data, the app's
    ///     checkout page, and the customer and the discount when given (FR-CK-06 – FR-CK-10).
    /// </summary>
    /// <param name="checkout">What the transaction sells and carries.</param>
    /// <param name="cancellationToken">The caller's token.</param>
    /// <returns>
    ///     Ok with a session in the embedded style, carrying the transaction's id and the <c>checkout.url</c> Paddle
    ///     returned (FR-CK-11); Unavailable when the answer lacks either.
    /// </returns>
    public Task<BillingResult<CheckoutSession>> CreateCheckoutAsync(PaddleCheckout checkout,
        CancellationToken cancellationToken)
    {
        var body = new Dictionary<string, object?>
        {
            ["items"] = new[]
            {
                new Dictionary<string, object> { ["price_id"] = checkout.PriceId, ["quantity"] = checkout.Quantity }
            },
            ["custom_data"] = checkout.CustomData,
            ["checkout"] = new Dictionary<string, string> { ["url"] = checkout.CheckoutUrl }
        };

        if (checkout.CustomerId is not null)
        {
            body["customer_id"] = checkout.CustomerId;
        }

        if (checkout.DiscountId is not null)
        {
            body["discount_id"] = checkout.DiscountId;
        }

        return SendAsync(HttpMethod.Post, TransactionsPath, TransactionsPath, body, ReadSession, cancellationToken);
    }

    /// <summary>
    ///     Looks for the customer with exactly an email, among the active and the archived ones
    ///     (<c>GET /customers</c> with <c>email</c> and <c>status</c>, FR-CK-21).
    /// </summary>
    /// <param name="email">The customer's email.</param>
    /// <param name="cancellationToken">The caller's token.</param>
    /// <returns>Ok with the customer's id, or with none when Paddle lists no customer with that email.</returns>
    public Task<BillingResult<PaddleCustomerMatch>> FindCustomerAsync(string email,
        CancellationToken cancellationToken) =>
        SendAsync(HttpMethod.Get, $"{CustomersPath}?email={Uri.EscapeDataString(email)}&status=active,archived",
            CustomersPath, null, root => ReadMatch(root, email), cancellationToken);

    /// <summary>Creates a customer with an email (<c>POST /customers</c>, FR-CK-21).</summary>
    /// <param name="email">The customer's email.</param>
    /// <param name="cancellationToken">The caller's token.</param>
    /// <returns>
    ///     Ok with the new customer's id; Rejected with <c>customer_already_exists</c> when Paddle has a customer with
    ///     that email.
    /// </returns>
    public Task<BillingResult<string>> CreateCustomerAsync(string email, CancellationToken cancellationToken) =>
        SendAsync(HttpMethod.Post, CustomersPath, CustomersPath, new Dictionary<string, object?> { ["email"] = email },
            root => Text(root, "data", "id") is { Length: > 0 } id ? id : null, cancellationToken);

    /// <summary>
    ///     Reads where a transaction stands (<c>GET /transactions/{id}</c>): <c>draft</c> and <c>ready</c> are Open;
    ///     <c>billed</c>, <c>paid</c>, <c>completed</c> and <c>past_due</c> are Paid; <c>canceled</c> is Canceled
    ///     (FR-CK-14).
    /// </summary>
    /// <param name="transactionId">Paddle's id of the transaction, sent as one escaped path segment.</param>
    /// <param name="cancellationToken">The caller's token.</param>
    /// <returns>
    ///     Ok with the neutral state and Paddle's status exactly as it wrote it (FR-CK-15). Unavailable, logged with
    ///     the path template and the status, for a status that is none of those (FR-CK-16): read as closed, it could
    ///     let a checkout that is paid be paid again.
    /// </returns>
    public async Task<BillingResult<CheckoutStatus>> GetCheckoutStateAsync(string transactionId,
        CancellationToken cancellationToken)
    {
        var read = await SendAsync(HttpMethod.Get, $"{TransactionsPath}/{Uri.EscapeDataString(transactionId)}",
            TransactionPath, null, root => Text(root, "data", "status"), cancellationToken);

        if (read.Outcome != BillingOutcomes.Ok)
        {
            return read.Outcome == BillingOutcomes.Rejected
                ? BillingResult<CheckoutStatus>.Rejected(read.ErrorCode)
                : BillingResult<CheckoutStatus>.Unavailable();
        }

        var status = read.Value!;

        CheckoutStates? state = status switch
        {
            "draft" or "ready" => CheckoutStates.Open,
            "billed" or "paid" or "completed" or "past_due" => CheckoutStates.Paid,
            "canceled" => CheckoutStates.Canceled,
            _ => null
        };

        if (state is { } mapped)
        {
            return BillingResult<CheckoutStatus>.Ok(new CheckoutStatus(mapped, status));
        }

        Unmapped(TransactionPath, status);

        return BillingResult<CheckoutStatus>.Unavailable();
    }

    /// <summary>
    ///     Cancels a transaction by setting its status to <c>canceled</c> (<c>PATCH /transactions/{id}</c>, FR-CK-18).
    ///     The caller reads the transaction first (<see cref="GetCheckoutStateAsync" />) and cancels only one that is
    ///     still open; Paddle refuses the others it does not cancel, such as one it created for a subscription.
    /// </summary>
    /// <param name="transactionId">
    ///     Paddle's id of the transaction, sent as one escaped path segment: one <see cref="IsOneSegment" /> accepts.
    /// </param>
    /// <param name="cancellationToken">The caller's token.</param>
    /// <returns>
    ///     Ok with Canceled for a 2xx in JSON, whatever it holds: the call asks for nothing back, and Paddle's 2xx
    ///     is its word that the status was set. Rejected with Paddle's error code when Paddle refuses (FR-CK-20).
    /// </returns>
    public Task<BillingResult<CheckoutCancellation>> CancelCheckoutAsync(string transactionId,
        CancellationToken cancellationToken) =>
        SendAsync(HttpMethod.Patch, $"{TransactionsPath}/{Uri.EscapeDataString(transactionId)}", TransactionPath,
            new Dictionary<string, object?> { ["status"] = "canceled" },
            _ => new CheckoutCancellation(CheckoutCancellationStates.Canceled), cancellationToken);

    /// <summary>
    ///     Reads the item a subscription is billed for (<c>GET /subscriptions/{id}</c>): its first item's price and
    ///     seats, which a change of plan or of quantity sends back with the one it changes, since Paddle replaces the
    ///     whole item list (FR-SU-05).
    /// </summary>
    /// <param name="subscriptionId">Paddle's id of the subscription, sent as one escaped path segment.</param>
    /// <param name="cancellationToken">The caller's token.</param>
    /// <returns>
    ///     Ok with the item, whatever the subscription's status: whether it may be changed is Paddle's to say.
    ///     Unavailable when the answer holds no first item with its price's id and a whole number of seats of at
    ///     least one.
    /// </returns>
    public Task<BillingResult<PaddleSubscriptionItem>> GetSubscriptionItemAsync(string subscriptionId,
        CancellationToken cancellationToken) =>
        SendAsync(HttpMethod.Get, $"{SubscriptionsPath}/{Uri.EscapeDataString(subscriptionId)}", SubscriptionPath,
            null, ReadItem, cancellationToken);

    /// <summary>
    ///     Replaces a subscription's items with one (<c>PATCH /subscriptions/{id}</c>), prorated and charged at once
    ///     (<c>proration_billing_mode</c> <c>prorated_immediately</c>, FR-SU-02). The caller reads the subscription
    ///     first (<see cref="GetSubscriptionItemAsync" />) and sends what it does not change as it read it.
    /// </summary>
    /// <param name="subscriptionId">
    ///     Paddle's id of the subscription, sent as one escaped path segment: one <see cref="IsOneSegment" /> accepts.
    /// </param>
    /// <param name="item">The price and the seats the subscription is billed for from now on.</param>
    /// <param name="cancellationToken">The caller's token.</param>
    /// <returns>
    ///     Ok with true for a 2xx in JSON, whatever it holds: the call asks for nothing back, and Paddle's 2xx is its
    ///     word that the items were replaced. Rejected with Paddle's error code when Paddle refuses, as it does for a
    ///     canceled subscription or one about to be billed.
    /// </returns>
    public async Task<BillingResult<bool>> ReplaceSubscriptionItemAsync(string subscriptionId,
        PaddleSubscriptionItem item, CancellationToken cancellationToken)
    {
        var body = new Dictionary<string, object?>
        {
            ["items"] = new[]
            {
                new Dictionary<string, object> { ["price_id"] = item.PriceId, ["quantity"] = item.Quantity }
            },
            ["proration_billing_mode"] = "prorated_immediately"
        };

        // Nothing is read back: the item sent stands for Paddle's 2xx.
        return Done(await SendAsync(HttpMethod.Patch, $"{SubscriptionsPath}/{Uri.EscapeDataString(subscriptionId)}",
            SubscriptionPath, body, _ => item, cancellationToken));
    }

    /// <summary>
    ///     Asks Paddle to cancel a subscription (<c>POST /subscriptions/{id}/cancel</c>), at once
    ///     (<c>effective_from</c> <c>immediately</c>, FR-SU-06) or at the end of its billing period
    ///     (<c>next_billing_period</c>, FR-SU-10), which Paddle records as a scheduled change. The subscription is
    ///     not read first: whether it can be canceled, and when, is Paddle's to say.
    /// </summary>
    /// <param name="subscriptionId">
    ///     Paddle's id of the subscription, sent as one escaped path segment: one <see cref="IsOneSegment" /> accepts.
    /// </param>
    /// <param name="effectiveFrom">
    ///     When the cancellation takes effect, in Paddle's words: <see cref="Immediately" /> or
    ///     <see cref="NextBillingPeriod" />.
    /// </param>
    /// <param name="cancellationToken">The caller's token.</param>
    /// <returns>
    ///     Ok with true for a 2xx in JSON, whatever it holds: the call asks for nothing back, and Paddle's 2xx is its
    ///     word that the subscription is canceled, or will be. Rejected with Paddle's error code for every 4xx
    ///     (FR-SU-06): none is read as a subscription that is canceled already, whatever its code.
    /// </returns>
    public async Task<BillingResult<bool>> CancelSubscriptionAsync(string subscriptionId, string effectiveFrom,
        CancellationToken cancellationToken) =>
        Done(await SendAsync(HttpMethod.Post, $"{SubscriptionsPath}/{Uri.EscapeDataString(subscriptionId)}/cancel",
            SubscriptionCancelPath, new Dictionary<string, object?> { ["effective_from"] = effectiveFrom },
            _ => effectiveFrom, cancellationToken));

    /// <summary>
    ///     Reads whether Paddle has canceled a subscription (<c>GET /subscriptions/{id}</c>), from its status alone:
    ///     <c>canceled</c> is Canceled; <c>active</c>, <c>trialing</c>, <c>past_due</c> and <c>paused</c>, in which
    ///     Paddle may still take a payment, are NotCanceled (FR-SU-07). A cancellation scheduled for the end of the
    ///     billing period leaves the status as it is, and so the subscription not canceled yet.
    /// </summary>
    /// <param name="subscriptionId">Paddle's id of the subscription, sent as one escaped path segment.</param>
    /// <param name="cancellationToken">The caller's token.</param>
    /// <returns>
    ///     Ok with Canceled or NotCanceled. Unavailable for everything that keeps the subscription from being read, a
    ///     4xx included, which this one call does not answer Rejected (FR-SU-08): read as canceled, a subscription
    ///     Paddle refused to show, or does not know, could suspend a customer who still pays. Unavailable too, logged
    ///     with the path template and the status, for a status that is none of Paddle's five (FR-SU-09).
    /// </returns>
    public async Task<BillingResult<SubscriptionCancellationStates>> GetSubscriptionStateAsync(string subscriptionId,
        CancellationToken cancellationToken)
    {
        var read = await SendAsync(HttpMethod.Get, $"{SubscriptionsPath}/{Uri.EscapeDataString(subscriptionId)}",
            SubscriptionPath, null, root => Text(root, "data", "status"), cancellationToken);

        // Refused or failed, the call is logged as what it was; neither says anything of the subscription.
        if (read.Outcome != BillingOutcomes.Ok)
        {
            return BillingResult<SubscriptionCancellationStates>.Unavailable();
        }

        var status = read.Value!;

        SubscriptionCancellationStates? state = SubscriptionStateOf(status) switch
        {
            SubscriptionStates.Canceled => SubscriptionCancellationStates.Canceled,
            SubscriptionStates.Trialing or SubscriptionStates.Active or SubscriptionStates.PastDue
                or SubscriptionStates.Paused => SubscriptionCancellationStates.NotCanceled,
            _ => null
        };

        if (state is { } known)
        {
            return BillingResult<SubscriptionCancellationStates>.Ok(known);
        }

        Unmapped(SubscriptionPath, status);

        return BillingResult<SubscriptionCancellationStates>.Unavailable();
    }

    /// <summary>
    ///     Creates a customer portal session (<c>POST /customers/{id}/portal-sessions</c>), naming the one
    ///     subscription in <c>subscription_ids</c> when there is one (FR-PT-01): Paddle then adds that subscription's
    ///     own links to the session.
    /// </summary>
    /// <param name="customerId">
    ///     Paddle's id of the customer, sent as one escaped path segment: one <see cref="IsOneSegment" /> accepts.
    /// </param>
    /// <param name="subscriptionId">
    ///     Paddle's id of a subscription of the customer's, sent exactly as given; null to name none.
    /// </param>
    /// <param name="cancellationToken">The caller's token.</param>
    /// <returns>
    ///     Ok with the session's general overview address (<c>data.urls.general.overview</c>, FR-PT-02), as Paddle
    ///     wrote it, whether a subscription was named or not. Unavailable when the answer holds none that is an
    ///     absolute web address: no other link of the session is answered in its place. The address carries a
    ///     temporary token that lets its holder into the customer's billing: it is answered, and never logged.
    /// </returns>
    public Task<BillingResult<Uri>> CreatePortalSessionAsync(string customerId, string? subscriptionId,
        CancellationToken cancellationToken)
    {
        var body = new Dictionary<string, object?>();

        if (subscriptionId is not null)
        {
            body["subscription_ids"] = new[] { subscriptionId };
        }

        return SendAsync(HttpMethod.Post, $"{CustomersPath}/{Uri.EscapeDataString(customerId)}/portal-sessions",
            PortalSessionsPath, body, root => WebAddress(Text(root, "data", "urls", "general", "overview")),
            cancellationToken);
    }

    /// <summary>
    ///     Reads the price of every id a price map holds (<c>GET /prices</c> filtered by <c>id</c>), page by page
    ///     until Paddle says no other follows (FR-PR-01), and reports each under the plan code and cycle, or the
    ///     one-off product code, the map holds its id for (FR-PR-02).
    /// </summary>
    /// <remarks>
    ///     <para>
    ///         The ids are asked for in the map's order, <see cref="PricesPerRequest" /> to a listing, so a map of
    ///         more ids is read with more than one listing. A page is followed by another only when its
    ///         <c>meta.pagination.has_more</c> is true; the next is asked for with the same filter, after the id of
    ///         the page's last price. The address Paddle gives for the next page is never asked for: the API key
    ///         goes nowhere a response names.
    ///     </para>
    ///     <para>
    ///         A listing filtered by ids holds no more prices than ids, so it ends within as many pages as it asks
    ///         for ids, and one more that is empty. One that says yet another page follows, or says so on a page
    ///         with no price to ask the next after, is not what was asked.
    ///     </para>
    /// </remarks>
    /// <param name="prices">The price map: its ids are asked for, and it says what each listed price is.</param>
    /// <param name="cancellationToken">The caller's token.</param>
    /// <returns>
    ///     Ok with one <see cref="Price" /> for each listed price the map holds, in the order Paddle listed them,
    ///     each with one amount: its <c>unit_price</c>'s <c>amount</c>, a whole number of minor units, in its
    ///     <c>currency_code</c> (FR-PR-04); an amount Paddle overrides it with for a country is not reported. A
    ///     listed price the map does not hold is left out, whatever else it holds (FR-PR-03), and a price of the map
    ///     Paddle does not list, as one that is archived, is not in the answer. Ok with no price, and no call, for a
    ///     map that holds none. Unavailable when a listed price has no id, or one of the map has no amount that is a
    ///     string of digits or no currency of three letters (FR-PR-05). A page that is refused or fails is the whole
    ///     read's answer: no price of the pages read before it is answered.
    /// </returns>
    public async Task<BillingResult<IReadOnlyList<Price>>> GetPricesAsync(PlanMap prices,
        CancellationToken cancellationToken)
    {
        var listed = new List<Price>();

        foreach (var ids in prices.ProviderIds.Chunk(PricesPerRequest))
        {
            var listing = $"{PricesPath}?id={string.Join(',', ids.Select(Uri.EscapeDataString))}" +
                          $"&per_page={PricesPerRequest}";
            string? after = null;
            var pagesLeft = ids.Length + 1;

            do
            {
                var mayGoOn = --pagesLeft > 0;
                var page = await SendAsync(HttpMethod.Get,
                    after is null ? listing : $"{listing}&after={Uri.EscapeDataString(after)}", PricesPath, null,
                    root => ReadPrices(root, prices, mayGoOn), cancellationToken);

                if (page.Outcome != BillingOutcomes.Ok)
                {
                    return page.Outcome == BillingOutcomes.Rejected
                        ? BillingResult<IReadOnlyList<Price>>.Rejected(page.ErrorCode)
                        : BillingResult<IReadOnlyList<Price>>.Unavailable();
                }

                listed.AddRange(page.Value!.Prices);
                after = page.Value.After;
            } while (after is not null);
        }

        return BillingResult<IReadOnlyList<Price>>.Ok(listed);
    }

    /// <summary>
    ///     Whether an id, escaped, is one segment of a path, so that a request for it goes to the one resource it
    ///     names. An empty id leaves the path at its collection; <c>.</c> and <c>..</c>, which escaping leaves as they
    ///     are, are resolved away before a request is sent, to the collection and to what is above it.
    /// </summary>
    /// <param name="id">The id, as the app gave it.</param>
    /// <returns>False for an empty id, <c>.</c> and <c>..</c>; true for any other.</returns>
    public static bool IsOneSegment(string id) => id.Length > 0 && id != "." && id != "..";

    private static CheckoutSession? ReadSession(JsonElement root) =>
        Text(root, "data", "id") is { Length: > 0 } id &&
        WebAddress(Text(root, "data", "checkout", "url")) is { } url
            ? CheckoutSession.Embedded(id, url)
            : null;

    // An address Paddle answered, when it is an absolute web address; null for any other text and for none. A web
    // address only: on Linux a path such as /checkout parses as an absolute file address.
    private static Uri? WebAddress(string? text) =>
        Uri.TryCreate(text, UriKind.Absolute, out var url) &&
        (url.Scheme == Uri.UriSchemeHttps || url.Scheme == Uri.UriSchemeHttp)
            ? url
            : null;

    // The first customer listed with the email asked and an id. Paddle's filter is exact, and the email is compared
    // again here: a customer with another email is never taken for the one asked.
    private static PaddleCustomerMatch? ReadMatch(JsonElement root, string email)
    {
        if (Member(root, "data") is not { ValueKind: JsonValueKind.Array } listed)
        {
            return null;
        }

        foreach (var customer in listed.EnumerateArray())
        {
            if (Text(customer, "id") is { Length: > 0 } id &&
                string.Equals(Text(customer, "email"), email, StringComparison.OrdinalIgnoreCase))
            {
                return new PaddleCustomerMatch(id);
            }
        }

        return new PaddleCustomerMatch(null);
    }

    // The item a subscription is billed for: its first, with its price's id and its seats. One without either is no
    // subscription the package can change: what it does not change would be sent as a guess.
    private static PaddleSubscriptionItem? ReadItem(JsonElement root) =>
        Member(root, "data") is { } subscription && FirstItem(subscription) is { } item &&
        Text(item, "price", "id") is { Length: > 0 } priceId && Quantity(item) is { } quantity
            ? new PaddleSubscriptionItem(priceId, quantity)
            : null;

    // One page of a listing of prices: each price the map holds, as the contract reports it, and the id to ask the
    // next page after when Paddle says one follows. A price the map does not hold is left out unread; one without an
    // id cannot be told from a price of the map, and one of the map without its amount or its currency cannot be
    // reported: neither is passed over. Nor is a page that says another follows when it has no price to ask it
    // after, or when the listing may not go on.
    private static PaddlePricePage? ReadPrices(JsonElement root, PlanMap map, bool mayGoOn)
    {
        if (Member(root, "data") is not { ValueKind: JsonValueKind.Array } listed)
        {
            return null;
        }

        var prices = new List<Price>();
        string? last = null;

        foreach (var price in listed.EnumerateArray())
        {
            if (Text(price, "id") is not { Length: > 0 } id)
            {
                return null;
            }

            last = id;

            if (map.Find(id) is not { } entry)
            {
                continue;
            }

            if (UnitPrice(price) is not { } amount)
            {
                return null;
            }

            prices.Add(new Price(entry.Code, entry.Cycle, [amount]));
        }

        if (Member(root, "meta", "pagination", "has_more") is not { ValueKind: JsonValueKind.True })
        {
            return new PaddlePricePage(prices, null);
        }

        return mayGoOn && last is not null ? new PaddlePricePage(prices, last) : null;
    }

    // A price's own amount: Paddle writes a whole number of minor units as a string of digits, and the currency as
    // three letters. Null for anything else: an amount is never rounded, nor a currency guessed.
    private static PriceAmount? UnitPrice(JsonElement price) =>
        long.TryParse(Text(price, "unit_price", "amount"), NumberStyles.None, CultureInfo.InvariantCulture,
            out var amount) &&
        Text(price, "unit_price", "currency_code") is { Length: 3 } currency && currency.All(char.IsAsciiLetter)
            ? new PriceAmount(amount, currency)
            : null;

    // The result of a change that reads nothing back: true when Paddle answered that it made it.
    private static BillingResult<bool> Done<T>(BillingResult<T> sent) => sent.Outcome switch
    {
        BillingOutcomes.Ok => BillingResult<bool>.Ok(true),
        BillingOutcomes.Rejected => BillingResult<bool>.Rejected(sent.ErrorCode),
        _ => BillingResult<bool>.Unavailable()
    };

    // A read answered with a status the package does not map: logged by the path template, never with the id. A
    // status is Paddle's word, not the customer's: it is safe to log.
    private void Unmapped(string template, string status) => logger.LogWarning(
        "Paddle answered {Method} /{Path} with a status the package does not map: {RawStatus}", HttpMethod.Get,
        template, status);

    /// <summary>
    ///     Paddle's subscription statuses, one to one (FR-WH-08): the one map of them, which the reading of a
    ///     subscription's event and the read of whether a subscription is canceled (FR-SU-07) share.
    /// </summary>
    /// <param name="status">The subscription's status, exactly as Paddle wrote it.</param>
    /// <returns>
    ///     The neutral state; Unknown for any status that is none of <c>trialing</c>, <c>active</c>,
    ///     <c>past_due</c>, <c>paused</c> and <c>canceled</c>, written as Paddle writes them.
    /// </returns>
    internal static SubscriptionStates SubscriptionStateOf(string status) => status switch
    {
        "trialing" => SubscriptionStates.Trialing,
        "active" => SubscriptionStates.Active,
        "past_due" => SubscriptionStates.PastDue,
        "paused" => SubscriptionStates.Paused,
        "canceled" => SubscriptionStates.Canceled,
        _ => SubscriptionStates.Unknown
    };

    /// <summary>The first of a subscription's or a transaction's items: the one the package sold.</summary>
    /// <param name="entity">The subscription or the transaction, as Paddle writes it.</param>
    /// <returns>The item; null when there is none or the first is no object.</returns>
    internal static JsonElement? FirstItem(JsonElement entity) =>
        Member(entity, "items") is { ValueKind: JsonValueKind.Array } items && items.GetArrayLength() > 0 &&
        items[0].ValueKind == JsonValueKind.Object
            ? items[0]
            : null;

    /// <summary>An item's seats or units.</summary>
    /// <param name="item">The item, as Paddle writes it.</param>
    /// <returns>The quantity; null when it is no whole number of at least one.</returns>
    internal static int? Quantity(JsonElement item) =>
        Member(item, "quantity") is { ValueKind: JsonValueKind.Number } number &&
        number.TryGetInt32(out var quantity) && quantity >= 1
            ? quantity
            : null;

    /// <summary>The member a path of names leads to, through objects only.</summary>
    /// <param name="element">Where the path starts.</param>
    /// <param name="path">The names, outermost first.</param>
    /// <returns>The member; null when a name is missing or what holds it is no object.</returns>
    internal static JsonElement? Member(JsonElement element, params string[] path)
    {
        foreach (var name in path)
        {
            if (element.ValueKind != JsonValueKind.Object || !element.TryGetProperty(name, out element))
            {
                return null;
            }
        }

        return element;
    }

    /// <summary>The text a path of names leads to.</summary>
    /// <param name="element">Where the path starts.</param>
    /// <param name="path">The names, outermost first.</param>
    /// <returns>The text; null when the member is missing or is no text.</returns>
    internal static string? Text(JsonElement element, params string[] path) =>
        Member(element, path) is { ValueKind: JsonValueKind.String } text ? text.GetString() : null;

    /// <summary>Sends one call and turns Paddle's answer into the contract's result.</summary>
    /// <param name="method">The HTTP method.</param>
    /// <param name="path">The path as sent, with its ids and its query.</param>
    /// <param name="template">
    ///     The path as logged: with <c>{id}</c> in place of each id and without its query, since a customer's or a
    ///     subscription's id, and an email, identify a paying person.
    /// </param>
    /// <param name="body">The JSON body, if any.</param>
    /// <param name="read">
    ///     Reads what the call asked for from a 2xx answer; null when the answer does not hold it.
    /// </param>
    /// <param name="cancellationToken">The caller's token: cancelling it is the only way this throws.</param>
    /// <typeparam name="T">What the call asks for.</typeparam>
    private async Task<BillingResult<T>> SendAsync<T>(HttpMethod method, string path, string template, object? body,
        Func<JsonElement, T?> read, CancellationToken cancellationToken) where T : class
    {
        using var request = new HttpRequestMessage(method, path);

        if (body is not null)
        {
            request.Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");
        }

        try
        {
            using var response = await http.SendAsync(request, cancellationToken);
            var status = (int)response.StatusCode;
            var text = await response.Content.ReadAsStringAsync(cancellationToken);

            if (response.IsSuccessStatusCode)
            {
                if (Parsed(text, read) is { } value)
                {
                    return BillingResult<T>.Ok(value);
                }

                logger.LogWarning("Paddle answered {Method} /{Path} with {Status}, but not what was asked", method,
                    template, status);

                return BillingResult<T>.Unavailable();
            }

            if (status is >= 400 and < 500)
            {
                var code = Parsed(text, root => Text(root, "error", "code"));

                if (code is null)
                {
                    logger.LogWarning("Paddle refused {Method} /{Path} with {Status} and no error code", method,
                        template, status);
                }
                else
                {
                    logger.LogWarning("Paddle refused {Method} /{Path} with {Status} {ErrorCode}", method, template,
                        status, code);
                }

                return BillingResult<T>.Rejected(code);
            }

            logger.LogWarning("Paddle failed {Method} /{Path} with {Status}", method, template, status);

            return BillingResult<T>.Unavailable();
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning("Paddle timed out on {Method} /{Path}", method, template);

            return BillingResult<T>.Unavailable();
        }
        catch (HttpRequestException)
        {
            // Never the exception: its message could carry the address, and the address an id or an email.
            logger.LogWarning("Paddle was unreachable on {Method} /{Path}", method, template);

            return BillingResult<T>.Unavailable();
        }
    }

    private static T? Parsed<T>(string text, Func<JsonElement, T?> read) where T : class
    {
        try
        {
            using var document = JsonDocument.Parse(text);

            return read(document.RootElement);
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
