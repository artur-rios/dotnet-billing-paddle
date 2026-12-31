using ArturRios.Billing.Paddle.Tests.Support;

namespace ArturRios.Billing.Paddle.Tests;

/// <summary>
///     UC-11, the reading of an authentic webhook: every <c>subscription.*</c> event is read through
///     <c>data.status</c>, a completed one-off transaction is a purchase, anything else is an event about neither, and
///     the reference is reported only with its proof (FR-WH-06 – FR-WH-18, BR-11 – BR-14, BR-23, BR-24). The payloads
///     are <see cref="PaddleEvents" />', signed the way Paddle signs them.
/// </summary>
[Trait("Category", "Unit")]
public sealed class PaddleWebhookReaderTests
{
    private const string Reference = "order-1";
    private const string AnotherSecret = "pdl_ntfset_fake_of_another_destination";

    private static readonly DateTimeOffset s_now = new(2026, 12, 5, 12, 0, 0, TimeSpan.Zero);

    private static readonly ReferenceProofOptions s_otherProofOptions = new()
    {
        Label = "tests/reference-proof/v1",
        ReferenceField = "customerAccountId",
        ProofField = "customerAccountProof"
    };

    private static WebhookReading Read(string body, IReadOnlyDictionary<string, string>? headers = null,
        ReferenceProofOptions? proofOptions = null) =>
        new PaddleWebhookReader(PaddleSettings.Options(), proofOptions ?? ReferenceProofOptions.Default)
            .Read(headers ?? PaddleEvents.Headers(body, s_now), body, s_now);

    private static BillingProviderEvent EventOf(string body, ReferenceProofOptions? proofOptions = null) =>
        Assert.IsType<WebhookReading.Event>(Read(body, proofOptions: proofOptions)).BillingEvent;

    private static ProviderSubscription SubscriptionOf(string body, ReferenceProofOptions? proofOptions = null)
    {
        var read = EventOf(body, proofOptions);
        Assert.Null(read.Purchase);

        return Assert.IsType<ProviderSubscription>(read.Subscription);
    }

    private static ProviderPurchase PurchaseOf(string body, ReferenceProofOptions? proofOptions = null)
    {
        var read = EventOf(body, proofOptions);
        Assert.Null(read.Subscription);

        return Assert.IsType<ProviderPurchase>(read.Purchase);
    }

    [Fact]
    public void GivenASubscriptionUpdatedActive_WhenRead_ThenAnActiveSubscriptionWithPlanCycleQuantityAndPeriod()
    {
        // Given (main flow)
        var body = PaddleEvents.Subscription(quantity: 3);

        // When
        var read = EventOf(body);

        // Then (FR-WH-07 – FR-WH-12, FR-WH-18)
        Assert.Equal(PaddleEvents.EventId, read.EventId);
        Assert.Equal("subscription.updated", read.EventType);
        Assert.Equal(new DateTimeOffset(2026, 12, 5, 10, 0, 0, TimeSpan.Zero), read.OccurredAt);
        Assert.Equal(TimeSpan.Zero, read.OccurredAt.Offset);
        Assert.Null(read.Purchase);
        var subscription = Assert.IsType<ProviderSubscription>(read.Subscription);
        Assert.Equal(PaddleEvents.SubscriptionId, subscription.Id);
        Assert.Equal(PaddleEvents.CustomerId, subscription.CustomerId);
        Assert.Equal(SubscriptionStates.Active, subscription.State);
        Assert.Equal("active", subscription.RawStatus);
        Assert.Equal("growth", subscription.PlanCode);
        Assert.Equal(BillingCycles.Yearly, subscription.Cycle);
        Assert.Equal(3, subscription.Quantity);
        Assert.Equal(new DateTimeOffset(2027, 1, 5, 10, 0, 0, TimeSpan.Zero), subscription.PeriodEndsAt);
        Assert.Equal(TimeSpan.Zero, subscription.PeriodEndsAt?.Offset);
        Assert.Null(subscription.TrialEndsAt);
        Assert.False(subscription.CancelsAtPeriodEnd);
        Assert.Null(subscription.CancelsAt);
        Assert.Null(subscription.Reference);
    }

    [Theory]
    [InlineData("subscription.trialing", "trialing", SubscriptionStates.Trialing)]
    [InlineData("subscription.activated", "active", SubscriptionStates.Active)]
    [InlineData("subscription.past_due", "past_due", SubscriptionStates.PastDue)]
    [InlineData("subscription.paused", "paused", SubscriptionStates.Paused)]
    [InlineData("subscription.canceled", "canceled", SubscriptionStates.Canceled)]
    public void GivenADocumentedStatus_WhenRead_ThenItsOwnStateWithTheRawStatus(string eventType, string status,
        SubscriptionStates state)
    {
        // When (FR-WH-08: one to one; Heimdall read trialing as Active and paused as Ended)
        var subscription = SubscriptionOf(PaddleEvents.Subscription(eventType, status));

        // Then
        Assert.Equal(state, subscription.State);
        Assert.Equal(status, subscription.RawStatus);
    }

