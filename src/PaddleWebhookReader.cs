using System.Globalization;
using System.Text.Json;

namespace ArturRios.Billing.Paddle;

/// <summary>
///     Authenticates a Paddle webhook request and reads its payload into a neutral event, acting on nothing (UC-11).
///     Every <c>subscription.*</c> event carries the subscription in its <c>data</c>, read through
///     <c>data.status</c>; a <c>transaction.completed</c> event whose transaction belongs to no subscription carries a
///     one-off purchase; any other event carries neither. The reference in the custom data is reported only with its
///     valid proof.
/// </summary>
/// <remarks>
///     Reading never throws and logs nothing: a request that is not authentic is Invalid, and an authentic one whose
///     body is not an event the contract knows is Unreadable. The body is parsed only once its signature verifies.
/// </remarks>
/// <param name="options">The checked settings: the webhook secret and the price map.</param>
/// <param name="proofOptions">How a reference's proof is verified, and where both travel in the custom data.</param>
internal sealed class PaddleWebhookReader(PaddleOptions options, ReferenceProofOptions proofOptions)
{
    private const string SubscriptionEventPrefix = "subscription.";
    private const string TransactionCompleted = "transaction.completed";

    // The action of a scheduled change that ends a subscription when its period does.
    private const string Cancel = "cancel";

    /// <summary>Reads one webhook request.</summary>
    /// <param name="headers">The request's headers, their names in any case.</param>
    /// <param name="body">The request's raw body, exactly as received.</param>
    /// <param name="now">The time the signature's is held against: the caller's, never the system clock's.</param>
    /// <returns>Invalid, Unreadable, or one Event.</returns>
    public WebhookReading Read(IReadOnlyDictionary<string, string> headers, string body, DateTimeOffset now)
    {
        if (body is null ||
            !PaddleSignature.IsValid(PaddleSignature.HeaderIn(headers), body, options.WebhookSecret, now))
        {
            return WebhookReading.Invalid.Instance;
        }

        try
        {
            using var document = JsonDocument.Parse(body);

            return ReadEvent(document.RootElement) is { } billingEvent
                ? new WebhookReading.Event(billingEvent)
                : WebhookReading.Unreadable.Instance;
        }
        catch (JsonException)
        {
            return WebhookReading.Unreadable.Instance;
        }
    }

    // The event of a body, or null when the body is none: not an object, or without the id, the type or the time
    // every event of Paddle's carries (FR-WH-06), or of a kind the package reads whose data cannot be read.
    private BillingProviderEvent? ReadEvent(JsonElement root)
    {
        if (PaddleClient.Text(root, "event_id") is not { } eventId || string.IsNullOrWhiteSpace(eventId) ||
            PaddleClient.Text(root, "event_type") is not { } eventType || string.IsNullOrWhiteSpace(eventType) ||
            Time(PaddleClient.Text(root, "occurred_at")) is not { } occurredAt)
        {
            return null;
        }

        var data = PaddleClient.Member(root, "data") ?? default;

        if (eventType.StartsWith(SubscriptionEventPrefix, StringComparison.Ordinal))
        {
            return ReadSubscription(data) is { } subscription
                ? new BillingProviderEvent(eventId, eventType, occurredAt, subscription)
                : null;
        }

        // A completed transaction of a subscription is that subscription's own events' to report.
        if (eventType == TransactionCompleted &&
            PaddleClient.Member(data, "subscription_id") is not { ValueKind: not JsonValueKind.Null })
        {
            return ReadPurchase(data) is { } purchase
                ? new BillingProviderEvent(eventId, eventType, occurredAt, purchase: purchase)
                : null;
        }

        return new BillingProviderEvent(eventId, eventType, occurredAt);
    }

