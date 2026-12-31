using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ArturRios.Billing.Testing;

namespace ArturRios.Billing.Paddle.Tests.Support;

/// <summary>
///     Paddle's webhook payloads, as its notifications carry them, and their signature, made here the way Paddle makes
///     it: independently of the package. Every id is made up for the tests and is none of Paddle's.
/// </summary>
public static class PaddleEvents
{
    /// <summary>The header Paddle signs a notification in.</summary>
    public const string SignatureHeader = "Paddle-Signature";

    /// <summary>A price id no price map of the tests holds.</summary>
    public const string UnmappedPriceId = "pri_fake_mapped_to_nothing";

    public const string EventId = "evt_fake_0001";
    public const string SubscriptionId = "sub_fake_0001";
    public const string TransactionId = "txn_fake_0001";
    public const string CustomerId = "ctm_fake_0001";

    /// <summary>When the sample events occurred, as Paddle writes a time: RFC 3339, in microseconds.</summary>
    public const string OccurredAt = "2026-12-05T10:00:00.000000Z";

    /// <summary>When the sample subscription's period ends.</summary>
    public const string PeriodEndsAt = "2027-01-05T10:00:00.000000Z";

    private static readonly JsonSerializerOptions s_json = new() { WriteIndented = false };

    /// <summary>
    ///     A <c>subscription.*</c> notification. The subscription has one item, of <paramref name="priceId" /> and
    ///     <paramref name="quantity" />; a null <paramref name="periodEndsAt" /> writes no billing period, as Paddle
    ///     does for a paused or canceled subscription; <paramref name="scheduledAction" /> writes a scheduled change
    ///     taking effect at <paramref name="scheduledAt" />; and <paramref name="customData" /> is written as given,
    ///     null as Paddle's <c>null</c>.
    /// </summary>
    public static string Subscription(
        string eventType = "subscription.updated",
        string status = "active",
        string priceId = PaddleSettings.GrowthYearly,
        int quantity = 1,
        string subscriptionId = SubscriptionId,
        string customerId = CustomerId,
        string eventId = EventId,
        string occurredAt = OccurredAt,
        string? periodEndsAt = PeriodEndsAt,
        string? trialEndsAt = null,
        string? scheduledAction = null,
        string? scheduledAt = null,
        IReadOnlyDictionary<string, string>? customData = null) =>
        Notification(eventId, eventType, occurredAt, SubscriptionData(subscriptionId, status, customerId,
            [SubscriptionItem(priceId, quantity, trialEndsAt)], periodEndsAt, scheduledAction, scheduledAt,
            customData));

    /// <summary>A subscription notification whose <c>data</c> is exactly what the test gives.</summary>
    public static string SubscriptionWith(Dictionary<string, object?> data,
        string eventType = "subscription.updated") => Notification(EventId, eventType, OccurredAt, data);

    /// <summary>The <c>data</c> of a subscription notification, for a test to change before it is sent.</summary>
    public static Dictionary<string, object?> SubscriptionData(
        string subscriptionId = SubscriptionId,
        string status = "active",
        string customerId = CustomerId,
        IReadOnlyList<Dictionary<string, object?>>? items = null,
        string? periodEndsAt = PeriodEndsAt,
        string? scheduledAction = null,
        string? scheduledAt = null,
        IReadOnlyDictionary<string, string>? customData = null) => new()
        {
            ["id"] = subscriptionId,
            ["items"] = items ?? [SubscriptionItem(PaddleSettings.GrowthYearly, 1, null)],
            ["status"] = status,
            ["discount"] = null,
            ["paused_at"] = null,
            ["address_id"] = "add_fake_0001",
            ["created_at"] = "2026-11-05T10:00:00.000000Z",
            ["started_at"] = "2026-11-05T10:00:00.000000Z",
            ["updated_at"] = OccurredAt,
            ["business_id"] = null,
            ["canceled_at"] = null,
            ["custom_data"] = customData,
            ["customer_id"] = customerId,
            ["import_meta"] = null,
            ["billing_cycle"] = new Dictionary<string, object?> { ["interval"] = "year", ["frequency"] = 1 },
            ["currency_code"] = "USD",
            ["next_billed_at"] = periodEndsAt,
            ["collection_mode"] = "automatic",
            ["first_billed_at"] = "2026-11-05T10:00:00.000000Z",
            ["scheduled_change"] = scheduledAction is null
                ? null
                : new Dictionary<string, object?>
                {
                    ["action"] = scheduledAction,
                    ["resume_at"] = null,
                    ["effective_at"] = scheduledAt
                },
            ["current_billing_period"] = periodEndsAt is null
                ? null
                : new Dictionary<string, object?>
                {
                    ["ends_at"] = periodEndsAt,
                    ["starts_at"] = "2026-12-05T10:00:00.000000Z"
                }
        };