    [Theory]
    [InlineData("unheard_of")]
    [InlineData("Active")]
    [InlineData("ACTIVE")]
    [InlineData("incomplete")]
    public void GivenAStatusPaddleDoesNotDocument_WhenRead_ThenUnknownWithTheRawStatus(string status)
    {
        // When (AF-04)
        var subscription = SubscriptionOf(PaddleEvents.Subscription(status: status));

        // Then: never a guess, and nothing of the subscription is lost
        Assert.Equal(SubscriptionStates.Unknown, subscription.State);
        Assert.Equal(status, subscription.RawStatus);
        Assert.Equal(PaddleEvents.SubscriptionId, subscription.Id);
        Assert.Equal("growth", subscription.PlanCode);
    }

    [Theory]
    [InlineData("subscription.created")]
    [InlineData("subscription.imported")]
    [InlineData("subscription.resumed")]
    [InlineData("subscription.a_type_paddle_adds_later")]
    public void GivenAnySubscriptionEventType_WhenRead_ThenItCarriesTheSubscription(string eventType)
    {
        // When (FR-WH-07)
        var read = EventOf(PaddleEvents.Subscription(eventType));

        // Then
        Assert.Equal(eventType, read.EventType);
        Assert.Equal(SubscriptionStates.Active, read.Subscription?.State);
    }

    [Theory]
    [InlineData(PaddleSettings.StarterMonthly, "starter", BillingCycles.Monthly)]
    [InlineData(PaddleSettings.StarterYearly, "starter", BillingCycles.Yearly)]
    [InlineData(PaddleSettings.ScaleMonthly, "scale", BillingCycles.Monthly)]
    public void GivenAMappedPriceId_WhenRead_ThenItsPlanCodeAndCycle(string priceId, string planCode,
        BillingCycles cycle)
    {
        // When (FR-WH-10)
        var subscription = SubscriptionOf(PaddleEvents.Subscription(priceId: priceId));

        // Then
        Assert.Equal(planCode, subscription.PlanCode);
        Assert.Equal(cycle, subscription.Cycle);
    }

    [Fact]
    public void GivenAPriceIdThatIsNotInThePriceMap_WhenRead_ThenNoPlanCodeOrCycle()
    {
        // When (AF-06)
        var subscription = SubscriptionOf(PaddleEvents.Subscription(priceId: PaddleEvents.UnmappedPriceId));

        // Then: the rest of the subscription is still reported
        Assert.Null(subscription.PlanCode);
        Assert.Null(subscription.Cycle);
        Assert.Equal(SubscriptionStates.Active, subscription.State);
        Assert.Equal(1, subscription.Quantity);
    }

    [Theory]
    [InlineData("no price")]
    [InlineData("a price with no id")]
    [InlineData("a price id that is no text")]
    public void GivenAnItemThatNamesNoPrice_WhenRead_ThenNoPlanOrProductCodeAndTheRestIsReported(string kind)
    {
        // Given (AF-06): the first item of a subscription and of a one-off purchase, with no price id to look up
        var sold = PaddleEvents.SubscriptionItem(PaddleSettings.GrowthYearly, 2, null);
        var bought = PaddleEvents.SubscriptionItem(PaddleSettings.Ebook, 2, null);

        foreach (var item in new[] { sold, bought })
        {
            switch (kind)
            {
                case "no price":
                    item.Remove("price");
                    break;
                case "a price with no id":
                    item["price"] = new Dictionary<string, object?> { ["name"] = "A price of no id" };
                    break;
                default:
                    item["price"] = new Dictionary<string, object?> { ["id"] = 7 };
                    break;
            }
        }

        var subscribed = PaddleEvents.SubscriptionData();
        subscribed["items"] = new[] { sold };
        var paid = PaddleEvents.TransactionData();
        paid["items"] = new[] { bought };

        // When
        var subscription = SubscriptionOf(PaddleEvents.SubscriptionWith(subscribed));
        var purchase = PurchaseOf(PaddleEvents.TransactionWith(paid));

        // Then
        Assert.Null(subscription.PlanCode);
        Assert.Null(subscription.Cycle);
        Assert.Equal(2, subscription.Quantity);
        Assert.Null(purchase.ProductCode);
        Assert.Equal(2, purchase.Quantity);
    }