    // A subscription needs its id, its status and its seats; the rest is reported when Paddle gives it. A status
    // Paddle does not document is Unknown, never a guess, and the status itself is always kept (FR-WH-08, FR-WH-09).
    private ProviderSubscription? ReadSubscription(JsonElement data)
    {
        if (PaddleClient.Text(data, "id") is not { } id || string.IsNullOrWhiteSpace(id) ||
            PaddleClient.Text(data, "status") is not { } status || string.IsNullOrWhiteSpace(status) ||
            FirstItem(data) is not { } item || Quantity(item) is not { } quantity)
        {
            return null;
        }

        // Only a plan's price names a plan: a price the map does not hold, or holds as a one-off product's, names
        // none (FR-WH-10).
        var plan = PaddleClient.Text(item, "price", "id") is { } priceId && options.Prices.Find(priceId) is
        { Cycle: not null } mapped
            ? mapped
            : null;
        var cancels = PaddleClient.Text(data, "scheduled_change", "action") == Cancel;

        return new ProviderSubscription
        {
            Id = id,
            CustomerId = PaddleClient.Text(data, "customer_id"),
            State = StateOf(status),
            RawStatus = status,
            PlanCode = plan?.Code,
            Cycle = plan?.Cycle,
            Quantity = quantity,
            TrialEndsAt = Time(PaddleClient.Text(item, "trial_dates", "ends_at")),
            PeriodEndsAt = Time(PaddleClient.Text(data, "current_billing_period", "ends_at")),
            CancelsAtPeriodEnd = cancels,
            CancelsAt = cancels ? Time(PaddleClient.Text(data, "scheduled_change", "effective_at")) : null,
            Reference = VerifiedReference(data)
        };
    }

    // A purchase needs its id, its units, what was paid and in which currency (FR-WH-16). Paddle writes an amount as
    // text, in the currency's minor units.
    private ProviderPurchase? ReadPurchase(JsonElement data)
    {
        if (PaddleClient.Text(data, "id") is not { } id || string.IsNullOrWhiteSpace(id) ||
            FirstItem(data) is not { } item || Quantity(item) is not { } quantity ||
            !long.TryParse(PaddleClient.Text(data, "details", "totals", "grand_total"), NumberStyles.None,
                CultureInfo.InvariantCulture, out var amount) ||
            PaddleClient.Text(data, "currency_code") is not { Length: 3 } currency ||
            !currency.All(char.IsAsciiLetter))
        {
            return null;
        }

        // Only a one-off product's price names a product.
        var product = PaddleClient.Text(item, "price", "id") is { } priceId && options.Prices.Find(priceId) is
        { Cycle: null } mapped
            ? mapped
            : null;

        return new ProviderPurchase
        {
            Id = id,
            CustomerId = PaddleClient.Text(data, "customer_id"),
            ProductCode = product?.Code,
            Quantity = quantity,
            Amount = amount,
            CurrencyCode = currency,
            Reference = VerifiedReference(data)
        };
    }

    // Paddle's subscription statuses, one to one (FR-WH-08).
    private static SubscriptionStates StateOf(string status) => status switch
    {
        "trialing" => SubscriptionStates.Trialing,
        "active" => SubscriptionStates.Active,
        "past_due" => SubscriptionStates.PastDue,
        "paused" => SubscriptionStates.Paused,
        "canceled" => SubscriptionStates.Canceled,
        _ => SubscriptionStates.Unknown
    };

    // Anyone can open a checkout of their own naming any reference; only one the package opened carries its proof.
    // Without it the event names no reference, and the app resolves it by its ids alone (FR-WH-15).
    private string? VerifiedReference(JsonElement data)
    {
        var reference = PaddleClient.Text(data, "custom_data", proofOptions.ReferenceField);
        var proof = PaddleClient.Text(data, "custom_data", proofOptions.ProofField);

        return ReferenceProof.Verifies(reference, proof, options.WebhookSecret, proofOptions) ? reference : null;
    }

    // The first of a subscription's or a transaction's items: the one the package sold.
    private static JsonElement? FirstItem(JsonElement data) =>
        PaddleClient.Member(data, "items") is { ValueKind: JsonValueKind.Array } items && items.GetArrayLength() > 0 &&
        items[0].ValueKind == JsonValueKind.Object
            ? items[0]
            : null;

    // An item's seats or units: a whole number, at least one.
    private static int? Quantity(JsonElement item) =>
        PaddleClient.Member(item, "quantity") is { ValueKind: JsonValueKind.Number } number &&
        number.TryGetInt32(out var quantity) && quantity >= 1
            ? quantity
            : null;

    // A time of Paddle's, which writes RFC 3339 in UTC; null when there is none or it is no time.
    private static DateTimeOffset? Time(string? text) =>
        DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var time)
            ? time.ToUniversalTime()
            : null;
}