    /// <summary>One item of a subscription: its price, with the price's id, and how many seats.</summary>
    public static Dictionary<string, object?> SubscriptionItem(string priceId, int quantity, string? trialEndsAt) =>
        new()
        {
            ["price"] = Price(priceId),
            ["status"] = trialEndsAt is null ? "active" : "trialing",
            ["quantity"] = quantity,
            ["recurring"] = true,
            ["created_at"] = "2026-11-05T10:00:00.000000Z",
            ["updated_at"] = OccurredAt,
            ["trial_dates"] = trialEndsAt is null
                ? null
                : new Dictionary<string, object?>
                {
                    ["ends_at"] = trialEndsAt,
                    ["starts_at"] = "2026-11-05T10:00:00.000000Z"
                },
            ["next_billed_at"] = PeriodEndsAt,
            ["previously_billed_at"] = "2026-11-05T10:00:00.000000Z"
        };

    /// <summary>
    ///     A <c>transaction.*</c> notification: one item of <paramref name="priceId" /> and
    ///     <paramref name="quantity" />, paid <paramref name="grandTotal" /> in <paramref name="currency" />. A null
    ///     <paramref name="subscriptionId" /> is a one-off purchase; with one, the transaction is a subscription's.
    /// </summary>
    public static string Transaction(
        string eventType = "transaction.completed",
        string transactionId = TransactionId,
        string priceId = PaddleSettings.Ebook,
        int quantity = 1,
        string grandTotal = "1900",
        string currency = "USD",
        string? subscriptionId = null,
        string? customerId = CustomerId,
        string eventId = EventId,
        string occurredAt = OccurredAt,
        IReadOnlyDictionary<string, string>? customData = null) =>
        Notification(eventId, eventType, occurredAt, TransactionData(transactionId, priceId, quantity, grandTotal,
            currency, subscriptionId, customerId, customData));

    /// <summary>A transaction notification whose <c>data</c> is exactly what the test gives.</summary>
    public static string TransactionWith(Dictionary<string, object?> data,
        string eventType = "transaction.completed") => Notification(EventId, eventType, OccurredAt, data);

    /// <summary>The <c>data</c> of a transaction notification, for a test to change before it is sent.</summary>
    public static Dictionary<string, object?> TransactionData(
        string transactionId = TransactionId,
        string priceId = PaddleSettings.Ebook,
        int quantity = 1,
        string grandTotal = "1900",
        string currency = "USD",
        string? subscriptionId = null,
        string? customerId = CustomerId,
        IReadOnlyDictionary<string, string>? customData = null) => new()
        {
            ["id"] = transactionId,
            ["items"] = new[]
            {
                new Dictionary<string, object?>
                {
                    ["price"] = Price(priceId),
                    ["quantity"] = quantity,
                    ["proration"] = null
                }
            },
            ["origin"] = "api",
            ["status"] = "completed",
            ["details"] = new Dictionary<string, object?>
            {
                ["totals"] = new Dictionary<string, object?>
                {
                    ["fee"] = "0",
                    ["tax"] = "0",
                    ["total"] = grandTotal,
                    ["credit"] = "0",
                    ["balance"] = "0",
                    ["discount"] = "0",
                    ["earnings"] = grandTotal,
                    ["subtotal"] = grandTotal,
                    ["grand_total"] = grandTotal,
                    ["currency_code"] = currency
                }
            },
            ["checkout"] = new Dictionary<string, object?>
            {
                ["url"] = $"{PaddleSettings.CheckoutUrl}?_ptxn={transactionId}"
            },
            ["billed_at"] = OccurredAt,
            ["created_at"] = "2026-12-05T09:55:00.000000Z",
            ["updated_at"] = OccurredAt,
            ["custom_data"] = customData,
            ["customer_id"] = customerId,
            ["discount_id"] = null,
            ["currency_code"] = currency,
            ["billing_period"] = null,
            ["collection_mode"] = "automatic",
            ["subscription_id"] = subscriptionId
        };