    [Fact]
    public void GivenAPriceIdInAnotherCase_WhenRead_ThenNoPlanCode()
    {
        // When: Paddle's ids are compared exactly
        var subscription = SubscriptionOf(
            PaddleEvents.Subscription(priceId: PaddleSettings.GrowthYearly.ToUpperInvariant()));

        // Then
        Assert.Null(subscription.PlanCode);
    }

    [Fact]
    public void GivenASubscriptionToAOneOffProductsPrice_WhenRead_ThenNoPlanCodeOrCycle()
    {
        // When: the price map holds the id, as a product, which is no plan
        var subscription = SubscriptionOf(PaddleEvents.Subscription(priceId: PaddleSettings.Ebook));

        // Then
        Assert.Null(subscription.PlanCode);
        Assert.Null(subscription.Cycle);
    }

    [Fact]
    public void GivenSeveralItems_WhenRead_ThenThePlanAndQuantityAreTheFirstItems()
    {
        // Given (FR-WH-10, FR-WH-11)
        var data = PaddleEvents.SubscriptionData(items:
        [
            PaddleEvents.SubscriptionItem(PaddleSettings.StarterMonthly, 7, null),
            PaddleEvents.SubscriptionItem(PaddleSettings.GrowthYearly, 2, "2027-02-01T00:00:00Z")
        ]);

        // When
        var subscription = SubscriptionOf(PaddleEvents.SubscriptionWith(data));

        // Then
        Assert.Equal("starter", subscription.PlanCode);
        Assert.Equal(BillingCycles.Monthly, subscription.Cycle);
        Assert.Equal(7, subscription.Quantity);
        Assert.Null(subscription.TrialEndsAt);
    }

    [Fact]
    public void GivenATrial_WhenRead_ThenItsEndIsTheFirstItems()
    {
        // Given (FR-WH-14, BR-23): the trial comes from the Paddle price
        var body = PaddleEvents.Subscription("subscription.trialing", "trialing",
            trialEndsAt: "2026-12-19T10:00:00.123456Z");

        // When
        var subscription = SubscriptionOf(body);

        // Then
        Assert.Equal(SubscriptionStates.Trialing, subscription.State);
        Assert.Equal(new DateTimeOffset(2026, 12, 19, 10, 0, 0, TimeSpan.Zero).AddTicks(1234560),
            subscription.TrialEndsAt);
    }

    [Fact]
    public void GivenAScheduledCancellation_WhenRead_ThenItCancelsAtPeriodEndOnThatDate()
    {
        // Given (FR-WH-13): Paddle keeps the subscription active, with a scheduled change
        var body = PaddleEvents.Subscription(scheduledAction: "cancel", scheduledAt: PaddleEvents.PeriodEndsAt);

        // When
        var subscription = SubscriptionOf(body);

        // Then
        Assert.Equal(SubscriptionStates.Active, subscription.State);
        Assert.True(subscription.CancelsAtPeriodEnd);
        Assert.Equal(new DateTimeOffset(2027, 1, 5, 10, 0, 0, TimeSpan.Zero), subscription.CancelsAt);
    }

    [Theory]
    [InlineData("pause")]
    [InlineData("resume")]
    [InlineData("Cancel")]
    public void GivenAScheduledChangeThatIsNoCancellation_WhenRead_ThenItDoesNotCancelAtPeriodEnd(string action)
    {
        // When
        var subscription = SubscriptionOf(
            PaddleEvents.Subscription(scheduledAction: action, scheduledAt: PaddleEvents.PeriodEndsAt));

        // Then
        Assert.False(subscription.CancelsAtPeriodEnd);
        Assert.Null(subscription.CancelsAt);
    }

    [Fact]
    public void GivenAScheduledCancellationWithNoReadableDate_WhenRead_ThenItCancelsAtPeriodEndWithNoDate()
    {
        // When
        var subscription = SubscriptionOf(PaddleEvents.Subscription(scheduledAction: "cancel", scheduledAt: "soon"));

        // Then
        Assert.True(subscription.CancelsAtPeriodEnd);
        Assert.Null(subscription.CancelsAt);
    }

    [Fact]
    public void GivenNoBillingPeriod_WhenRead_ThenNoPeriodEnd()
    {
        // Given: Paddle writes none for a canceled or paused subscription
        var body = PaddleEvents.Subscription("subscription.canceled", "canceled", periodEndsAt: null);

        // When
        var subscription = SubscriptionOf(body);

        // Then
        Assert.Equal(SubscriptionStates.Canceled, subscription.State);
        Assert.Null(subscription.PeriodEndsAt);
    }

    [Fact]
    public void GivenAPeriodEndThatIsNoDate_WhenRead_ThenNoPeriodEnd()
    {
        Assert.Null(SubscriptionOf(PaddleEvents.Subscription(periodEndsAt: "later")).PeriodEndsAt);
    }