    /// <summary>A notification of any type, about whatever <paramref name="data" /> is.</summary>
    public static string Notification(string eventId, string eventType, string occurredAt, object? data) =>
        JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["event_id"] = eventId,
            ["event_type"] = eventType,
            ["occurred_at"] = occurredAt,
            ["notification_id"] = "ntf_fake_0001",
            ["data"] = data
        }, s_json);

    /// <summary>A time as Paddle writes it: RFC 3339, in UTC, in microseconds.</summary>
    public static string Time(DateTimeOffset time) =>
        time.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.ffffff'Z'", CultureInfo.InvariantCulture);

    /// <summary>
    ///     The custom data a checkout of the package carries and Paddle returns in its events: the reference and its
    ///     proof, under the names of <paramref name="options" />. The proof is the core's, under
    ///     <paramref name="secret" />, unless the test gives another; with <paramref name="withProof" /> false there
    ///     is none.
    /// </summary>
    public static Dictionary<string, string> CustomData(string reference,
        string secret = PaddleSettings.WebhookSecret, ReferenceProofOptions? options = null, string? proof = null,
        bool withProof = true)
    {
        var names = options ?? ReferenceProofOptions.Default;
        var custom = new Dictionary<string, string> { [names.ReferenceField] = reference };

        if (withProof)
        {
            custom[names.ProofField] = proof ?? ReferenceProof.Sign(reference, secret, names);
        }

        return custom;
    }

    /// <summary>
    ///     The <c>Paddle-Signature</c> header of <paramref name="body" />, signed with <paramref name="secret" /> at
    ///     <paramref name="at" />: <c>ts=&lt;unix&gt;;h1=&lt;hex&gt;</c>.
    /// </summary>
    public static string Sign(string body, string secret, DateTimeOffset at)
    {
        var timestamp = at.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);

        return $"ts={timestamp};h1={Hash(timestamp, body, secret)}";
    }

    /// <summary>One <c>h1</c>: the HMAC-SHA256 of <c>"{timestamp}:{body}"</c> under the secret, in lowercase hex.</summary>
    public static string Hash(string timestamp, string body, string secret) => Convert.ToHexStringLower(
        HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), Encoding.UTF8.GetBytes($"{timestamp}:{body}")));

    /// <summary>
    ///     The headers of a webhook request signed at <paramref name="at" />, in a dictionary that matches names in
    ///     any case, as <see cref="WebhookHeaders" /> builds one.
    /// </summary>
    public static IReadOnlyDictionary<string, string> Headers(string body, DateTimeOffset at,
        string secret = PaddleSettings.WebhookSecret) =>
        WebhookHeaders.From(new Dictionary<string, string> { [SignatureHeader] = Sign(body, secret, at) });

    /// <summary>A signer of Paddle's, for the conformance kit: it signs any body, at any time.</summary>
    public static IWebhookSigner Signer(string secret) => new PaddleSigner(secret);

    private static Dictionary<string, object?> Price(string priceId) => new()
    {
        ["id"] = priceId,
        ["name"] = "A price of the tests",
        ["type"] = "standard",
        ["status"] = "active",
        ["product_id"] = "pro_fake_0001",
        ["unit_price"] = new Dictionary<string, object?> { ["amount"] = "1900", ["currency_code"] = "USD" },
        ["custom_data"] = null
    };

    private sealed class PaddleSigner(string secret) : IWebhookSigner
    {
        public string SignatureHeaderName => SignatureHeader;

        public IReadOnlyDictionary<string, string> Sign(string body, DateTimeOffset at) =>
            new Dictionary<string, string> { [SignatureHeader] = PaddleEvents.Sign(body, secret, at) };
    }
}