    [Fact]
    public void GivenATimeWithAnOffset_WhenRead_ThenItIsTheSameInstantInUtc()
    {
        // When
        var read = EventOf(PaddleEvents.Subscription(occurredAt: "2026-12-05T07:00:00-03:00"));

        // Then
        Assert.Equal(new DateTimeOffset(2026, 12, 5, 10, 0, 0, TimeSpan.Zero), read.OccurredAt);
        Assert.Equal(TimeSpan.Zero, read.OccurredAt.Offset);
    }

    [Fact]
    public void GivenNoCustomerId_WhenRead_ThenTheSubscriptionHasNone()
    {
        // Given
        var data = PaddleEvents.SubscriptionData();
        data.Remove("customer_id");

        // Then
        Assert.Null(SubscriptionOf(PaddleEvents.SubscriptionWith(data)).CustomerId);
    }

    [Fact]
    public void GivenAReferenceWithItsProof_WhenRead_ThenTheReferenceIsReported()
    {
        // Given (FR-WH-15): the custom data a checkout of the package carries, returned by Paddle
        var body = PaddleEvents.Subscription(customData: PaddleEvents.CustomData(Reference));

        // Then
        Assert.Equal(Reference, SubscriptionOf(body).Reference);
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("another reference's")]
    [InlineData("another secret's")]
    [InlineData("another label's")]
    [InlineData("not hex")]
    [InlineData("one character short")]
    [InlineData("one character more")]
    [InlineData("half")]
    [InlineData("upper case")]
    [InlineData("empty")]
    public void GivenAReferenceWithoutAValidProof_WhenRead_ThenNoReferenceIsReported(string kind)
    {
        // Given (AF-05): a stranger opening a checkout of their own can name any reference, but not prove it
        var valid = ReferenceProof.Sign(Reference, PaddleSettings.WebhookSecret);
        var custom = kind switch
        {
            "missing" => PaddleEvents.CustomData(Reference, withProof: false),
            "another reference's" => PaddleEvents.CustomData(Reference,
                proof: ReferenceProof.Sign("order-2", PaddleSettings.WebhookSecret)),
            "another secret's" => PaddleEvents.CustomData(Reference, AnotherSecret),
            "another label's" => PaddleEvents.CustomData(Reference,
                proof: ReferenceProof.Sign(Reference, PaddleSettings.WebhookSecret, s_otherProofOptions)),
            "not hex" => PaddleEvents.CustomData(Reference, proof: new string('z', valid.Length)),
            "one character short" => PaddleEvents.CustomData(Reference, proof: valid[..^1]),
            "one character more" => PaddleEvents.CustomData(Reference, proof: valid + "0"),
            "half" => PaddleEvents.CustomData(Reference, proof: valid[..32]),
            "upper case" => PaddleEvents.CustomData(Reference, proof: valid.ToUpperInvariant()),
            _ => PaddleEvents.CustomData(Reference, proof: "")
        };

        // When
        var subscription = SubscriptionOf(PaddleEvents.Subscription(customData: custom));
        var purchase = PurchaseOf(PaddleEvents.Transaction(customData: custom));

        // Then: read, with no reference; the app resolves the event by its ids alone
        Assert.Null(subscription.Reference);
        Assert.Equal(PaddleEvents.SubscriptionId, subscription.Id);
        Assert.Null(purchase.Reference);
        Assert.Equal(PaddleEvents.TransactionId, purchase.Id);
    }

    [Fact]
    public void GivenAProofAndNoReference_WhenRead_ThenNoReferenceIsReported()
    {
        // Given
        var custom = new Dictionary<string, string>
        {
            [ReferenceProofOptions.DefaultProofField] = ReferenceProof.Sign(Reference, PaddleSettings.WebhookSecret)
        };

        // Then
        Assert.Null(SubscriptionOf(PaddleEvents.Subscription(customData: custom)).Reference);
    }

    [Fact]
    public void GivenCustomDataThatHoldsNoText_WhenRead_ThenNoReferenceIsReportedAndNothingThrows()
    {
        // Given: custom data is free-form, and Paddle's own to return as it was set
        var data = PaddleEvents.SubscriptionData();
        data["custom_data"] = new Dictionary<string, object?>
        {
            [ReferenceProofOptions.DefaultReferenceField] = 42,
            [ReferenceProofOptions.DefaultProofField] = new[] { "not", "a", "proof" }
        };
        var listed = PaddleEvents.SubscriptionData();
        listed["custom_data"] = new[] { Reference };

        // Then
        Assert.Null(SubscriptionOf(PaddleEvents.SubscriptionWith(data)).Reference);
        Assert.Null(SubscriptionOf(PaddleEvents.SubscriptionWith(listed)).Reference);
    }

    [Fact]
    public void GivenTheAppsOwnProofOptions_WhenRead_ThenTheReferenceIsReadUnderTheirNamesAndLabel()
    {
        // Given (FR-RG-16): an app that issued proofs before it adopted the library keeps its names and its label
        var theirs = PaddleEvents.CustomData(Reference, options: s_otherProofOptions);
        var defaults = PaddleEvents.CustomData(Reference);
        var defaultLabel = PaddleEvents.CustomData(Reference, options: s_otherProofOptions,
            proof: ReferenceProof.Sign(Reference, PaddleSettings.WebhookSecret));

        // Then
        Assert.Equal(Reference,
            SubscriptionOf(PaddleEvents.Subscription(customData: theirs), s_otherProofOptions).Reference);
        Assert.Equal(Reference,
            PurchaseOf(PaddleEvents.Transaction(customData: theirs), s_otherProofOptions).Reference);
        Assert.Null(SubscriptionOf(PaddleEvents.Subscription(customData: defaults), s_otherProofOptions).Reference);
        Assert.Null(
            SubscriptionOf(PaddleEvents.Subscription(customData: defaultLabel), s_otherProofOptions).Reference);
        Assert.Null(SubscriptionOf(PaddleEvents.Subscription(customData: theirs)).Reference);
    }

    [Fact]
    public void GivenACompletedTransactionWithNoSubscription_WhenRead_ThenAPurchase()
    {
        // Given (AF-07, FR-WH-16)
        var body = PaddleEvents.Transaction(quantity: 2, grandTotal: "3800",
            customData: PaddleEvents.CustomData(Reference));

        // When
        var read = EventOf(body);

        // Then
        Assert.Equal((PaddleEvents.EventId, "transaction.completed"), (read.EventId, read.EventType));
        Assert.Equal(new DateTimeOffset(2026, 12, 5, 10, 0, 0, TimeSpan.Zero), read.OccurredAt);
        Assert.Null(read.Subscription);
        var purchase = Assert.IsType<ProviderPurchase>(read.Purchase);
        Assert.Equal(PaddleEvents.TransactionId, purchase.Id);
        Assert.Equal(PaddleEvents.CustomerId, purchase.CustomerId);
        Assert.Equal("ebook", purchase.ProductCode);
        Assert.Equal(2, purchase.Quantity);
        Assert.Equal(3800, purchase.Amount);
        Assert.Equal("USD", purchase.CurrencyCode);
        Assert.Equal(Reference, purchase.Reference);
    }

    [Fact]
    public void GivenAPurchaseWithNoSubscriptionIdMemberAtAll_WhenRead_ThenAPurchase()
    {
        // Given
        var data = PaddleEvents.TransactionData();
        data.Remove("subscription_id");
        data.Remove("customer_id");
        data.Remove("custom_data");

        // When
        var purchase = PurchaseOf(PaddleEvents.TransactionWith(data));

        // Then
        Assert.Equal(PaddleEvents.TransactionId, purchase.Id);
        Assert.Null(purchase.CustomerId);
        Assert.Null(purchase.Reference);
    }

    [Theory]
    [InlineData(PaddleEvents.UnmappedPriceId)]
    [InlineData(PaddleSettings.StarterMonthly)]
    public void GivenAPurchaseOfAPriceThatIsNoMappedProduct_WhenRead_ThenAPurchaseWithNoProductCode(string priceId)
    {
        // When (AF-06): an id the price map does not hold, and one it holds as a plan's
        var purchase = PurchaseOf(PaddleEvents.Transaction(priceId: priceId));

        // Then
        Assert.Null(purchase.ProductCode);
        Assert.Equal(1900, purchase.Amount);
    }

    [Theory]
    [InlineData("eur", "EUR")]
    [InlineData("BRL", "BRL")]
    public void GivenAPurchaseInAnotherCurrency_WhenRead_ThenItsCodeInUpperCase(string written, string reported)
    {
        Assert.Equal(reported, PurchaseOf(PaddleEvents.Transaction(currency: written)).CurrencyCode);
    }

    [Fact]
    public void GivenAFreePurchase_WhenRead_ThenAnAmountOfZero()
    {
        Assert.Equal(0, PurchaseOf(PaddleEvents.Transaction(grandTotal: "0")).Amount);
    }

    [Fact]
    public void GivenACompletedTransactionOfASubscription_WhenRead_ThenAnEventAboutNeither()
    {
        // Given (AF-08): the subscription's own events report it
        var body = PaddleEvents.Transaction(priceId: PaddleSettings.GrowthYearly,
            subscriptionId: PaddleEvents.SubscriptionId);

        // When
        var read = EventOf(body);

        // Then
        Assert.Equal("transaction.completed", read.EventType);
        Assert.Null(read.Subscription);
        Assert.Null(read.Purchase);
    }

    [Theory]
    [InlineData("transaction.created")]
    [InlineData("transaction.paid")]
    [InlineData("transaction.billed")]
    [InlineData("transaction.payment_failed")]
    [InlineData("transaction.Completed")]
    public void GivenAnotherTransactionEventOfAOneOffPurchase_WhenRead_ThenAnEventAboutNeither(string eventType)
    {
        // When (AF-08): only the completed transaction is the purchase
        var read = EventOf(PaddleEvents.Transaction(eventType));

        // Then
        Assert.Equal(eventType, read.EventType);
        Assert.Equal(PaddleEvents.EventId, read.EventId);
        Assert.Null(read.Subscription);
        Assert.Null(read.Purchase);
    }

    [Theory]
    [InlineData("customer.created")]
    [InlineData("adjustment.updated")]
    [InlineData("Subscription.updated")]
    [InlineData("subscriptions")]
    public void GivenAnyOtherEventType_WhenRead_ThenAnEventAboutNeither(string eventType)
    {
        // Given (AF-08, FR-WH-17): whatever its data is
        var bodies = new[]
        {
            PaddleEvents.Notification(PaddleEvents.EventId, eventType, PaddleEvents.OccurredAt,
                new Dictionary<string, object?> { ["id"] = "ctm_fake_0002" }),
            PaddleEvents.Notification(PaddleEvents.EventId, eventType, PaddleEvents.OccurredAt, null),
            $$"""{"event_id":"{{PaddleEvents.EventId}}","event_type":"{{eventType}}","occurred_at":"{{PaddleEvents.OccurredAt}}"}"""
        };

        foreach (var body in bodies)
        {
            // When
            var read = EventOf(body);

            // Then
            Assert.Equal((PaddleEvents.EventId, eventType), (read.EventId, read.EventType));
            Assert.Null(read.Subscription);
            Assert.Null(read.Purchase);
        }
    }

    [Theory]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("kit: not a webhook {")]
    [InlineData("null")]
    [InlineData("[]")]
    [InlineData("{}")]
    [InlineData("\"subscription.updated\"")]
    [InlineData("42")]
    [InlineData("{\"event_type\":\"subscription.updated\",\"occurred_at\":\"2026-12-05T10:00:00Z\",\"data\":{\"id\":\"sub_fake_0001\",\"status\":\"active\"}}")]
    [InlineData("{\"event_id\":\"\",\"event_type\":\"customer.created\",\"occurred_at\":\"2026-12-05T10:00:00Z\"}")]
    [InlineData("{\"event_id\":\"  \",\"event_type\":\"customer.created\",\"occurred_at\":\"2026-12-05T10:00:00Z\"}")]
    [InlineData("{\"event_id\":7,\"event_type\":\"customer.created\",\"occurred_at\":\"2026-12-05T10:00:00Z\"}")]
    [InlineData("{\"event_id\":\"evt_fake_0001\",\"occurred_at\":\"2026-12-05T10:00:00Z\"}")]
    [InlineData("{\"event_id\":\"evt_fake_0001\",\"event_type\":\" \",\"occurred_at\":\"2026-12-05T10:00:00Z\"}")]
    [InlineData("{\"event_id\":\"evt_fake_0001\",\"event_type\":null,\"occurred_at\":\"2026-12-05T10:00:00Z\"}")]
    [InlineData("{\"event_id\":\"evt_fake_0001\",\"event_type\":\"customer.created\"}")]
    [InlineData("{\"event_id\":\"evt_fake_0001\",\"event_type\":\"customer.created\",\"occurred_at\":\"nope\"}")]
    [InlineData("{\"event_id\":\"evt_fake_0001\",\"event_type\":\"customer.created\",\"occurred_at\":\"\"}")]
    [InlineData("{\"event_id\":\"evt_fake_0001\",\"event_type\":\"customer.created\",\"occurred_at\":1796464800}")]
    public void GivenABodyThatIsNoEvent_WhenRead_ThenUnreadable(string body)
    {
        // AF-03: authentic, and not JSON, not an object, or without an id, a type or a valid time
        Assert.Same(WebhookReading.Unreadable.Instance, Read(body));
    }

    [Theory]
    [InlineData("no data")]
    [InlineData("data that is no object")]
    [InlineData("no id")]
    [InlineData("a blank id")]
    [InlineData("no status")]
    [InlineData("a blank status")]
    [InlineData("a status that is no text")]
    [InlineData("no items")]
    [InlineData("items that are no list")]
    [InlineData("no item")]
    [InlineData("an item that is no object")]
    [InlineData("no quantity")]
    [InlineData("a quantity of zero")]
    [InlineData("a quantity that is no whole number")]
    [InlineData("a quantity in text")]
    public void GivenASubscriptionEventWhoseSubscriptionCannotBeRead_WhenRead_ThenUnreadable(string kind)
    {
        // Given: an event about a subscription that reports none is no event the contract knows; a subscription
        // needs its id, its status and its seats
        var data = PaddleEvents.SubscriptionData();
        var item = PaddleEvents.SubscriptionItem(PaddleSettings.GrowthYearly, 1, null);
        object? sent = data;

        switch (kind)
        {
            case "no data":
                sent = null;
                break;
            case "data that is no object":
                sent = new[] { "sub_fake_0001" };
                break;
            case "no id":
                data.Remove("id");
                break;
            case "a blank id":
                data["id"] = " ";
                break;
            case "no status":
                data.Remove("status");
                break;
            case "a blank status":
                data["status"] = "";
                break;
            case "a status that is no text":
                data["status"] = 1;
                break;
            case "no items":
                data.Remove("items");
                break;
            case "items that are no list":
                data["items"] = item;
                break;
            case "no item":
                data["items"] = Array.Empty<object>();
                break;
            case "an item that is no object":
                data["items"] = new[] { "pri_fake_growth_yearly" };
                break;
            case "no quantity":
                item.Remove("quantity");
                data["items"] = new[] { item };
                break;
            case "a quantity of zero":
                item["quantity"] = 0;
                data["items"] = new[] { item };
                break;
            case "a quantity that is no whole number":
                item["quantity"] = 1.5;
                data["items"] = new[] { item };
                break;
            default:
                item["quantity"] = "1";
                data["items"] = new[] { item };
                break;
        }

        var body = PaddleEvents.Notification(PaddleEvents.EventId, "subscription.updated", PaddleEvents.OccurredAt,
            sent);

        // Then
        Assert.Same(WebhookReading.Unreadable.Instance, Read(body));
    }

    [Theory]
    [InlineData("no data")]
    [InlineData("no id")]
    [InlineData("a blank id")]
    [InlineData("no items")]
    [InlineData("a quantity of zero")]
    [InlineData("no details")]
    [InlineData("no grand total")]
    [InlineData("a grand total that is no number")]
    [InlineData("a negative grand total")]
    [InlineData("a grand total with a fraction")]
    [InlineData("a grand total beyond a long")]
    [InlineData("a grand total that is a number, not text")]
    [InlineData("no currency")]
    [InlineData("a currency of two letters")]
    [InlineData("a currency that is not letters")]
    public void GivenACompletedOneOffTransactionThatCannotBeReadAsAPurchase_WhenRead_ThenUnreadable(string kind)
    {
        // Given: a purchase needs its id, its units, its amount and its currency
        var data = PaddleEvents.TransactionData();
        object? sent = data;
        var totals = (Dictionary<string, object?>)((Dictionary<string, object?>)data["details"]!)["totals"]!;

        switch (kind)
        {
            case "no data":
                sent = null;
                break;
            case "no id":
                data.Remove("id");
                break;
            case "a blank id":
                data["id"] = "";
                break;
            case "no items":
                data["items"] = Array.Empty<object>();
                break;
            case "a quantity of zero":
                data = PaddleEvents.TransactionData(quantity: 0);
                sent = data;
                break;
            case "no details":
                data.Remove("details");
                break;
            case "no grand total":
                totals.Remove("grand_total");
                break;
            case "a grand total that is no number":
                totals["grand_total"] = "a lot";
                break;
            case "a negative grand total":
                totals["grand_total"] = "-1900";
                break;
            case "a grand total with a fraction":
                totals["grand_total"] = "19.00";
                break;
            case "a grand total beyond a long":
                totals["grand_total"] = "9223372036854775808";
                break;
            case "a grand total that is a number, not text":
                totals["grand_total"] = 1900;
                break;
            case "no currency":
                data.Remove("currency_code");
                break;
            case "a currency of two letters":
                data["currency_code"] = "US";
                break;
            default:
                data["currency_code"] = "U$D";
                break;
        }

        var body = PaddleEvents.Notification(PaddleEvents.EventId, "transaction.completed", PaddleEvents.OccurredAt,
            sent);

        // Then
        Assert.Same(WebhookReading.Unreadable.Instance, Read(body));
    }

    [Fact]
    public void GivenABodyNestedDeeperThanJsonIsRead_WhenRead_ThenUnreadable()
    {
        // Given
        var body = new string('[', 200) + new string(']', 200);

        // Then
        Assert.Same(WebhookReading.Unreadable.Instance, Read(body));
    }

    [Fact]
    public void GivenABadSignature_WhenRead_ThenInvalidWhateverTheBody()
    {
        // Given (AF-01)
        var body = PaddleEvents.Subscription();
        var forged = PaddleEvents.Headers(body, s_now, AnotherSecret);

        // Then: the body is never read before its signature verifies
        Assert.Same(WebhookReading.Invalid.Instance, Read(body, forged));
        Assert.Same(WebhookReading.Invalid.Instance, Read("not json", forged));
        Assert.Same(WebhookReading.Invalid.Instance, Read(body, PaddleEvents.Headers(body + " ", s_now)));
    }

    [Fact]
    public void GivenNoSignatureHeader_WhenRead_ThenInvalid()
    {
        // Given (AF-01)
        var body = PaddleEvents.Subscription();

        // Then
        Assert.Same(WebhookReading.Invalid.Instance, Read(body, new Dictionary<string, string>()));
        Assert.Same(WebhookReading.Invalid.Instance,
            Read(body, new Dictionary<string, string> { ["Content-Type"] = "application/json" }));
        Assert.Same(WebhookReading.Invalid.Instance,
            Read(body, new Dictionary<string, string> { [PaddleEvents.SignatureHeader] = "" }));
        Assert.Same(WebhookReading.Invalid.Instance,
            Read(body, new Dictionary<string, string> { [PaddleEvents.SignatureHeader] = "kit-not-a-signature" }));
    }

    [Fact]
    public void GivenNoHeadersOrNoBodyAtAll_WhenRead_ThenInvalidAndNothingThrows()
    {
        // Given: nothing of a request to authenticate
        var body = PaddleEvents.Subscription();
        var reader = new PaddleWebhookReader(PaddleSettings.Options(), ReferenceProofOptions.Default);

        // Then
        Assert.Same(WebhookReading.Invalid.Instance, reader.Read(null!, body, s_now));
        Assert.Same(WebhookReading.Invalid.Instance, reader.Read(PaddleEvents.Headers("", s_now), null!, s_now));
    }

    [Theory]
    [InlineData(-301)]
    [InlineData(301)]
    public void GivenATimestampMoreThanFiveMinutesFromNow_WhenRead_ThenInvalid(int seconds)
    {
        // Given (AF-02): signed with the right secret, at another time
        var body = PaddleEvents.Subscription();

        // Then
        Assert.Same(WebhookReading.Invalid.Instance,
            Read(body, PaddleEvents.Headers(body, s_now.AddSeconds(seconds))));
    }

    [Theory]
    [InlineData(-300)]
    [InlineData(300)]
    public void GivenATimestampExactlyFiveMinutesFromNow_WhenRead_ThenAnEvent(int seconds)
    {
        // Given
        var body = PaddleEvents.Subscription();

        // Then
        Assert.IsType<WebhookReading.Event>(Read(body, PaddleEvents.Headers(body, s_now.AddSeconds(seconds))));
    }

    [Theory]
    [InlineData("paddle-signature")]
    [InlineData("PADDLE-SIGNATURE")]
    [InlineData("pAdDlE-SiGnAtUrE")]
    public void GivenTheSignatureHeaderUnderANameInAnotherCase_WhenRead_ThenTheSameEvent(string name)
    {
        // Given (FR-WH-01): a dictionary that matches names exactly, as a host may pass them
        var body = PaddleEvents.Subscription();
        var headers = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["content-type"] = "application/json",
            [name] = PaddleEvents.Sign(body, PaddleSettings.WebhookSecret, s_now)
        };

        // When
        var read = Assert.IsType<WebhookReading.Event>(Read(body, headers));

        // Then
        Assert.Equal(EventOf(body), read.BillingEvent);
    }

    [Fact]
    public void GivenAnEmptyWebhookSecret_WhenRead_ThenInvalid()
    {
        // Given (AF-01): options an app built itself and never had checked, and a forger who signs with nothing
        var body = PaddleEvents.Subscription();
        var reader = new PaddleWebhookReader(PaddleSettings.Options(webhookSecret: ""),
            ReferenceProofOptions.Default);

        // Then
        Assert.Same(WebhookReading.Invalid.Instance, reader.Read(PaddleEvents.Headers(body, s_now, ""), body, s_now));
    }

    [Fact]
    public void GivenASecretOfAnotherDestination_WhenRead_ThenOnlyItsOwnWebhooksAreAuthentic()
    {
        // Given
        var body = PaddleEvents.Subscription();
        var reader = new PaddleWebhookReader(PaddleSettings.Options(webhookSecret: AnotherSecret),
            ReferenceProofOptions.Default);

        // Then
        Assert.IsType<WebhookReading.Event>(reader.Read(PaddleEvents.Headers(body, s_now, AnotherSecret), body,
            s_now));
        Assert.Same(WebhookReading.Invalid.Instance, reader.Read(PaddleEvents.Headers(body, s_now), body, s_now));
    }
}
