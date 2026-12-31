using System.Net;
using System.Text.Json;
using System.Web;
using ArturRios.Billing.Paddle.Tests.Support;
using ArturRios.Billing.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace ArturRios.Billing.Paddle.Tests;

/// <summary>
///     The provider's operations, each with the use case that built it. UC-02: the app starts a checkout, which
///     becomes a Paddle transaction opened on the app's own page (FR-CK-01 – FR-CK-13, FR-CK-21, FR-CL-13). UC-03: the
///     app reads where a checkout stands, from its transaction's status (FR-CK-14 – FR-CK-16). UC-04: the app cancels a
///     checkout, whose transaction is read and, while it is still open, set to canceled (FR-CK-17 – FR-CK-20). UC-11:
///     the app hands the provider a webhook, which it reads with the settings it was registered with, and the stub
///     writes the bodies of Paddle's events for the conformance kit (<see cref="PaddleSignatureTests" /> and
///     <see cref="PaddleWebhookReaderTests" /> hold the reading itself). UC-05: the app changes a subscription's plan,
///     whose items are replaced with the new plan's price at the quantity the subscription is read to have (FR-SU-01,
///     FR-SU-02, FR-SU-05). UC-06: the app changes a subscription's quantity, whose items are replaced with the price
///     the subscription is read to have at the new quantity (FR-SU-03 – FR-SU-05). UC-07: the app cancels a
///     subscription, at once or at the end of its period, with the one request that asks Paddle to (FR-SU-06,
///     FR-SU-10). UC-08: the app asks whether a subscription is canceled, which Paddle's status for it alone
///     answers, and nothing that keeps it from being read (FR-SU-07 – FR-SU-09). UC-09: the app opens the customer
///     portal, a session Paddle creates for the customer and, when the app names one, a subscription, of which
///     the general overview address is answered (FR-PT-01, FR-PT-02). UC-10: the app reads its prices, which Paddle
///     lists for the ids of the price map, page by page, each reported under the plan code and cycle, or the product
///     code, its id maps to, with the one amount of its <c>unit_price</c> (FR-PR-01 – FR-PR-05).
/// </summary>
[Trait("Category", "Unit")]
public sealed class PaddleBillingProviderTests
{
    private const string Key = "checkout-key-1";
    private const string CancelKey = "cancel-key-1";
    private const string PlanKey = "plan-key-1";
    private const string QuantityKey = "quantity-key-1";
    private const string SubscriptionCancelKey = "subscription-cancel-key-1";
    private const string Reference = "order-1";
    private const string Email = "ada@example.com";
    private const string TransactionId = "txn_fake_0001";
    private const string CustomerId = "ctm_fake_0001";
    private const string SubscriptionId = "sub_fake_0001";

    private static readonly string s_transactionPath = PaddleStub.TransactionPath(TransactionId);

    private static readonly string s_subscriptionPath = PaddleStub.SubscriptionPath(SubscriptionId);

    private static readonly string s_subscriptionCancelPath = PaddleStub.SubscriptionCancelPath(SubscriptionId);

    private static readonly string s_portalPath = PaddleStub.PortalSessionsPath(CustomerId);

    // The time the webhooks of UC-11's tests are signed and read at.
    private static readonly DateTimeOffset s_webhookNow = new(2026, 12, 5, 12, 0, 0, TimeSpan.Zero);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    // The data member of a webhook body the stub wrote.
    private static JsonElement Data(string body)
    {
        using var document = JsonDocument.Parse(body);

        return document.RootElement.GetProperty("data").Clone();
    }

    private static CheckoutRequest Plan(string planCode = "starter", BillingCycles cycle = BillingCycles.Monthly,
        string reference = Reference, CheckoutStyles style = CheckoutStyles.Embedded, int quantity = 1,
        string? customerId = null, string? email = null, string? coupon = null, bool allowCoupons = false) =>
        CheckoutRequest.ForSubscription(planCode, cycle, reference, style, quantity, customerId, email, coupon,
            allowCoupons);

    private static CheckoutRequest Product(string productCode = "ebook", int quantity = 1) =>
        CheckoutRequest.ForPurchase(productCode, Reference, CheckoutStyles.Embedded, quantity);

    // A stub whose next POST /transactions creates the transaction.
    private static PaddleStub Creating(string? customerId = null)
    {
        var stub = PaddleStub.Start();
        stub.Handler.Answer(HttpMethod.Post, PaddleStub.TransactionsPath, HttpStatusCode.Created,
            PaddleStub.Transaction(TransactionId, customerId is null ? "draft" : "ready", customerId));

        return stub;
    }

    // A stub whose next GET /transactions/{id} answers the transaction, in a status.
    private static PaddleStub Standing(string status)
    {
        var stub = PaddleStub.Start();
        stub.Handler.Answer(HttpMethod.Get, s_transactionPath, HttpStatusCode.OK,
            PaddleStub.Transaction(TransactionId, status));

        return stub;
    }

    // The stub's next PATCH /transactions/{id} answers the transaction, canceled.
    private static void Cancels(PaddleStub stub) =>
        stub.Handler.Answer(HttpMethod.Patch, s_transactionPath, HttpStatusCode.OK,
            PaddleStub.Transaction(TransactionId, "canceled"));

    // A stub whose next GET /subscriptions/{id} answers the subscription: one item, of a price and a quantity.
    private static PaddleStub Subscribed(string priceId = PaddleSettings.StarterMonthly, int quantity = 3,
        string status = "active")
    {
        var stub = PaddleStub.Start();
        stub.Handler.Answer(HttpMethod.Get, s_subscriptionPath, HttpStatusCode.OK,
            PaddleStub.Subscription(SubscriptionId, priceId, quantity, status));

        return stub;
    }

    // The stub's next PATCH /subscriptions/{id} answers the subscription, its item replaced.
    private static void Changes(PaddleStub stub, string priceId, int quantity) =>
        stub.Handler.Answer(HttpMethod.Patch, s_subscriptionPath, HttpStatusCode.OK,
            PaddleStub.Subscription(SubscriptionId, priceId, quantity));

    // A change of the subscription's plan to the growth plan, yearly, unless the test says otherwise.
    private static Task<BillingResult<bool>> ChangeAsync(PaddleStub stub, string planCode = "growth",
        BillingCycles cycle = BillingCycles.Yearly, string id = SubscriptionId, string key = PlanKey) =>
        stub.Provider().ChangePlanAsync(id, planCode, cycle, key, Token);

    // A change of the subscription's quantity to five seats, unless the test says otherwise.
    private static Task<BillingResult<bool>> ChangeQuantityAsync(PaddleStub stub, int quantity = 5,
        string id = SubscriptionId, string key = QuantityKey) =>
        stub.Provider().ChangeQuantityAsync(id, quantity, key, Token);

    // A stub whose next POST /subscriptions/{id}/cancel answers the subscription: canceled, or still active with its
    // cancellation scheduled for the end of its period.
    private static PaddleStub Canceling(bool atPeriodEnd = false)
    {
        var stub = PaddleStub.Start();
        stub.Handler.Answer(HttpMethod.Post, s_subscriptionCancelPath, HttpStatusCode.OK,
            PaddleStub.CanceledSubscription(SubscriptionId, atPeriodEnd));

        return stub;
    }

    // A cancellation of the subscription, at once unless the test says otherwise.
    private static Task<BillingResult<bool>> CancelSubscriptionAsync(PaddleStub stub,
        SubscriptionCancellationTimings timing = SubscriptionCancellationTimings.Immediately,
        string id = SubscriptionId, string key = SubscriptionCancelKey) =>
        stub.Provider().CancelSubscriptionAsync(id, timing, key, Token);

    // A read of whether the subscription is canceled.
    private static Task<BillingResult<SubscriptionCancellationStates>> ReadSubscriptionAsync(PaddleStub stub,
        string id = SubscriptionId) => stub.Provider().GetSubscriptionStateAsync(id, Token);

    // A stub whose next POST /customers/{id}/portal-sessions answers the session Paddle created: its general overview
    // address and, when the app names a subscription, that subscription's own links.
    private static PaddleStub Opening(string? subscriptionId = null)
    {
        var stub = PaddleStub.Start();
        stub.Handler.Answer(HttpMethod.Post, s_portalPath, HttpStatusCode.Created,
            PaddleStub.PortalSession(CustomerId, subscriptionId is null ? null : new[] { subscriptionId }));

        return stub;
    }

    // The customer's portal, opened on no subscription unless the test says otherwise.
    private static Task<BillingResult<Uri>> OpenPortalAsync(PaddleStub stub, string customerId = CustomerId,
        string? subscriptionId = null) =>
        stub.Provider().CreatePortalSessionAsync(customerId, subscriptionId, Token);

    // A stub whose next GET /prices lists the prices given, on one page, the last.
    private static PaddleStub Listing(params Dictionary<string, object?>[] prices)
    {
        var stub = PaddleStub.Start();
        stub.Handler.Answer(HttpMethod.Get, PaddleStub.PricesPath, HttpStatusCode.OK, PaddleStub.PricePage(prices));

        return stub;
    }

    // A price as the contract reports it: a code, a plan's cycle, and the one amount of a Paddle price.
    private static Price Priced(string code, BillingCycles? cycle, long amount, string currency = "USD") =>
        new(code, cycle, [new PriceAmount(amount, currency)]);

    // The ids a listing of prices asks for, in the order its filter names them.
    private static string[] IdsAsked(RecordedRequest request) =>
        HttpUtility.ParseQueryString(request.Query)["id"]!.Split(',');

    // A request sent to the stub itself, as Paddle's API would receive it, and the body the stub answers: for what
    // the stub does with a request the provider never makes, and for an answer the provider does not read.
    private static Task<string> PostToAsync(PaddleStub stub, string path, string body) =>
        SendToAsync(stub, HttpMethod.Post, path, new StringContent(body));

    // A read sent to the stub itself, and the body the stub answers: for the whole of an answer the provider reads
    // one field of.
    private static Task<string> GetFromAsync(PaddleStub stub, string path) =>
        SendToAsync(stub, HttpMethod.Get, path, null);

    private static async Task<string> SendToAsync(PaddleStub stub, HttpMethod method, string path,
        HttpContent? content)
    {
        using var paddle = new HttpMessageInvoker(stub.Transport, false);
        using var request = new HttpRequestMessage(method, $"https://paddle.invalid{path}");
        request.Content = content;
        using var response = await paddle.SendAsync(request, Token);

        return await response.Content.ReadAsStringAsync(Token);
    }

    // The one item a request that replaces a subscription's items sent: its price and its quantity.
    private static (string? PriceId, int Quantity) ItemSent(RecordedRequest request)
    {
        var item = Assert.Single(Body(request).GetProperty("items").EnumerateArray());

        return (item.GetProperty("price_id").GetString(), item.GetProperty("quantity").GetInt32());
    }

    private static void FindsCustomers(PaddleStub stub, params (string Id, string Email)[] found) =>
        stub.Handler.Answer(HttpMethod.Get, PaddleStub.CustomersPath, HttpStatusCode.OK, PaddleStub.Customers(found));

    private static JsonElement Body(RecordedRequest request) => JsonDocument.Parse(request.Body!).RootElement;

    private static JsonElement Transaction(PaddleStub stub) =>
        Body(Assert.Single(stub.Requests, request => request.Path == PaddleStub.TransactionsPath));

    private static bool Has(JsonElement body, string name) => body.TryGetProperty(name, out _);

    private static string Route(RecordedRequest request) => $"{request.Method} {request.Path}";

    private static string[] Routes(PaddleStub stub) => [.. stub.Requests.Select(Route)];

    [Fact]
    public async Task GivenASubscriptionCheckout_WhenTheAppStartsIt_ThenATransactionIsCreatedAndItsSessionAnswered()
    {
        // Given
        using var stub = Creating();

        // When
        var result = await stub.Provider().CreateCheckoutAsync(Plan(quantity: 3), Key, Token);

        // Then: the embedded session, with the transaction's id and the address Paddle returned (step 6, FR-CK-11)
        Assert.Equal(BillingOutcomes.Ok, result.Outcome);
        Assert.Equal((TransactionId, CheckoutStyles.Embedded, null, null),
            (result.Value!.Id, result.Value.Style, result.Value.ClientSecret, result.Value.ExpiresAt));
        Assert.Equal(new Uri($"{PaddleSettings.CheckoutUrl}?_ptxn={TransactionId}"), result.Value.Url);

        // And: one transaction, for the plan's monthly price and the quantity, opening on the app's page (step 5,
        // FR-CK-03, FR-CK-06, FR-CK-08), with no customer and no discount
        var request = Assert.Single(stub.Requests);
        Assert.Equal("POST /transactions", Route(request));
        var body = Body(request);
        var item = Assert.Single(body.GetProperty("items").EnumerateArray());
        Assert.Equal(PaddleSettings.StarterMonthly, item.GetProperty("price_id").GetString());
        Assert.Equal(3, item.GetProperty("quantity").GetInt32());
        Assert.Equal(PaddleSettings.CheckoutUrl, body.GetProperty("checkout").GetProperty("url").GetString());
        Assert.False(Has(body, "customer_id"));
        Assert.False(Has(body, "discount_id"));
    }

    [Fact]
    public async Task GivenAReference_WhenTheCheckoutStarts_ThenItAndItsProofTravelInTheCustomData()
    {
        // Given
        using var stub = Creating();

        // When
        await stub.Provider().CreateCheckoutAsync(Plan(reference: "order-77"), Key, Token);

        // Then: the reference, and a proof the library verifies under the webhook secret, and nothing else (step 4,
        // FR-CK-07)
        var customData = Transaction(stub).GetProperty("custom_data");
        Assert.Equal(2, customData.EnumerateObject().Count());
        Assert.Equal("order-77", customData.GetProperty(ReferenceProofOptions.DefaultReferenceField).GetString());
        Assert.True(ReferenceProof.Verifies("order-77",
            customData.GetProperty(ReferenceProofOptions.DefaultProofField).GetString(),
            PaddleSettings.WebhookSecret));
    }

    [Fact]
    public async Task GivenTheAppsProofOptions_WhenTheCheckoutStarts_ThenTheCustomDataGoesByThem()
    {
        // Given (FR-CK-07, FR-RG-16)
        var proof = new ReferenceProofOptions
        {
            Label = "app/reference-proof/v1",
            ReferenceField = "app_ref",
            ProofField = "app_ref_proof"
        };
        using var stub = Creating();
        var provider = stub.Provider(options: new PaddleRegistrationOptions { ReferenceProof = proof });

        // When
        await provider.CreateCheckoutAsync(Plan(), Key, Token);

        // Then: the app's field names and its label
        var customData = Transaction(stub).GetProperty("custom_data");
        Assert.Equal(new[] { "app_ref", "app_ref_proof" }, customData.EnumerateObject().Select(field => field.Name));
        Assert.Equal(Reference, customData.GetProperty("app_ref").GetString());
        var sent = customData.GetProperty("app_ref_proof").GetString();
        Assert.True(ReferenceProof.Verifies(Reference, sent, PaddleSettings.WebhookSecret, proof));
        Assert.False(ReferenceProof.Verifies(Reference, sent, PaddleSettings.WebhookSecret));

        // And: the stub reports them to the conformance kit under those names
        var call = Assert.Single(stub.Calls);
        Assert.Equal((Reference, sent), (call.Reference, call.Proof));
    }

    [Theory]
    [InlineData("starter", BillingCycles.Monthly, PaddleSettings.StarterMonthly)]
    [InlineData("starter", BillingCycles.Yearly, PaddleSettings.StarterYearly)]
    [InlineData("growth", BillingCycles.Yearly, PaddleSettings.GrowthYearly)]
    [InlineData("SCALE", BillingCycles.Monthly, PaddleSettings.ScaleMonthly)]
    public async Task GivenAPlanAndACycle_WhenTheCheckoutStarts_ThenTheirPriceIsSold(string planCode,
        BillingCycles cycle, string priceId)
    {
        // Given
        using var stub = Creating();

        // When
        var result = await stub.Provider().CreateCheckoutAsync(Plan(planCode, cycle), Key, Token);

        // Then (step 3, FR-CK-03)
        Assert.Equal(BillingOutcomes.Ok, result.Outcome);
        Assert.Equal(priceId, Transaction(stub).GetProperty("items")[0].GetProperty("price_id").GetString());
    }

    [Fact]
    public async Task GivenAOneOffProduct_WhenTheCheckoutStarts_ThenItsPriceIsSold()
    {
        // Given
        using var stub = Creating();

        // When
        var result = await stub.Provider().CreateCheckoutAsync(Product(quantity: 2), Key, Token);

        // Then (step 3, FR-CK-04)
        Assert.Equal(BillingOutcomes.Ok, result.Outcome);
        var item = Assert.Single(Transaction(stub).GetProperty("items").EnumerateArray());
        Assert.Equal(PaddleSettings.Ebook, item.GetProperty("price_id").GetString());
        Assert.Equal(2, item.GetProperty("quantity").GetInt32());
    }

    [Fact]
    public async Task GivenACouponCode_WhenTheCheckoutStarts_ThenItsDiscountIsApplied()
    {
        // Given
        using var stub = Creating();

        // When
        var result = await stub.Provider().CreateCheckoutAsync(Plan(coupon: "launch"), Key, Token);

        // Then (step 3, FR-CK-05, FR-CK-10)
        Assert.Equal(BillingOutcomes.Ok, result.Outcome);
        Assert.Equal(PaddleSettings.LaunchDiscount, Transaction(stub).GetProperty("discount_id").GetString());
    }

    [Fact]
    public async Task GivenACustomerId_WhenTheCheckoutStarts_ThenTheTransactionNamesTheCustomer()
    {
        // Given
        using var stub = Creating(CustomerId);

        // When
        var result = await stub.Provider().CreateCheckoutAsync(Plan(customerId: CustomerId), Key, Token);

        // Then (FR-CK-09)
        Assert.Equal(BillingOutcomes.Ok, result.Outcome);
        Assert.Equal("POST /transactions", Route(Assert.Single(stub.Requests)));
        Assert.Equal(CustomerId, Transaction(stub).GetProperty("customer_id").GetString());
    }

    [Theory]
    [InlineData("", BillingErrorCodes.ReferenceMissing)]
    [InlineData("   ", BillingErrorCodes.ReferenceMissing)]
    public async Task GivenNoReference_WhenTheCheckoutStarts_ThenItIsRejectedWithoutCallingPaddle(string reference,
        string code)
    {
        // Given (AF-01)
        using var stub = PaddleStub.Start();

        // When
        var result = await stub.Provider().CreateCheckoutAsync(Plan(reference: reference), Key, Token);

        // Then
        Assert.Equal((BillingOutcomes.Rejected, code), (result.Outcome, result.ErrorCode));
        Assert.Empty(stub.Requests);
    }

    [Fact]
    public async Task GivenAReferenceOver200Characters_WhenTheCheckoutStarts_ThenItIsRejectedWithoutCallingPaddle()
    {
        // Given (AF-01): 200 characters pass, 201 do not
        using var stub = Creating();
        var provider = stub.Provider();

        // When
        var longest = await provider.CreateCheckoutAsync(Plan(reference: new string('r', 200)), Key, Token);
        var tooLong = await provider.CreateCheckoutAsync(Plan(reference: new string('r', 201)), Key, Token);

        // Then
        Assert.Equal(BillingOutcomes.Ok, longest.Outcome);
        Assert.Equal((BillingOutcomes.Rejected, BillingErrorCodes.ReferenceTooLong),
            (tooLong.Outcome, tooLong.ErrorCode));
        Assert.Single(stub.Requests);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public async Task GivenAQuantityBelowOne_WhenTheCheckoutStarts_ThenItIsRejectedWithoutCallingPaddle(int quantity)
    {
        // Given (AF-01)
        using var stub = PaddleStub.Start();

        // When
        var result = await stub.Provider().CreateCheckoutAsync(Plan(quantity: quantity), Key, Token);

        // Then
        Assert.Equal((BillingOutcomes.Rejected, BillingErrorCodes.QuantityInvalid),
            (result.Outcome, result.ErrorCode));
        Assert.Empty(stub.Requests);
    }

    [Fact]
    public async Task GivenAKindAndACycleThatDoNotAgree_WhenTheCheckoutStarts_ThenItIsRejectedWithoutCallingPaddle()
    {
        // Given (AF-01): a subscription with no cycle, and a purchase with one
        using var stub = PaddleStub.Start();
        var provider = stub.Provider();

        // When
        var noCycle = await provider.CreateCheckoutAsync(Plan() with { Cycle = null }, Key, Token);
        var aCycle = await provider.CreateCheckoutAsync(Product() with { Cycle = BillingCycles.Monthly }, Key, Token);

        // Then
        Assert.Equal((BillingOutcomes.Rejected, BillingErrorCodes.CycleInvalid), (noCycle.Outcome, noCycle.ErrorCode));
        Assert.Equal((BillingOutcomes.Rejected, BillingErrorCodes.CycleInvalid), (aCycle.Outcome, aCycle.ErrorCode));
        Assert.Empty(stub.Requests);
    }

    [Theory]
    [InlineData("ada.example.com")]
    [InlineData("ada@")]
    [InlineData("ada @example.com")]
    [InlineData("")]
    public async Task GivenAMalformedEmail_WhenTheCheckoutStarts_ThenItIsRejectedWithoutCallingPaddle(string email)
    {
        // Given (FR-CK-01): not even the search for the customer is made
        using var stub = PaddleStub.Start();

        // When
        var result = await stub.Provider().CreateCheckoutAsync(Plan(email: email), Key, Token);

        // Then
        Assert.Equal((BillingOutcomes.Rejected, BillingErrorCodes.EmailInvalid), (result.Outcome, result.ErrorCode));
        Assert.Empty(stub.Requests);
    }

    [Fact]
    public async Task GivenAHostedStyle_WhenACheckoutStarts_ThenItIsRejectedWithoutCallingPaddle()
    {
        // Given (AF-02): Paddle serves no checkout page of its own
        using var stub = PaddleStub.Start();
        var provider = stub.Provider();
        var request = Plan(style: CheckoutStyles.Hosted);

        // When
        var result = await provider.CreateCheckoutAsync(request, Key, Token);

        // Then
        Assert.Equal(BillingOutcomes.Rejected, result.Outcome);
        Assert.Equal(BillingErrorCodes.StyleNotSupported, result.ErrorCode);
        Assert.Empty(stub.Requests);
    }

    [Theory]
    [InlineData("team")]
    [InlineData("ebook")]
    [InlineData("")]
    public async Task GivenAPlanThePriceMapLacks_WhenTheCheckoutStarts_ThenItIsRejectedWithoutCallingPaddle(
        string planCode)
    {
        // Given (AF-03): an unknown plan, and a one-off product asked as a plan
        using var stub = PaddleStub.Start();

        // When
        var result = await stub.Provider().CreateCheckoutAsync(Plan(planCode), Key, Token);

        // Then
        Assert.Equal((BillingOutcomes.Rejected, BillingErrorCodes.UnknownPlan), (result.Outcome, result.ErrorCode));
        Assert.Empty(stub.Requests);
    }

    [Theory]
    [InlineData("poster")]
    [InlineData("starter")]
    public async Task GivenAProductThePriceMapLacks_WhenTheCheckoutStarts_ThenItIsRejectedWithoutCallingPaddle(
        string productCode)
    {
        // Given (AF-03): an unknown product, and a plan asked as a one-off product
        using var stub = PaddleStub.Start();

        // When
        var result = await stub.Provider().CreateCheckoutAsync(Product(productCode), Key, Token);

        // Then
        Assert.Equal((BillingOutcomes.Rejected, BillingErrorCodes.UnknownProduct),
            (result.Outcome, result.ErrorCode));
        Assert.Empty(stub.Requests);
    }

    [Theory]
    [InlineData("summer")]
    [InlineData("")]
    public async Task GivenACouponTheCouponMapLacks_WhenTheCheckoutStarts_ThenItIsRejectedWithoutCallingPaddle(
        string coupon)
    {
        // Given (AF-04)
        using var stub = PaddleStub.Start();

        // When
        var result = await stub.Provider().CreateCheckoutAsync(Plan(coupon: coupon), Key, Token);

        // Then: never a full-price checkout the customer believes discounted
        Assert.Equal((BillingOutcomes.Rejected, BillingErrorCodes.UnknownCoupon), (result.Outcome, result.ErrorCode));
        Assert.Empty(stub.Requests);
    }

    [Fact]
    public async Task GivenNoCouponMap_WhenACheckoutWithACouponStarts_ThenItIsRejectedWithoutCallingPaddle()
    {
        // Given (AF-04): the app set no PADDLE_COUPON_IDS
        var settings = PaddleSettings.Valid();
        settings.Remove(PaddleSettings.CouponIdsName);
        using var stub = PaddleStub.Start();

        // When
        var result = await stub.Provider(settings).CreateCheckoutAsync(Plan(coupon: "launch"), Key, Token);

        // Then
        Assert.Equal((BillingOutcomes.Rejected, BillingErrorCodes.UnknownCoupon), (result.Outcome, result.ErrorCode));
        Assert.Empty(stub.Requests);
    }

    [Theory]
    [InlineData("discount_expired")]
    [InlineData("discount_usage_limit_exceeded")]
    [InlineData("transaction_discount_not_eligible")]
    public async Task GivenPaddleRefusesTheDiscount_WhenTheCheckoutStarts_ThenItIsRejectedWithPaddlesCode(string code)
    {
        // Given (AF-05, FR-CK-13)
        using var stub = PaddleStub.Start();
        stub.Handler.Answer(HttpMethod.Post, PaddleStub.TransactionsPath, HttpStatusCode.BadRequest,
            PaddleStub.Error(code));

        // When
        var result = await stub.Provider().CreateCheckoutAsync(Plan(coupon: "launch"), Key, Token);

        // Then
        Assert.Equal((BillingOutcomes.Rejected, code), (result.Outcome, result.ErrorCode));
    }

    [Fact]
    public async Task GivenACustomerIdPaddleDoesNotKnow_WhenTheCheckoutStarts_ThenItIsRejectedWithPaddlesCode()
    {
        // Given (AF-06)
        using var stub = PaddleStub.Start();
        stub.Handler.Answer(HttpMethod.Post, PaddleStub.TransactionsPath, HttpStatusCode.NotFound,
            PaddleStub.Error("not_found"));

        // When
        var result = await stub.Provider().CreateCheckoutAsync(Plan(customerId: "ctm_fake_unknown"), Key, Token);

        // Then
        Assert.Equal((BillingOutcomes.Rejected, "not_found"), (result.Outcome, result.ErrorCode));
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, "authentication_malformed")]
    [InlineData(HttpStatusCode.Forbidden, "forbidden")]
    public async Task GivenPaddleRefusesTheApiKey_WhenTheCheckoutStarts_ThenItIsRejectedWithPaddlesCode(
        HttpStatusCode status, string code)
    {
        // Given (AF-07)
        using var stub = PaddleStub.Start();
        stub.Handler.Answer(HttpMethod.Post, PaddleStub.TransactionsPath, status, PaddleStub.Error(code));

        // When
        var result = await stub.Provider().CreateCheckoutAsync(Plan(), Key, Token);

        // Then
        Assert.Equal((BillingOutcomes.Rejected, code), (result.Outcome, result.ErrorCode));
    }

    [Fact]
    public async Task GivenPaddleFails_WhenTheCheckoutStarts_ThenItIsUnavailableAndLoggedByPathTemplate()
    {
        // Given (AF-08)
        using var stub = PaddleStub.Start();
        stub.Handler.Answer(HttpMethod.Post, PaddleStub.TransactionsPath, HttpStatusCode.BadGateway);

        // When
        var result = await stub.Provider().CreateCheckoutAsync(Plan(), Key, Token);

        // Then
        Assert.Equal(BillingOutcomes.Unavailable, result.Outcome);
        Assert.Null(result.ErrorCode);
        Assert.Equal("Paddle failed POST /transactions with 502", Assert.Single(stub.Logs.Lines).Message);
    }

    [Fact]
    public async Task GivenPaddleTimesOut_WhenTheCheckoutStarts_ThenItIsUnavailableAndLoggedByPathTemplate()
    {
        // Given (AF-08)
        using var stub = PaddleStub.Start();
        stub.Handler.AnswerTimeout(HttpMethod.Post, PaddleStub.TransactionsPath);

        // When
        var result = await stub.Provider().CreateCheckoutAsync(Plan(), Key, Token);

        // Then
        Assert.Equal(BillingOutcomes.Unavailable, result.Outcome);
        Assert.Equal("Paddle timed out on POST /transactions", Assert.Single(stub.Logs.Lines).Message);
    }

    [Fact]
    public async Task GivenPaddleCannotBeReached_WhenTheCheckoutStarts_ThenItIsUnavailableAndLoggedByPathTemplate()
    {
        // Given (AF-08)
        using var stub = PaddleStub.Start();
        stub.Handler.AnswerNetworkFailure(HttpMethod.Post, PaddleStub.TransactionsPath);

        // When
        var result = await stub.Provider().CreateCheckoutAsync(Plan(), Key, Token);

        // Then
        Assert.Equal(BillingOutcomes.Unavailable, result.Outcome);
        Assert.Equal("Paddle was unreachable on POST /transactions", Assert.Single(stub.Logs.Lines).Message);
    }

    [Theory]
    [InlineData("{\"data\":{\"status\":\"draft\",\"checkout\":{\"url\":\"https://checkout.example.com/checkout\"}}}")]
    [InlineData("{\"data\":{\"id\":\"txn_fake_0001\",\"status\":\"draft\",\"checkout\":null}}")]
    [InlineData("{\"data\":{\"id\":\"txn_fake_0001\",\"status\":\"draft\",\"checkout\":{\"url\":null}}}")]
    public async Task GivenATransactionWithoutAnIdOrACheckoutAddress_WhenTheCheckoutStarts_ThenItIsUnavailable(
        string answer)
    {
        // Given (AF-08)
        using var stub = PaddleStub.Start();
        stub.Handler.Answer(HttpMethod.Post, PaddleStub.TransactionsPath, HttpStatusCode.Created, answer);

        // When
        var result = await stub.Provider().CreateCheckoutAsync(Plan(), Key, Token);

        // Then
        Assert.Equal(BillingOutcomes.Unavailable, result.Outcome);
        Assert.Equal("Paddle answered POST /transactions with 201, but not what was asked",
            Assert.Single(stub.Logs.Lines).Message);
    }

    [Fact]
    public async Task GivenCustomerCouponsAreAllowed_WhenTheCheckoutStarts_ThenTheTransactionIsTheSame()
    {
        // Given (AF-09, FR-CK-12): showing the discount field is the app's page's, through Paddle.js
        using var stub = Creating();
        stub.Handler.Answer(HttpMethod.Post, PaddleStub.TransactionsPath, HttpStatusCode.Created,
            PaddleStub.Transaction("txn_fake_0002"));
        var provider = stub.Provider();

        // When
        var allowed = await provider.CreateCheckoutAsync(Plan(allowCoupons: true), Key, Token);
        var plain = await provider.CreateCheckoutAsync(Plan(), "checkout-key-2", Token);

        // Then
        Assert.Equal((BillingOutcomes.Ok, BillingOutcomes.Ok), (allowed.Outcome, plain.Outcome));
        Assert.Equal(2, stub.Requests.Count);
        Assert.Equal(stub.Requests[1].Body, stub.Requests[0].Body);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    public async Task GivenNoIdempotencyKey_WhenTheCheckoutStarts_ThenItIsRejectedWithoutCallingPaddle(string? key)
    {
        // Given (AF-10)
        using var stub = PaddleStub.Start();

        // When
        var result = await stub.Provider().CreateCheckoutAsync(Plan(), key!, Token);

        // Then
        Assert.Equal((BillingOutcomes.Rejected, BillingErrorCodes.IdempotencyKeyMissing),
            (result.Outcome, result.ErrorCode));
        Assert.Empty(stub.Requests);
    }

    [Fact]
    public async Task GivenAnIdempotencyKeyOf256Characters_WhenTheCheckoutStarts_ThenItIsRejectedWithoutCallingPaddle()
    {
        // Given (AF-10): 255 characters pass, 256 do not
        using var stub = Creating();
        var provider = stub.Provider();

        // When
        var longest = await provider.CreateCheckoutAsync(Plan(), new string('k', 255), Token);
        var tooLong = await provider.CreateCheckoutAsync(Plan(), new string('k', 256), Token);

        // Then
        Assert.Equal(BillingOutcomes.Ok, longest.Outcome);
        Assert.Equal((BillingOutcomes.Rejected, BillingErrorCodes.IdempotencyKeyTooLong),
            (tooLong.Outcome, tooLong.ErrorCode));
        Assert.Single(stub.Requests);
    }

    [Fact]
    public async Task GivenAWrongKeyAndAWrongRequest_WhenTheCheckoutStarts_ThenTheKeyIsAnsweredFirst()
    {
        // Given (FR-CL-13): the key is checked before anything else
        using var stub = PaddleStub.Start();

        // When
        var result = await stub.Provider().CreateCheckoutAsync(Plan("team", style: CheckoutStyles.Hosted), "", Token);

        // Then
        Assert.Equal(BillingErrorCodes.IdempotencyKeyMissing, result.ErrorCode);
        Assert.Empty(stub.Requests);
    }

    [Fact]
    public async Task GivenAnEmailPaddleHasACustomerFor_WhenTheCheckoutStarts_ThenTheTransactionNamesThatCustomer()
    {
        // Given (AF-11, FR-CK-21)
        using var stub = Creating(CustomerId);
        FindsCustomers(stub, (CustomerId, Email));

        // When
        var result = await stub.Provider().CreateCheckoutAsync(Plan(email: Email), Key, Token);

        // Then: the customer is looked for among the active and the archived ones, found, and not created
        Assert.Equal(BillingOutcomes.Ok, result.Outcome);
        Assert.Equal(new[] { "GET /customers", "POST /transactions" }, Routes(stub));
        Assert.Equal("?email=ada%40example.com&status=active,archived", stub.Requests[0].Query);
        Assert.Equal(CustomerId, Transaction(stub).GetProperty("customer_id").GetString());
    }

    [Fact]
    public async Task GivenAnEmailPaddleHasNoCustomerFor_WhenTheCheckoutStarts_ThenTheCustomerIsCreated()
    {
        // Given (AF-11, FR-CK-21)
        using var stub = Creating(CustomerId);
        FindsCustomers(stub);
        stub.Handler.Answer(HttpMethod.Post, PaddleStub.CustomersPath, HttpStatusCode.Created,
            PaddleStub.Customer(CustomerId, Email));

        // When
        var result = await stub.Provider().CreateCheckoutAsync(Plan(email: Email), Key, Token);

        // Then
        Assert.Equal(BillingOutcomes.Ok, result.Outcome);
        Assert.Equal(new[] { "GET /customers", "POST /customers", "POST /transactions" }, Routes(stub));
        Assert.Equal(Email, Body(stub.Requests[1]).GetProperty("email").GetString());
        Assert.Equal(CustomerId, Transaction(stub).GetProperty("customer_id").GetString());
    }

    [Fact]
    public async Task GivenTheCustomerAppearsWhileItIsCreated_WhenTheCheckoutStarts_ThenItIsReadAgainAndUsed()
    {
        // Given (AF-11, FR-CK-21): another call created the customer between the search and the create
        using var stub = Creating(CustomerId);
        FindsCustomers(stub);
        stub.Handler.Answer(HttpMethod.Post, PaddleStub.CustomersPath, HttpStatusCode.Conflict,
            PaddleStub.Error(PaddleStub.CustomerAlreadyExists));
        FindsCustomers(stub, (CustomerId, Email));

        // When
        var result = await stub.Provider().CreateCheckoutAsync(Plan(email: Email), Key, Token);

        // Then
        Assert.Equal(BillingOutcomes.Ok, result.Outcome);
        Assert.Equal(new[] { "GET /customers", "POST /customers", "GET /customers", "POST /transactions" },
            Routes(stub));
        Assert.Equal(CustomerId, Transaction(stub).GetProperty("customer_id").GetString());
    }

    [Fact]
    public async Task GivenACustomerIdAndAnEmail_WhenTheCheckoutStarts_ThenTheCustomerIdWins()
    {
        // Given (FR-CK-09, FR-CK-21: the search is for a request with no customer id)
        using var stub = Creating(CustomerId);

        // When
        var result = await stub.Provider().CreateCheckoutAsync(Plan(customerId: CustomerId, email: Email), Key, Token);

        // Then
        Assert.Equal(BillingOutcomes.Ok, result.Outcome);
        Assert.Equal("POST /transactions", Route(Assert.Single(stub.Requests)));
        Assert.Equal(CustomerId, Transaction(stub).GetProperty("customer_id").GetString());
    }

    [Fact]
    public async Task GivenTheSearchForTheCustomerIsRefused_WhenTheCheckoutStarts_ThenThatIsTheCheckoutsResult()
    {
        // Given (AF-11): the key may not read customers
        using var stub = PaddleStub.Start();
        stub.Handler.Answer(HttpMethod.Get, PaddleStub.CustomersPath, HttpStatusCode.Forbidden,
            PaddleStub.Error("forbidden"));

        // When
        var result = await stub.Provider().CreateCheckoutAsync(Plan(email: Email), Key, Token);

        // Then: Rejected with Paddle's code, and no transaction
        Assert.Equal((BillingOutcomes.Rejected, "forbidden"), (result.Outcome, result.ErrorCode));
        Assert.Equal("GET /customers", Route(Assert.Single(stub.Requests)));
    }

    [Fact]
    public async Task GivenTheSearchForTheCustomerFails_WhenTheCheckoutStarts_ThenItIsUnavailable()
    {
        // Given (AF-11)
        using var stub = PaddleStub.Start();
        stub.Handler.Answer(HttpMethod.Get, PaddleStub.CustomersPath, HttpStatusCode.InternalServerError);

        // When
        var result = await stub.Provider().CreateCheckoutAsync(Plan(email: Email), Key, Token);

        // Then
        Assert.Equal(BillingOutcomes.Unavailable, result.Outcome);
        Assert.Equal("GET /customers", Route(Assert.Single(stub.Requests)));
    }

    [Fact]
    public async Task GivenCreatingTheCustomerIsRefused_WhenTheCheckoutStarts_ThenThatIsTheCheckoutsResult()
    {
        // Given (AF-11)
        using var stub = PaddleStub.Start();
        FindsCustomers(stub);
        stub.Handler.Answer(HttpMethod.Post, PaddleStub.CustomersPath, HttpStatusCode.BadRequest,
            PaddleStub.Error("bad_request"));

        // When
        var result = await stub.Provider().CreateCheckoutAsync(Plan(email: Email), Key, Token);

        // Then
        Assert.Equal((BillingOutcomes.Rejected, "bad_request"), (result.Outcome, result.ErrorCode));
        Assert.Equal(new[] { "GET /customers", "POST /customers" }, Routes(stub));
    }

    [Fact]
    public async Task GivenCreatingTheCustomerFails_WhenTheCheckoutStarts_ThenItIsUnavailable()
    {
        // Given (AF-11)
        using var stub = PaddleStub.Start();
        FindsCustomers(stub);
        stub.Handler.AnswerTimeout(HttpMethod.Post, PaddleStub.CustomersPath);

        // When
        var result = await stub.Provider().CreateCheckoutAsync(Plan(email: Email), Key, Token);

        // Then
        Assert.Equal(BillingOutcomes.Unavailable, result.Outcome);
        Assert.Equal(new[] { "GET /customers", "POST /customers" }, Routes(stub));
    }

    [Fact]
    public async Task GivenTheCustomerExistsButIsNotFoundAgain_WhenTheCheckoutStarts_ThenTheRefusedCreateIsTheResult()
    {
        // Given (AF-11): Paddle says the email is taken, and still lists no customer with it
        using var stub = PaddleStub.Start();
        FindsCustomers(stub);
        stub.Handler.Answer(HttpMethod.Post, PaddleStub.CustomersPath, HttpStatusCode.Conflict,
            PaddleStub.Error(PaddleStub.CustomerAlreadyExists));
        FindsCustomers(stub);

        // When
        var result = await stub.Provider().CreateCheckoutAsync(Plan(email: Email), Key, Token);

        // Then: the failed create is the checkout's result, and no transaction is created without its customer
        Assert.Equal((BillingOutcomes.Rejected, PaddleStub.CustomerAlreadyExists),
            (result.Outcome, result.ErrorCode));
        Assert.Equal(new[] { "GET /customers", "POST /customers", "GET /customers" }, Routes(stub));
    }

    [Fact]
    public async Task GivenReadingTheCustomerAgainFails_WhenTheCheckoutStarts_ThenThatIsTheCheckoutsResult()
    {
        // Given (AF-11)
        using var stub = PaddleStub.Start();
        FindsCustomers(stub);
        stub.Handler.Answer(HttpMethod.Post, PaddleStub.CustomersPath, HttpStatusCode.Conflict,
            PaddleStub.Error(PaddleStub.CustomerAlreadyExists));
        stub.Handler.AnswerNetworkFailure(HttpMethod.Get, PaddleStub.CustomersPath);

        // When
        var result = await stub.Provider().CreateCheckoutAsync(Plan(email: Email), Key, Token);

        // Then
        Assert.Equal(BillingOutcomes.Unavailable, result.Outcome);
        Assert.Equal(new[] { "GET /customers", "POST /customers", "GET /customers" }, Routes(stub));
    }

    [Fact]
    public async Task GivenTheSameKeyAfterATimeout_WhenTheCheckoutStartsAgain_ThenASecondTransactionIsCreated()
    {
        // Given (AF-12, BR-26): Paddle takes no idempotency key, so the first call's transaction, if Paddle made
        // one, stays a draft no customer ever saw
        using var stub = PaddleStub.Start();
        stub.Handler.AnswerTimeout(HttpMethod.Post, PaddleStub.TransactionsPath);
        stub.Handler.Answer(HttpMethod.Post, PaddleStub.TransactionsPath, HttpStatusCode.Created,
            PaddleStub.Transaction("txn_fake_0002"));
        var provider = stub.Provider();

        // When
        var first = await provider.CreateCheckoutAsync(Plan(), Key, Token);
        var second = await provider.CreateCheckoutAsync(Plan(), Key, Token);

        // Then: both calls reached Paddle, the same, and neither carried the key
        Assert.Equal(BillingOutcomes.Unavailable, first.Outcome);
        Assert.Equal((BillingOutcomes.Ok, "txn_fake_0002"), (second.Outcome, second.Value!.Id));
        Assert.Equal(new[] { "POST /transactions", "POST /transactions" }, Routes(stub));
        Assert.Equal(stub.Requests[0].Body, stub.Requests[1].Body);
        Assert.All(stub.Requests, request =>
        {
            Assert.DoesNotContain(Key, request.Body);
            Assert.DoesNotContain(request.Headers, header => header.Value.Contains(Key, StringComparison.Ordinal));
        });
    }

    [Fact]
    public async Task GivenNoRequest_WhenTheCheckoutStarts_ThenTheArgumentIsRefused()
    {
        // Given
        using var stub = PaddleStub.Start();

        // Then: a programming error, not an answer of Paddle's
        await Assert.ThrowsAsync<ArgumentNullException>(() =>
            stub.Provider().CreateCheckoutAsync(null!, Key, Token));
    }

    [Fact]
    public async Task GivenTheCallersTokenIsCanceled_WhenTheCheckoutStarts_ThenTheCancellationIsTheCallers()
    {
        // Given: the one way a call throws
        using var stub = Creating();
        using var canceled = new CancellationTokenSource();
        await canceled.CancelAsync();

        // Then
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            stub.Provider().CreateCheckoutAsync(Plan(), Key, canceled.Token));
    }

    [Fact]
    public async Task GivenACheckoutWithAnEmail_WhenTheKitsStubAnswersIt_ThenItsCallsCarryTheEmailReferenceAndProof()
    {
        // Given: the stub as the conformance kit programs it, in neutral terms
        using var stub = PaddleStub.Start();
        stub.Answer(ProviderOperations.CreateCheckout, StubAnswer.Ok());
        stub.Answer(ProviderOperations.CreateCheckout, StubAnswer.Ok());
        var provider = stub.Provider();

        // When: a first-time customer, then the same one again
        var first = await provider.CreateCheckoutAsync(Plan(email: Email), Key, Token);
        var second = await provider.CreateCheckoutAsync(Plan(email: Email), "checkout-key-2", Token);

        // Then: found or created, then found, and every call of the operation reports the email
        Assert.Equal((BillingOutcomes.Ok, BillingOutcomes.Ok), (first.Outcome, second.Outcome));
        Assert.NotEqual(first.Value!.Id, second.Value!.Id);
        Assert.Equal(
            new[] { "GET /customers", "POST /customers", "POST /transactions", "GET /customers", "POST /transactions" },
            Routes(stub));
        Assert.All(stub.Calls, call =>
            Assert.Equal((ProviderOperations.CreateCheckout, Email, null), (call.Operation, call.CustomerEmail,
                call.IdempotencyKey)));
        var created = stub.Calls[2];
        Assert.Equal(Reference, created.Reference);
        Assert.True(ReferenceProof.Verifies(created.Reference, created.Proof, PaddleSettings.WebhookSecret));
    }

    [Fact]
    public async Task GivenEachFailureTheKitQueues_WhenTheCheckoutStarts_ThenTheStubAnswersItInPaddlesForm()
    {
        // Given: the kit's neutral answers, each used up by one call
        using var stub = PaddleStub.Start();
        var provider = stub.Provider();
        StubAnswer[] answers =
        [
            StubAnswer.ClientError("kit_refused"), StubAnswer.ServerError(), StubAnswer.Timeout(),
            StubAnswer.NetworkFailure(), StubAnswer.NotWhatWasAsked()
        ];
        var results = new List<BillingResult<CheckoutSession>>();

        // When
        foreach (var answer in answers)
        {
            stub.Answer(ProviderOperations.CreateCheckout, answer);
            results.Add(await provider.CreateCheckoutAsync(Plan(), Key, Token));
        }

        // Then
        Assert.Equal((BillingOutcomes.Rejected, "kit_refused"), (results[0].Outcome, results[0].ErrorCode));
        Assert.All(results.Skip(1), result => Assert.Equal(BillingOutcomes.Unavailable, result.Outcome));
        Assert.Equal(5, stub.Calls.Count);
        Assert.Empty(stub.Handler.UnmatchedRequests);
    }

    [Fact]
    public async Task GivenAFailureTheKitQueues_WhenACheckoutWithAnEmailStarts_ThenItsFirstRequestFails()
    {
        // Given
        using var stub = PaddleStub.Start();
        stub.Answer(ProviderOperations.CreateCheckout, StubAnswer.ServerError());

        // When
        var result = await stub.Provider().CreateCheckoutAsync(Plan(email: Email), Key, Token);

        // Then: the search for the customer, and nothing after it
        Assert.Equal(BillingOutcomes.Unavailable, result.Outcome);
        Assert.Equal("GET /customers", Route(Assert.Single(stub.Requests)));
    }

    [Theory]
    [InlineData("draft", CheckoutStates.Open)]
    [InlineData("ready", CheckoutStates.Open)]
    [InlineData("billed", CheckoutStates.Paid)]
    [InlineData("paid", CheckoutStates.Paid)]
    [InlineData("completed", CheckoutStates.Paid)]
    [InlineData("past_due", CheckoutStates.Paid)]
    [InlineData("canceled", CheckoutStates.Canceled)]
    public async Task GivenATransactionInADocumentedStatus_WhenTheAppReadsTheCheckout_ThenItsStateAndStatusAreAnswered(
        string status, CheckoutStates state)
    {
        // Given
        using var stub = Standing(status);

        // When
        var result = await stub.Provider().GetCheckoutStateAsync(TransactionId, Token);

        // Then: the neutral state, and Paddle's status exactly as it reported it (steps 3 and 4, FR-CK-14, FR-CK-15)
        Assert.Equal(BillingOutcomes.Ok, result.Outcome);
        Assert.Equal((state, status), (result.Value!.State, result.Value.RawStatus));

        // And: one read of the transaction, which sends nothing but its id and the key (step 2)
        var request = Assert.Single(stub.Requests);
        Assert.Equal(($"GET {s_transactionPath}", "", null), (Route(request), request.Query, request.Body));
        Assert.Equal($"Bearer {PaddleSettings.ApiKey}", request.Headers["Authorization"]);
        Assert.DoesNotContain(request.Headers.Keys,
            name => name.Contains("idempotency", StringComparison.OrdinalIgnoreCase));
        Assert.Empty(stub.Logs.Lines);
    }

    [Fact]
    public async Task GivenATransactionPaddleDoesNotKnow_WhenTheAppReadsTheCheckout_ThenItIsRejectedWithPaddlesCode()
    {
        // Given (AF-01)
        using var stub = PaddleStub.Start();
        stub.Handler.Answer(HttpMethod.Get, s_transactionPath, HttpStatusCode.NotFound,
            PaddleStub.Error("not_found"));

        // When
        var result = await stub.Provider().GetCheckoutStateAsync(TransactionId, Token);

        // Then
        Assert.Equal((BillingOutcomes.Rejected, "not_found"), (result.Outcome, result.ErrorCode));
        Assert.Null(result.Value);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, "authentication_malformed")]
    [InlineData(HttpStatusCode.Forbidden, "forbidden")]
    public async Task GivenPaddleRefusesTheApiKey_WhenTheAppReadsTheCheckout_ThenItIsRejectedWithPaddlesCode(
        HttpStatusCode status, string code)
    {
        // Given (AF-02)
        using var stub = PaddleStub.Start();
        stub.Handler.Answer(HttpMethod.Get, s_transactionPath, status, PaddleStub.Error(code, "authentication"));

        // When
        var result = await stub.Provider().GetCheckoutStateAsync(TransactionId, Token);

        // Then
        Assert.Equal((BillingOutcomes.Rejected, code), (result.Outcome, result.ErrorCode));
    }

    [Fact]
    public async Task GivenARefusalWithoutAnErrorCode_WhenTheAppReadsTheCheckout_ThenItIsRejectedWithNoCode()
    {
        // Given: a 4xx that is not Paddle's JSON
        using var stub = PaddleStub.Start();
        stub.Handler.Answer(HttpMethod.Get, s_transactionPath, HttpStatusCode.NotFound, "Not Found", "text/plain");

        // When
        var result = await stub.Provider().GetCheckoutStateAsync(TransactionId, Token);

        // Then (FR-CL-02)
        Assert.Equal((BillingOutcomes.Rejected, null), (result.Outcome, result.ErrorCode));
    }

    [Theory]
    [InlineData("pending")]
    [InlineData("expired")]
    [InlineData("Draft")]
    [InlineData("PAID")]
    [InlineData(" canceled")]
    [InlineData("")]
    public async Task GivenAStatusThePackageDoesNotMap_WhenTheAppReadsTheCheckout_ThenItIsUnavailableAndLogged(
        string status)
    {
        // Given (AF-03): a status Paddle does not document, or not as Paddle writes it
        using var stub = Standing(status);

        // When
        var result = await stub.Provider().GetCheckoutStateAsync(TransactionId, Token);

        // Then: never a guess, which could let a paid checkout be paid again; the status is logged with the path
        // template (FR-CK-16)
        Assert.Equal((BillingOutcomes.Unavailable, null), (result.Outcome, result.ErrorCode));
        Assert.Null(result.Value);
        Assert.Equal($"Paddle answered GET /transactions/{{id}} with a status the package does not map: {status}",
            Assert.Single(stub.Logs.Lines).Message);
    }

    [Fact]
    public async Task GivenPaddleFails_WhenTheAppReadsTheCheckout_ThenItIsUnavailableAndLoggedByPathTemplate()
    {
        // Given (AF-04)
        using var stub = PaddleStub.Start();
        stub.Handler.Answer(HttpMethod.Get, s_transactionPath, HttpStatusCode.ServiceUnavailable);

        // When
        var result = await stub.Provider().GetCheckoutStateAsync(TransactionId, Token);

        // Then
        Assert.Equal((BillingOutcomes.Unavailable, null), (result.Outcome, result.ErrorCode));
        Assert.Equal("Paddle failed GET /transactions/{id} with 503", Assert.Single(stub.Logs.Lines).Message);
    }

    [Fact]
    public async Task GivenPaddleTimesOut_WhenTheAppReadsTheCheckout_ThenItIsUnavailableAndLoggedByPathTemplate()
    {
        // Given (AF-04)
        using var stub = PaddleStub.Start();
        stub.Handler.AnswerTimeout(HttpMethod.Get, s_transactionPath);

        // When
        var result = await stub.Provider().GetCheckoutStateAsync(TransactionId, Token);

        // Then
        Assert.Equal(BillingOutcomes.Unavailable, result.Outcome);
        Assert.Equal("Paddle timed out on GET /transactions/{id}", Assert.Single(stub.Logs.Lines).Message);
    }

    [Fact]
    public async Task GivenPaddleCannotBeReached_WhenTheAppReadsTheCheckout_ThenItIsUnavailableAndLoggedByPathTemplate()
    {
        // Given (AF-04)
        using var stub = PaddleStub.Start();
        stub.Handler.AnswerNetworkFailure(HttpMethod.Get, s_transactionPath);

        // When
        var result = await stub.Provider().GetCheckoutStateAsync(TransactionId, Token);

        // Then
        Assert.Equal(BillingOutcomes.Unavailable, result.Outcome);
        Assert.Equal("Paddle was unreachable on GET /transactions/{id}", Assert.Single(stub.Logs.Lines).Message);
    }

    [Theory]
    [InlineData("<html>Maintenance</html>")]
    [InlineData("{\"data\":null}")]
    [InlineData("{\"data\":{\"id\":\"txn_fake_0001\"}}")]
    [InlineData("{\"data\":{\"id\":\"txn_fake_0001\",\"status\":null}}")]
    public async Task GivenATransactionWithoutAStatus_WhenTheAppReadsTheCheckout_ThenItIsUnavailable(string answer)
    {
        // Given: a 2xx the read cannot find a status in
        using var stub = PaddleStub.Start();
        stub.Handler.Answer(HttpMethod.Get, s_transactionPath, HttpStatusCode.OK, answer);

        // When
        var result = await stub.Provider().GetCheckoutStateAsync(TransactionId, Token);

        // Then (FR-CL-06)
        Assert.Equal(BillingOutcomes.Unavailable, result.Outcome);
        Assert.Equal("Paddle answered GET /transactions/{id} with 200, but not what was asked",
            Assert.Single(stub.Logs.Lines).Message);
    }

    [Fact]
    public async Task GivenAnIdWithCharactersOfAnAddress_WhenTheAppReadsTheCheckout_ThenTheyAreEscaped()
    {
        // Given: an id is the app's to pass and Paddle's to know; it names one transaction, whatever it holds
        const string escaped = "/transactions/txn%20fake%2F0001%3Fstatus%3Dpaid%23x";
        using var stub = PaddleStub.Start();
        stub.Handler.Answer(HttpMethod.Get, escaped, HttpStatusCode.NotFound, PaddleStub.Error("not_found"));

        // When
        var result = await stub.Provider().GetCheckoutStateAsync("txn fake/0001?status=paid#x", Token);

        // Then
        Assert.Equal((BillingOutcomes.Rejected, "not_found"), (result.Outcome, result.ErrorCode));
        var request = Assert.Single(stub.Requests);
        Assert.Equal((escaped, ""), (request.Path, request.Query));
    }

    [Fact]
    public async Task GivenNoCheckoutId_WhenTheAppReadsTheCheckout_ThenTheArgumentIsRefused()
    {
        // Given
        using var stub = PaddleStub.Start();

        // Then: a programming error, not an answer of Paddle's
        await Assert.ThrowsAsync<ArgumentNullException>(() => stub.Provider().GetCheckoutStateAsync(null!, Token));
        Assert.Empty(stub.Requests);
    }

    [Fact]
    public async Task GivenTheCallersTokenIsCanceled_WhenTheAppReadsTheCheckout_ThenTheCancellationIsTheCallers()
    {
        // Given: the one way a call throws
        using var stub = Standing("ready");
        using var canceled = new CancellationTokenSource();
        await canceled.CancelAsync();

        // Then
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            stub.Provider().GetCheckoutStateAsync(TransactionId, canceled.Token));
    }

    [Fact]
    public async Task GivenStatusesTheKitQueues_WhenAnyCheckoutIsRead_ThenTheStubReportsEachExactlyAsGiven()
    {
        // Given: the stub as the conformance kit programs it, with a status Paddle documents and one of the kit's
        // own making, each for the next read, whatever checkout it names
        using var stub = PaddleStub.Start();
        var provider = stub.Provider();
        stub.Answer(ProviderOperations.GetCheckoutState, StubAnswer.Status("past_due"));
        stub.Answer(ProviderOperations.GetCheckoutState, StubAnswer.Status("kit-status-0001"));

        // When
        var documented = await provider.GetCheckoutStateAsync("txn_fake_kit_0001", Token);
        var undocumented = await provider.GetCheckoutStateAsync("txn_fake_kit_0002", Token);

        // Then
        Assert.Equal(BillingOutcomes.Ok, documented.Outcome);
        Assert.Equal((CheckoutStates.Paid, "past_due"), (documented.Value!.State, documented.Value.RawStatus));
        Assert.Equal(BillingOutcomes.Unavailable, undocumented.Outcome);
        Assert.EndsWith("does not map: kit-status-0001", Assert.Single(stub.Logs.Lines).Message);

        // And: each read is a call of the operation, answered as Paddle answers the transaction it names
        Assert.Equal(new[] { "GET /transactions/txn_fake_kit_0001", "GET /transactions/txn_fake_kit_0002" },
            Routes(stub));
        Assert.All(stub.Calls, call => Assert.Equal(new StubCall(ProviderOperations.GetCheckoutState), call));
        Assert.Equal(2, stub.Calls.Count);
        Assert.Empty(stub.Handler.UnmatchedRequests);
    }

    [Fact]
    public async Task GivenAnOkAnswerTheKitQueues_WhenACheckoutIsRead_ThenItIsATransactionStillOpen()
    {
        // Given: Ok says no status, so the stub reports the one of a transaction just created
        using var stub = PaddleStub.Start();
        stub.Answer(ProviderOperations.GetCheckoutState, StubAnswer.Ok());

        // When
        var result = await stub.Provider().GetCheckoutStateAsync("txn_fake_kit_0001", Token);

        // Then
        Assert.Equal(BillingOutcomes.Ok, result.Outcome);
        Assert.Equal((CheckoutStates.Open, "draft"), (result.Value!.State, result.Value.RawStatus));
    }

    [Fact]
    public async Task GivenEachFailureTheKitQueues_WhenACheckoutIsRead_ThenTheStubAnswersItInPaddlesForm()
    {
        // Given: the kit's neutral answers, each used up by one read
        using var stub = PaddleStub.Start();
        var provider = stub.Provider();
        StubAnswer[] answers =
        [
            StubAnswer.ClientError("kit_refused"), StubAnswer.ServerError(), StubAnswer.Timeout(),
            StubAnswer.NetworkFailure(), StubAnswer.NotWhatWasAsked()
        ];
        var results = new List<BillingResult<CheckoutStatus>>();

        // When
        foreach (var answer in answers)
        {
            stub.Answer(ProviderOperations.GetCheckoutState, answer);
            results.Add(await provider.GetCheckoutStateAsync($"txn_fake_kit_{results.Count:D4}", Token));
        }

        // Then
        Assert.Equal((BillingOutcomes.Rejected, "kit_refused"), (results[0].Outcome, results[0].ErrorCode));
        Assert.All(results.Skip(1), result => Assert.Equal(BillingOutcomes.Unavailable, result.Outcome));
        Assert.Equal(5, stub.Calls.Count);
        Assert.Empty(stub.Handler.UnmatchedRequests);
    }

    [Fact]
    public async Task GivenAnAnswerQueuedForAReadAndOneForACheckout_WhenEachOperationIsCalled_ThenEachGetsItsOwn()
    {
        // Given: an answer waits for its own operation, and one answer serves one read
        using var stub = PaddleStub.Start();
        var provider = stub.Provider();
        stub.Answer(ProviderOperations.GetCheckoutState, StubAnswer.Status("paid"));
        stub.Answer(ProviderOperations.CreateCheckout, StubAnswer.Ok());

        // When
        var started = await provider.CreateCheckoutAsync(Plan(), Key, Token);
        var read = await provider.GetCheckoutStateAsync(started.Value!.Id, Token);
        var readAgain = await provider.GetCheckoutStateAsync(started.Value.Id, Token);

        // Then: the second read finds no answer queued, as any request the kit did not program
        Assert.Equal((BillingOutcomes.Ok, "paid"), (read.Outcome, read.Value!.RawStatus));
        Assert.Equal(BillingOutcomes.Unavailable, readAgain.Outcome);
        Assert.Equal(
            new[]
            {
                ProviderOperations.CreateCheckout, ProviderOperations.GetCheckoutState,
                ProviderOperations.GetCheckoutState
            }, stub.Calls.Select(call => call.Operation));
        Assert.Single(stub.Handler.UnmatchedRequests);
    }

    [Theory]
    [InlineData("draft")]
    [InlineData("ready")]
    public async Task GivenATransactionStillOpen_WhenTheAppCancelsTheCheckout_ThenItsStatusIsSetToCanceled(
        string status)
    {
        // Given (main flow)
        using var stub = Standing(status);
        Cancels(stub);

        // When
        var result = await stub.Provider().CancelCheckoutAsync(TransactionId, CancelKey, Token);

        // Then: Canceled, with no expiry, which Paddle's transactions have none of (step 4)
        Assert.Equal(BillingOutcomes.Ok, result.Outcome);
        Assert.Equal(CheckoutCancellationStates.Canceled, result.Value!.State);
        Assert.Null(result.Value.ExpiresAt);

        // And: the transaction is read, then its status set and nothing else (steps 2 and 3, FR-CK-18)
        Assert.Equal(new[] { $"GET {s_transactionPath}", $"PATCH {s_transactionPath}" }, Routes(stub));
        Assert.Equal(("", null), (stub.Requests[0].Query, stub.Requests[0].Body));
        Assert.Equal(("", "{\"status\":\"canceled\"}"), (stub.Requests[1].Query, stub.Requests[1].Body));
        Assert.StartsWith("application/json", stub.Requests[1].Headers["Content-Type"]);

        // And: each request carries the API key, and neither the app's key, which Paddle takes none of (FR-CL-12,
        // FR-CL-13)
        Assert.All(stub.Requests, request =>
        {
            Assert.Equal($"Bearer {PaddleSettings.ApiKey}", request.Headers["Authorization"]);
            Assert.DoesNotContain(request.Headers.Keys,
                name => name.Contains("idempotency", StringComparison.OrdinalIgnoreCase));
            Assert.DoesNotContain(request.Headers,
                header => header.Value.Contains(CancelKey, StringComparison.Ordinal));
        });
        Assert.Empty(stub.Logs.Lines);
    }

    [Theory]
    [InlineData("billed")]
    [InlineData("paid")]
    [InlineData("completed")]
    [InlineData("past_due")]
    public async Task GivenATransactionThatIsPaid_WhenTheCheckoutIsCanceled_ThenItAnswersAlreadyPaid(string status)
    {
        // Given (AF-01)
        using var stub = Standing(status);

        // When
        var result = await stub.Provider().CancelCheckoutAsync(TransactionId, CancelKey, Token);

        // Then (FR-CK-17)
        Assert.Equal(BillingOutcomes.Ok, result.Outcome);
        Assert.Equal(CheckoutCancellationStates.AlreadyPaid, result.Value!.State);
        Assert.Null(result.Value.ExpiresAt);

        // And: nothing is changed: the read is the only request
        Assert.Equal($"GET {s_transactionPath}", Route(Assert.Single(stub.Requests)));
        Assert.Empty(stub.Logs.Lines);
    }

    [Fact]
    public async Task GivenATransactionAlreadyCanceled_WhenTheCheckoutIsCanceled_ThenItAnswersCanceledAndChangesNothing()
    {
        // Given (AF-02)
        using var stub = Standing("canceled");

        // When
        var result = await stub.Provider().CancelCheckoutAsync(TransactionId, CancelKey, Token);

        // Then (FR-CK-19)
        Assert.Equal(BillingOutcomes.Ok, result.Outcome);
        Assert.Equal(CheckoutCancellationStates.Canceled, result.Value!.State);
        Assert.Null(result.Value.ExpiresAt);
        Assert.Equal($"GET {s_transactionPath}", Route(Assert.Single(stub.Requests)));
        Assert.Empty(stub.Logs.Lines);
    }

    [Theory]
    [InlineData(HttpStatusCode.BadRequest, "transaction_immutable")]
    [InlineData(HttpStatusCode.Conflict, "transaction_invalid_status_change")]
    [InlineData(HttpStatusCode.Forbidden, "forbidden")]
    public async Task GivenPaddleRefusesTheCancel_WhenTheCheckoutIsCanceled_ThenItIsRejectedWithPaddlesCode(
        HttpStatusCode status, string code)
    {
        // Given (AF-03): a transaction Paddle created for a subscription, or one paid since it was read
        using var stub = Standing("ready");
        stub.Handler.Answer(HttpMethod.Patch, s_transactionPath, status, PaddleStub.Error(code));

        // When
        var result = await stub.Provider().CancelCheckoutAsync(TransactionId, CancelKey, Token);

        // Then (FR-CK-20)
        Assert.Equal((BillingOutcomes.Rejected, code), (result.Outcome, result.ErrorCode));
        Assert.Null(result.Value);
        Assert.Equal(new[] { $"GET {s_transactionPath}", $"PATCH {s_transactionPath}" }, Routes(stub));
        Assert.Equal($"Paddle refused PATCH /transactions/{{id}} with {(int)status} {code}",
            Assert.Single(stub.Logs.Lines).Message);
    }

    [Fact]
    public async Task GivenARefusalWithoutAnErrorCode_WhenTheCheckoutIsCanceled_ThenItIsRejectedWithNoCode()
    {
        // Given: a 4xx that is not Paddle's JSON
        using var stub = Standing("draft");
        stub.Handler.Answer(HttpMethod.Patch, s_transactionPath, HttpStatusCode.BadRequest, "Bad Request",
            "text/plain");

        // When
        var result = await stub.Provider().CancelCheckoutAsync(TransactionId, CancelKey, Token);

        // Then (FR-CL-02)
        Assert.Equal((BillingOutcomes.Rejected, null), (result.Outcome, result.ErrorCode));
    }

    [Fact]
    public async Task GivenATransactionPaddleDoesNotKnow_WhenTheCheckoutIsCanceled_ThenItIsRejectedWithPaddlesCode()
    {
        // Given (AF-04): the read finds no such transaction
        using var stub = PaddleStub.Start();
        stub.Handler.Answer(HttpMethod.Get, s_transactionPath, HttpStatusCode.NotFound,
            PaddleStub.Error("not_found"));

        // When
        var result = await stub.Provider().CancelCheckoutAsync(TransactionId, CancelKey, Token);

        // Then: the read's refusal is the cancel's, and nothing is asked after it
        Assert.Equal((BillingOutcomes.Rejected, "not_found"), (result.Outcome, result.ErrorCode));
        Assert.Null(result.Value);
        Assert.Equal($"GET {s_transactionPath}", Route(Assert.Single(stub.Requests)));
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, "authentication_malformed")]
    [InlineData(HttpStatusCode.Forbidden, "forbidden")]
    public async Task GivenPaddleRefusesTheApiKey_WhenTheCheckoutIsCanceled_ThenItIsRejectedWithPaddlesCode(
        HttpStatusCode status, string code)
    {
        // Given
        using var stub = PaddleStub.Start();
        stub.Handler.Answer(HttpMethod.Get, s_transactionPath, status, PaddleStub.Error(code, "authentication"));

        // When
        var result = await stub.Provider().CancelCheckoutAsync(TransactionId, CancelKey, Token);

        // Then (FR-CL-02)
        Assert.Equal((BillingOutcomes.Rejected, code), (result.Outcome, result.ErrorCode));
        Assert.Single(stub.Requests);
    }

    [Theory]
    [InlineData("pending")]
    [InlineData("expired")]
    [InlineData("Ready")]
    [InlineData("")]
    public async Task GivenAStatusThePackageDoesNotMap_WhenTheCheckoutIsCanceled_ThenItIsUnavailableAndLogged(
        string status)
    {
        // Given (AF-05)
        using var stub = Standing(status);

        // When
        var result = await stub.Provider().CancelCheckoutAsync(TransactionId, CancelKey, Token);

        // Then: never a guess that it is open, which would cancel it, or closed; the status is logged with the
        // read's path template
        Assert.Equal((BillingOutcomes.Unavailable, null), (result.Outcome, result.ErrorCode));
        Assert.Null(result.Value);
        Assert.Equal($"GET {s_transactionPath}", Route(Assert.Single(stub.Requests)));
        Assert.Equal($"Paddle answered GET /transactions/{{id}} with a status the package does not map: {status}",
            Assert.Single(stub.Logs.Lines).Message);
    }

    [Fact]
    public async Task GivenTheReadFails_WhenTheCheckoutIsCanceled_ThenItIsUnavailableAndNothingIsChanged()
    {
        // Given (AF-06): a failure, a timeout and an unreachable Paddle, each on the read of a cancel of its own
        using var failing = PaddleStub.Start();
        failing.Handler.Answer(HttpMethod.Get, s_transactionPath, HttpStatusCode.ServiceUnavailable);
        using var timingOut = PaddleStub.Start();
        timingOut.Handler.AnswerTimeout(HttpMethod.Get, s_transactionPath);
        using var unreachable = PaddleStub.Start();
        unreachable.Handler.AnswerNetworkFailure(HttpMethod.Get, s_transactionPath);

        // When
        var failed = await failing.Provider().CancelCheckoutAsync(TransactionId, CancelKey, Token);
        var timedOut = await timingOut.Provider().CancelCheckoutAsync(TransactionId, CancelKey, Token);
        var unreached = await unreachable.Provider().CancelCheckoutAsync(TransactionId, CancelKey, Token);

        // Then (FR-CL-03 – FR-CL-05)
        Assert.Equal((BillingOutcomes.Unavailable, null), (failed.Outcome, failed.ErrorCode));
        Assert.Equal(BillingOutcomes.Unavailable, timedOut.Outcome);
        Assert.Equal(BillingOutcomes.Unavailable, unreached.Outcome);
        Assert.Equal("Paddle failed GET /transactions/{id} with 503", Assert.Single(failing.Logs.Lines).Message);
        Assert.Equal("Paddle timed out on GET /transactions/{id}", Assert.Single(timingOut.Logs.Lines).Message);
        Assert.Equal("Paddle was unreachable on GET /transactions/{id}",
            Assert.Single(unreachable.Logs.Lines).Message);
        Assert.All(new[] { failing, timingOut, unreachable },
            stub => Assert.Equal($"GET {s_transactionPath}", Route(Assert.Single(stub.Requests))));
    }

    [Fact]
    public async Task GivenTheCancelFails_WhenTheCheckoutIsCanceled_ThenItIsUnavailableAndLoggedByPathTemplate()
    {
        // Given (AF-06): the transaction is read open, and the request that cancels it fails, times out or cannot
        // be made
        using var failing = Standing("ready");
        failing.Handler.Answer(HttpMethod.Patch, s_transactionPath, HttpStatusCode.BadGateway);
        using var timingOut = Standing("ready");
        timingOut.Handler.AnswerTimeout(HttpMethod.Patch, s_transactionPath);
        using var unreachable = Standing("ready");
        unreachable.Handler.AnswerNetworkFailure(HttpMethod.Patch, s_transactionPath);

        // When
        var failed = await failing.Provider().CancelCheckoutAsync(TransactionId, CancelKey, Token);
        var timedOut = await timingOut.Provider().CancelCheckoutAsync(TransactionId, CancelKey, Token);
        var unreached = await unreachable.Provider().CancelCheckoutAsync(TransactionId, CancelKey, Token);

        // Then: whether Paddle canceled it is not known; a repeat reads it again
        Assert.Equal((BillingOutcomes.Unavailable, null), (failed.Outcome, failed.ErrorCode));
        Assert.Equal(BillingOutcomes.Unavailable, timedOut.Outcome);
        Assert.Equal(BillingOutcomes.Unavailable, unreached.Outcome);
        Assert.Equal("Paddle failed PATCH /transactions/{id} with 502", Assert.Single(failing.Logs.Lines).Message);
        Assert.Equal("Paddle timed out on PATCH /transactions/{id}", Assert.Single(timingOut.Logs.Lines).Message);
        Assert.Equal("Paddle was unreachable on PATCH /transactions/{id}",
            Assert.Single(unreachable.Logs.Lines).Message);
    }

    [Theory]
    [InlineData("<html>Maintenance</html>")]
    [InlineData("{\"data\":null}")]
    [InlineData("{\"data\":{\"id\":\"txn_fake_0001\"}}")]
    [InlineData("{\"data\":{\"id\":\"txn_fake_0001\",\"status\":null}}")]
    public async Task GivenATransactionWithoutAStatus_WhenTheCheckoutIsCanceled_ThenItIsUnavailableAndNothingIsChanged(
        string answer)
    {
        // Given: a 2xx the read cannot find a status in
        using var stub = PaddleStub.Start();
        stub.Handler.Answer(HttpMethod.Get, s_transactionPath, HttpStatusCode.OK, answer);

        // When
        var result = await stub.Provider().CancelCheckoutAsync(TransactionId, CancelKey, Token);

        // Then (FR-CL-06)
        Assert.Equal(BillingOutcomes.Unavailable, result.Outcome);
        Assert.Equal($"GET {s_transactionPath}", Route(Assert.Single(stub.Requests)));
    }

    [Theory]
    [InlineData("")]
    [InlineData("<html>Maintenance</html>")]
    public async Task GivenACancelAnsweredWithWhatIsNotJson_WhenTheCheckoutIsCanceled_ThenItIsUnavailable(string answer)
    {
        // Given: a 2xx that is not Paddle's answer
        using var stub = Standing("draft");
        stub.Handler.Answer(HttpMethod.Patch, s_transactionPath, HttpStatusCode.OK, answer, "text/html");

        // When
        var result = await stub.Provider().CancelCheckoutAsync(TransactionId, CancelKey, Token);

        // Then (FR-CL-06)
        Assert.Equal((BillingOutcomes.Unavailable, null), (result.Outcome, result.ErrorCode));
        Assert.Equal("Paddle answered PATCH /transactions/{id} with 200, but not what was asked",
            Assert.Single(stub.Logs.Lines).Message);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    public async Task GivenNoIdempotencyKey_WhenTheCheckoutIsCanceled_ThenItIsRejectedWithoutCallingPaddle(string? key)
    {
        // Given (AF-07)
        using var stub = Standing("ready");

        // When
        var result = await stub.Provider().CancelCheckoutAsync(TransactionId, key!, Token);

        // Then
        Assert.Equal((BillingOutcomes.Rejected, BillingErrorCodes.IdempotencyKeyMissing),
            (result.Outcome, result.ErrorCode));
        Assert.Null(result.Value);
        Assert.Empty(stub.Requests);
        Assert.Empty(stub.Logs.Lines);
    }

    [Fact]
    public async Task GivenAnIdempotencyKeyOf256Characters_WhenTheCheckoutIsCanceled_ThenItIsRejectedWithoutCallingPaddle()
    {
        // Given (AF-07): 255 characters pass, 256 do not
        using var stub = Standing("paid");
        var provider = stub.Provider();

        // When
        var tooLong = await provider.CancelCheckoutAsync(TransactionId, new string('k', 256), Token);
        var sentBefore = stub.Requests.Count;
        var longest = await provider.CancelCheckoutAsync(TransactionId, new string('k', 255), Token);

        // Then
        Assert.Equal((BillingOutcomes.Rejected, BillingErrorCodes.IdempotencyKeyTooLong),
            (tooLong.Outcome, tooLong.ErrorCode));
        Assert.Equal(0, sentBefore);
        Assert.Equal(BillingOutcomes.Ok, longest.Outcome);
        Assert.Single(stub.Requests);
    }

    [Theory]
    [InlineData("")]
    [InlineData(".")]
    [InlineData("..")]
    public async Task GivenAnIdThatNamesNoTransaction_WhenTheCheckoutIsCanceled_ThenItIsRejectedWithoutCallingPaddle(
        string id)
    {
        // Given: an id that, as the last segment of the address, would name not one transaction but every
        // transaction ("" and ".") or the API's root (".."): no request that changes something is sent there
        using var stub = PaddleStub.Start();

        // When
        var result = await stub.Provider().CancelCheckoutAsync(id, CancelKey, Token);

        // Then: refused as no transaction's id, with no code, since none is Paddle's and the core has none for an id
        Assert.Equal((BillingOutcomes.Rejected, null), (result.Outcome, result.ErrorCode));
        Assert.Null(result.Value);
        Assert.Empty(stub.Requests);
        Assert.Empty(stub.Logs.Lines);
    }

    [Fact]
    public async Task GivenAWrongKeyAndAnIdThatNamesNoTransaction_WhenTheCheckoutIsCanceled_ThenTheKeyIsAnsweredFirst()
    {
        // Given (FR-CL-13): the key is checked before anything else
        using var stub = PaddleStub.Start();

        // When
        var result = await stub.Provider().CancelCheckoutAsync("..", "", Token);

        // Then
        Assert.Equal((BillingOutcomes.Rejected, BillingErrorCodes.IdempotencyKeyMissing),
            (result.Outcome, result.ErrorCode));
        Assert.Empty(stub.Requests);
    }

    [Theory]
    [InlineData("...")]
    [InlineData(".txn")]
    [InlineData("%2E%2E")]
    [InlineData(" ")]
    public async Task GivenAnIdThatOnlyLooksLikeADotSegment_WhenTheCheckoutIsCanceled_ThenPaddleIsAsked(string id)
    {
        // Given: an id that stays one segment of the address is Paddle's to know or not
        var path = PaddleStub.TransactionPath(id);
        using var stub = PaddleStub.Start();
        stub.Handler.Answer(HttpMethod.Get, path, HttpStatusCode.NotFound, PaddleStub.Error("not_found"));

        // When
        var result = await stub.Provider().CancelCheckoutAsync(id, CancelKey, Token);

        // Then
        Assert.Equal((BillingOutcomes.Rejected, "not_found"), (result.Outcome, result.ErrorCode));
        Assert.Equal($"GET {path}", Route(Assert.Single(stub.Requests)));
    }

    [Fact]
    public async Task GivenAnIdWithCharactersOfAnAddress_WhenTheCheckoutIsCanceled_ThenTheyAreEscapedInBothRequests()
    {
        // Given: an id names one transaction, whatever it holds
        const string id = "txn fake/0001?status=paid#x";
        const string escaped = "/transactions/txn%20fake%2F0001%3Fstatus%3Dpaid%23x";
        using var stub = PaddleStub.Start();
        stub.Handler.Answer(HttpMethod.Get, escaped, HttpStatusCode.OK, PaddleStub.Transaction(id, "ready"));
        stub.Handler.Answer(HttpMethod.Patch, escaped, HttpStatusCode.OK, PaddleStub.Transaction(id, "canceled"));

        // When
        var result = await stub.Provider().CancelCheckoutAsync(id, CancelKey, Token);

        // Then
        Assert.Equal(BillingOutcomes.Ok, result.Outcome);
        Assert.Equal(CheckoutCancellationStates.Canceled, result.Value!.State);
        Assert.Equal(new[] { $"GET {escaped}", $"PATCH {escaped}" }, Routes(stub));
        Assert.All(stub.Requests, request => Assert.Equal("", request.Query));
    }

    [Fact]
    public async Task GivenTheSameKeyAfterATimeout_WhenTheCheckoutIsCanceledAgain_ThenNothingIsChangedTwice()
    {
        // Given (BR-26): Paddle takes no idempotency key; the first cancel reached Paddle and its answer was lost
        using var stub = Standing("ready");
        stub.Handler.AnswerTimeout(HttpMethod.Patch, s_transactionPath);
        stub.Handler.Answer(HttpMethod.Get, s_transactionPath, HttpStatusCode.OK,
            PaddleStub.Transaction(TransactionId, "canceled"));
        var provider = stub.Provider();

        // When
        var first = await provider.CancelCheckoutAsync(TransactionId, CancelKey, Token);
        var second = await provider.CancelCheckoutAsync(TransactionId, CancelKey, Token);

        // Then: the repeat reads the transaction canceled and asks for nothing more
        Assert.Equal(BillingOutcomes.Unavailable, first.Outcome);
        Assert.Equal(BillingOutcomes.Ok, second.Outcome);
        Assert.Equal(CheckoutCancellationStates.Canceled, second.Value!.State);
        Assert.Equal(
            new[] { $"GET {s_transactionPath}", $"PATCH {s_transactionPath}", $"GET {s_transactionPath}" },
            Routes(stub));
    }

    [Fact]
    public async Task GivenNoCheckoutId_WhenTheCheckoutIsCanceled_ThenTheArgumentIsRefused()
    {
        // Given
        using var stub = PaddleStub.Start();

        // Then: a programming error, not an answer of Paddle's
        await Assert.ThrowsAsync<ArgumentNullException>(() =>
            stub.Provider().CancelCheckoutAsync(null!, CancelKey, Token));
        Assert.Empty(stub.Requests);
    }

    [Fact]
    public async Task GivenTheCallersTokenIsCanceled_WhenTheCheckoutIsCanceled_ThenTheCancellationIsTheCallers()
    {
        // Given: the one way a call throws
        using var stub = Standing("ready");
        using var canceled = new CancellationTokenSource();
        await canceled.CancelAsync();

        // Then
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            stub.Provider().CancelCheckoutAsync(TransactionId, CancelKey, canceled.Token));
    }

    [Theory]
    [InlineData("draft")]
    [InlineData("ready")]
    public async Task GivenAnOpenStatusTheKitQueuesForACancel_WhenACheckoutIsCanceled_ThenTheStubAnswersBothRequests(
        string status)
    {
        // Given: the stub as the conformance kit programs it: what the checkout the next cancel names is, with an
        // expiry, which Paddle's transactions have none of
        using var stub = PaddleStub.Start();
        var provider = stub.Provider();
        stub.Answer(ProviderOperations.CancelCheckout,
            StubAnswer.Status(status, DateTimeOffset.UnixEpoch.AddHours(23)));

        // When
        var result = await provider.CancelCheckoutAsync("txn_fake_kit_0001", CancelKey, Token);

        // Then: the read reports the transaction open, and the stub lets it be canceled
        Assert.Equal(BillingOutcomes.Ok, result.Outcome);
        Assert.Equal(CheckoutCancellationStates.Canceled, result.Value!.State);
        Assert.Null(result.Value.ExpiresAt);
        Assert.Equal(new[] { "GET /transactions/txn_fake_kit_0001", "PATCH /transactions/txn_fake_kit_0001" },
            Routes(stub));

        // And: both requests are calls of the cancel, neither with a key, and the answer is used up
        Assert.Equal(2, stub.Calls.Count);
        Assert.All(stub.Calls, call => Assert.Equal(new StubCall(ProviderOperations.CancelCheckout), call));
        Assert.Empty(stub.Handler.UnmatchedRequests);

        var again = await provider.CancelCheckoutAsync("txn_fake_kit_0001", CancelKey, Token);

        Assert.Equal(BillingOutcomes.Unavailable, again.Outcome);
        Assert.Equal(ProviderOperations.GetCheckoutState, stub.Calls[^1].Operation);
        Assert.Single(stub.Handler.UnmatchedRequests);
    }

    [Theory]
    [InlineData("billed", CheckoutCancellationStates.AlreadyPaid)]
    [InlineData("paid", CheckoutCancellationStates.AlreadyPaid)]
    [InlineData("completed", CheckoutCancellationStates.AlreadyPaid)]
    [InlineData("past_due", CheckoutCancellationStates.AlreadyPaid)]
    [InlineData("canceled", CheckoutCancellationStates.Canceled)]
    public async Task GivenAClosedStatusTheKitQueuesForACancel_WhenACheckoutIsCanceled_ThenItsOneReadUsesTheAnswerUp(
        string status, CheckoutCancellationStates ended)
    {
        // Given: two cancels, each told what its checkout is
        using var stub = PaddleStub.Start();
        var provider = stub.Provider();
        stub.Answer(ProviderOperations.CancelCheckout, StubAnswer.Status(status));
        stub.Answer(ProviderOperations.CancelCheckout, StubAnswer.Status("draft"));

        // When
        var closed = await provider.CancelCheckoutAsync("txn_fake_kit_0001", CancelKey, Token);
        var open = await provider.CancelCheckoutAsync("txn_fake_kit_0002", "cancel-key-2", Token);

        // Then: the first cancel reads and stops; the second gets the answer queued after it
        Assert.Equal((BillingOutcomes.Ok, ended), (closed.Outcome, closed.Value!.State));
        Assert.Equal((BillingOutcomes.Ok, CheckoutCancellationStates.Canceled), (open.Outcome, open.Value!.State));
        Assert.Equal(
            new[]
            {
                "GET /transactions/txn_fake_kit_0001", "GET /transactions/txn_fake_kit_0002",
                "PATCH /transactions/txn_fake_kit_0002"
            }, Routes(stub));
        Assert.All(stub.Calls, call => Assert.Equal(ProviderOperations.CancelCheckout, call.Operation));
        Assert.Empty(stub.Handler.UnmatchedRequests);
    }

    [Fact]
    public async Task GivenAnOkAnswerTheKitQueuesForACancel_WhenACheckoutIsCanceled_ThenItIsAnOpenTransactionCanceled()
    {
        // Given: Ok says no status, so the transaction is as it was created, and Paddle cancels it
        using var stub = PaddleStub.Start();
        stub.Answer(ProviderOperations.CancelCheckout, StubAnswer.Ok());

        // When
        var result = await stub.Provider().CancelCheckoutAsync("txn_fake_kit_0001", CancelKey, Token);

        // Then
        Assert.Equal(BillingOutcomes.Ok, result.Outcome);
        Assert.Equal(CheckoutCancellationStates.Canceled, result.Value!.State);
        Assert.Equal(2, stub.Calls.Count);
        Assert.Empty(stub.Handler.UnmatchedRequests);
    }

    [Fact]
    public async Task GivenAStatusOfTheKitsOwnQueuedForACancel_WhenACheckoutIsCanceled_ThenItIsReportedAsGiven()
    {
        // Given: a status Paddle does not document, which no cancel follows with a request
        using var stub = PaddleStub.Start();
        stub.Answer(ProviderOperations.CancelCheckout, StubAnswer.Status("kit-status-0001"));

        // When
        var result = await stub.Provider().CancelCheckoutAsync("txn_fake_kit_0001", CancelKey, Token);

        // Then
        Assert.Equal(BillingOutcomes.Unavailable, result.Outcome);
        Assert.EndsWith("does not map: kit-status-0001", Assert.Single(stub.Logs.Lines).Message);
        Assert.Equal(new StubCall(ProviderOperations.CancelCheckout), Assert.Single(stub.Calls));
        Assert.Empty(stub.Handler.UnmatchedRequests);
    }

    [Fact]
    public async Task GivenEachFailureTheKitQueues_WhenACheckoutIsCanceled_ThenItsFirstRequestFailsInPaddlesForm()
    {
        // Given: the kit's neutral answers, each used up by the read a cancel starts with
        using var stub = PaddleStub.Start();
        var provider = stub.Provider();
        StubAnswer[] answers =
        [
            StubAnswer.ClientError("kit_refused"), StubAnswer.ServerError(), StubAnswer.Timeout(),
            StubAnswer.NetworkFailure(), StubAnswer.NotWhatWasAsked()
        ];
        var results = new List<BillingResult<CheckoutCancellation>>();

        // When
        foreach (var answer in answers)
        {
            stub.Answer(ProviderOperations.CancelCheckout, answer);
            results.Add(await provider.CancelCheckoutAsync($"txn_fake_kit_{results.Count:D4}", CancelKey, Token));
        }

        // Then
        Assert.Equal((BillingOutcomes.Rejected, "kit_refused"), (results[0].Outcome, results[0].ErrorCode));
        Assert.All(results.Skip(1), result => Assert.Equal(BillingOutcomes.Unavailable, result.Outcome));
        Assert.Equal(Enumerable.Repeat(ProviderOperations.CancelCheckout, 5),
            stub.Calls.Select(call => call.Operation));
        Assert.All(stub.Requests, request => Assert.Equal(HttpMethod.Get, request.Method));
        Assert.Empty(stub.Handler.UnmatchedRequests);
    }

    [Fact]
    public async Task GivenAnAnswerQueuedForACancelAndThenOneForARead_WhenEachIsCalledInTurn_ThenEachGetsItsOwn()
    {
        // Given: the kit queues an answer just before the call it is for. A read of a transaction belongs to the
        // cancel while a cancel's answer waits, and is a read of a checkout's state once it is used up
        using var stub = PaddleStub.Start();
        var provider = stub.Provider();

        // When
        stub.Answer(ProviderOperations.CancelCheckout, StubAnswer.Status("ready"));
        var canceled = await provider.CancelCheckoutAsync("txn_fake_kit_0001", CancelKey, Token);
        stub.Answer(ProviderOperations.GetCheckoutState, StubAnswer.Status("paid"));
        var read = await provider.GetCheckoutStateAsync("txn_fake_kit_0001", Token);

        // Then
        Assert.Equal((BillingOutcomes.Ok, CheckoutCancellationStates.Canceled),
            (canceled.Outcome, canceled.Value!.State));
        Assert.Equal((BillingOutcomes.Ok, "paid"), (read.Outcome, read.Value!.RawStatus));
        Assert.Equal(
            new[]
            {
                ProviderOperations.CancelCheckout, ProviderOperations.CancelCheckout,
                ProviderOperations.GetCheckoutState
            }, stub.Calls.Select(call => call.Operation));
        Assert.Empty(stub.Handler.UnmatchedRequests);
    }

    [Fact]
    public async Task GivenNoAnswerQueued_WhenACheckoutIsCanceledOverTheHandlersOwnAnswers_ThenItsCallsAreRecorded()
    {
        // Given: a test that programs Paddle's answers itself, as the package's own tests do
        using var stub = Standing("ready");
        Cancels(stub);

        // When
        await stub.Provider().CancelCheckoutAsync(TransactionId, CancelKey, Token);

        // Then: with no cancel's answer waiting, the read is recorded as a read; the request that cancels is the
        // cancel's whatever waits
        Assert.Equal(new[] { ProviderOperations.GetCheckoutState, ProviderOperations.CancelCheckout },
            stub.Calls.Select(call => call.Operation));
    }

    [Fact]
    public void GivenASignedSubscriptionEvent_WhenTheProviderReadsIt_ThenTheEventWithNothingAskedOfPaddleOrLogged()
    {
        // Given (UC-11, main flow): the provider an app registers, which reads with the settings it was given
        using var stub = PaddleStub.Start();
        var provider = stub.Provider();
        var body = PaddleEvents.Subscription(quantity: 4, customData: PaddleEvents.CustomData(Reference));

        // When
        var reading = provider.ReadWebhook(PaddleEvents.Headers(body, s_webhookNow), body, s_webhookNow);

        // Then
        var read = Assert.IsType<WebhookReading.Event>(reading).BillingEvent;
        Assert.Equal((PaddleEvents.EventId, "subscription.updated"), (read.EventId, read.EventType));
        Assert.Equal(PaddleEvents.SubscriptionId, read.Subscription?.Id);
        Assert.Equal("growth", read.Subscription?.PlanCode);
        Assert.Equal(4, read.Subscription?.Quantity);
        Assert.Equal(Reference, read.Subscription?.Reference);
        Assert.Empty(stub.Requests);
        Assert.Empty(stub.Calls);
        Assert.Empty(stub.Logs.Lines);
    }

    [Fact]
    public void GivenWebhooksThatAreNotAuthenticOrNotEvents_WhenTheProviderReadsThem_ThenInvalidOrUnreadableUnlogged()
    {
        // Given (UC-11, AF-01 – AF-03)
        using var stub = PaddleStub.Start();
        var provider = stub.Provider();
        var body = PaddleEvents.Subscription(customData: PaddleEvents.CustomData(Reference));

        // When
        var forged = provider.ReadWebhook(
            PaddleEvents.Headers(body, s_webhookNow, "pdl_ntfset_fake_of_another_destination"), body, s_webhookNow);
        var unsigned = provider.ReadWebhook(new Dictionary<string, string>(), body, s_webhookNow);
        var stale = provider.ReadWebhook(PaddleEvents.Headers(body, s_webhookNow.AddSeconds(-301)), body,
            s_webhookNow);
        var unreadable = provider.ReadWebhook(PaddleEvents.Headers("not json", s_webhookNow), "not json",
            s_webhookNow);

        // Then: the secret, the body and the reference stay out of the logs, which hold nothing at all
        Assert.Same(WebhookReading.Invalid.Instance, forged);
        Assert.Same(WebhookReading.Invalid.Instance, unsigned);
        Assert.Same(WebhookReading.Invalid.Instance, stale);
        Assert.Same(WebhookReading.Unreadable.Instance, unreadable);
        Assert.Empty(stub.Requests);
        Assert.Empty(stub.Logs.Lines);
    }

    [Fact]
    public void GivenTheAppsProofOptions_WhenTheProviderReadsAnEvent_ThenTheReferenceIsVerifiedWithThem()
    {
        // Given (FR-RG-16, FR-WH-15): the options the app registered with are the ones a reference is read by
        var theirs = new ReferenceProofOptions
        {
            Label = "tests/reference-proof/v1",
            ReferenceField = "customerAccountId",
            ProofField = "customerAccountProof"
        };
        using var stub = PaddleStub.Start();
        var provider = stub.Provider(options: new PaddleRegistrationOptions { ReferenceProof = theirs });
        var proven = PaddleEvents.Transaction(customData: PaddleEvents.CustomData(Reference, options: theirs));
        var byDefault = PaddleEvents.Transaction(customData: PaddleEvents.CustomData(Reference));

        // When
        var read = provider.ReadWebhook(PaddleEvents.Headers(proven, s_webhookNow), proven, s_webhookNow);
        var other = provider.ReadWebhook(PaddleEvents.Headers(byDefault, s_webhookNow), byDefault, s_webhookNow);

        // Then
        Assert.Equal(Reference, Assert.IsType<WebhookReading.Event>(read).BillingEvent.Purchase?.Reference);
        Assert.Null(Assert.IsType<WebhookReading.Event>(other).BillingEvent.Purchase?.Reference);
        Assert.NotNull(Assert.IsType<WebhookReading.Event>(other).BillingEvent.Purchase);
    }

    [Theory]
    [InlineData("trialing", "subscription.trialing", SubscriptionStates.Trialing)]
    [InlineData("active", "subscription.activated", SubscriptionStates.Active)]
    [InlineData("past_due", "subscription.past_due", SubscriptionStates.PastDue)]
    [InlineData("paused", "subscription.paused", SubscriptionStates.Paused)]
    [InlineData("canceled", "subscription.canceled", SubscriptionStates.Canceled)]
    [InlineData("kit_status_0001", "subscription.updated", SubscriptionStates.Unknown)]
    public void GivenAKitSubscriptionEvent_WhenTheStubWritesItsBody_ThenTheProviderReadsWhatTheKitSaid(string status,
        string eventType, SubscriptionStates state)
    {
        // Given: the event in the kit's neutral terms, about the plan the settings map
        using var stub = PaddleStub.Start();
        var provider = stub.Provider();
        var sent = new StubSubscriptionEvent("evt_fake_kit_0001", "sub_fake_kit_0001", status, s_webhookNow)
        {
            PlanCode = "starter",
            Cycle = BillingCycles.Yearly
        };

        // When: the status is written exactly as given, one of Paddle's or not
        var body = stub.SubscriptionEventBody(sent);
        var read = Assert.IsType<WebhookReading.Event>(
            provider.ReadWebhook(PaddleEvents.Headers(body, s_webhookNow), body, s_webhookNow)).BillingEvent;

        // Then
        Assert.Equal(("evt_fake_kit_0001", eventType, s_webhookNow), (read.EventId, read.EventType, read.OccurredAt));
        var subscription = Assert.IsType<ProviderSubscription>(read.Subscription);
        Assert.Equal(("sub_fake_kit_0001", state, status),
            (subscription.Id, subscription.State, subscription.RawStatus));
        Assert.Equal("starter", subscription.PlanCode);
        Assert.Equal(BillingCycles.Yearly, subscription.Cycle);
        Assert.Equal(1, subscription.Quantity);
        Assert.False(subscription.CancelsAtPeriodEnd);
        Assert.Null(subscription.Reference);
        Assert.Equal(JsonValueKind.Null, Data(body).GetProperty("custom_data").ValueKind);
        Assert.Empty(stub.Calls);
    }

    [Fact]
    public void GivenAKitEventOfNoMappedPlan_WhenTheStubWritesItsBody_ThenItNamesAPriceThePriceMapDoesNotHold()
    {
        // Given
        using var stub = PaddleStub.Start();
        var provider = stub.Provider();
        var sent = new StubSubscriptionEvent("evt_fake_kit_0001", "sub_fake_kit_0001", "active", s_webhookNow);

        // When
        var body = stub.SubscriptionEventBody(sent);
        var read = Assert.IsType<WebhookReading.Event>(
            provider.ReadWebhook(PaddleEvents.Headers(body, s_webhookNow), body, s_webhookNow)).BillingEvent;

        // Then
        Assert.Equal("active", read.Subscription?.RawStatus);
        Assert.Null(read.Subscription?.PlanCode);
        Assert.Null(read.Subscription?.Cycle);
    }

    [Fact]
    public void GivenAKitEventScheduledToCancel_WhenTheStubWritesItsBody_ThenPaddlesScheduledChangeSaysWhen()
    {
        // Given
        using var stub = PaddleStub.Start();
        var provider = stub.Provider();
        var cancelsAt = s_webhookNow.AddDays(30);
        var sent = new StubSubscriptionEvent("evt_fake_kit_0001", "sub_fake_kit_0001", "active", s_webhookNow)
        {
            PlanCode = "starter",
            Cycle = BillingCycles.Monthly,
            CancelsAt = cancelsAt
        };

        // When
        var body = stub.SubscriptionEventBody(sent);
        var read = Assert.IsType<WebhookReading.Event>(
            provider.ReadWebhook(PaddleEvents.Headers(body, s_webhookNow), body, s_webhookNow)).BillingEvent;

        // Then: as Paddle says it, the subscription stays active and its period ends then
        Assert.Equal("cancel", Data(body).GetProperty("scheduled_change").GetProperty("action").GetString());
        Assert.Equal(SubscriptionStates.Active, read.Subscription?.State);
        Assert.True(read.Subscription?.CancelsAtPeriodEnd);
        Assert.Equal(cancelsAt, read.Subscription?.CancelsAt);
        Assert.Equal(cancelsAt, read.Subscription?.PeriodEndsAt);
    }

    [Fact]
    public void GivenAKitEventWithAReferenceAndAProof_WhenTheStubWritesItsBody_ThenBothAreWrittenUnderTheRegisteredNames()
    {
        // Given: a provider registered with names of the app's own, which the stub goes by too
        var theirs = new ReferenceProofOptions
        {
            Label = "tests/reference-proof/v1",
            ReferenceField = "kit_ref",
            ProofField = "kit_ref_proof"
        };
        using var stub = PaddleStub.Start();
        var provider = stub.Provider(options: new PaddleRegistrationOptions { ReferenceProof = theirs });
        var proof = ReferenceProof.Sign(Reference, PaddleSettings.WebhookSecret, theirs);
        var subscribed = new StubSubscriptionEvent("evt_fake_kit_0001", "sub_fake_kit_0001", "active", s_webhookNow)
        {
            PlanCode = "starter",
            Cycle = BillingCycles.Monthly,
            Reference = Reference,
            Proof = proof
        };
        var bought = new StubPurchaseEvent("evt_fake_kit_0002", "txn_fake_kit_0001", "ebook", s_webhookNow)
        {
            Reference = Reference,
            Proof = proof
        };

        // When
        var subscription = stub.SubscriptionEventBody(subscribed);
        var purchase = stub.PurchaseEventBody(bought);
        var unproven = stub.PurchaseEventBody(bought with { Proof = null });
        var empty = stub.SubscriptionEventBody(subscribed with { Reference = null, Proof = "" });

        // Then: each as given, and no field for the one that is null
        foreach (var body in new[] { subscription, purchase })
        {
            var custom = Data(body).GetProperty("custom_data");
            Assert.Equal(Reference, custom.GetProperty("kit_ref").GetString());
            Assert.Equal(proof, custom.GetProperty("kit_ref_proof").GetString());
            Assert.Equal(2, custom.EnumerateObject().Count());
        }

        Assert.Equal(new[] { "kit_ref" },
            Data(unproven).GetProperty("custom_data").EnumerateObject().Select(field => field.Name));
        Assert.Equal("", Data(empty).GetProperty("custom_data").GetProperty("kit_ref_proof").GetString());
        Assert.Single(Data(empty).GetProperty("custom_data").EnumerateObject());
        Assert.Equal(Reference, Assert.IsType<WebhookReading.Event>(provider.ReadWebhook(
            PaddleEvents.Headers(subscription, s_webhookNow), subscription, s_webhookNow)).BillingEvent.Subscription
            ?.Reference);
        Assert.Equal(Reference, Assert.IsType<WebhookReading.Event>(provider.ReadWebhook(
            PaddleEvents.Headers(purchase, s_webhookNow), purchase, s_webhookNow)).BillingEvent.Purchase?.Reference);
    }

    [Fact]
    public void GivenAKitPurchaseEvent_WhenTheStubWritesItsBody_ThenTheProviderReadsAPurchaseOfOneUnit()
    {
        // Given
        using var stub = PaddleStub.Start();
        var provider = stub.Provider();
        var sent = new StubPurchaseEvent("evt_fake_kit_0001", "txn_fake_kit_0001", "ebook", s_webhookNow);

        // When
        var body = stub.PurchaseEventBody(sent);
        var read = Assert.IsType<WebhookReading.Event>(
            provider.ReadWebhook(PaddleEvents.Headers(body, s_webhookNow), body, s_webhookNow)).BillingEvent;

        // Then: a completed transaction that belongs to no subscription
        Assert.Equal(("evt_fake_kit_0001", "transaction.completed", s_webhookNow),
            (read.EventId, read.EventType, read.OccurredAt));
        Assert.Null(read.Subscription);
        var purchase = Assert.IsType<ProviderPurchase>(read.Purchase);
        Assert.Equal(("txn_fake_kit_0001", "ebook", 1), (purchase.Id, purchase.ProductCode, purchase.Quantity));
        Assert.Equal("USD", purchase.CurrencyCode);
        Assert.True(purchase.Amount > 0);
        Assert.Null(purchase.Reference);
        Assert.Equal(JsonValueKind.Null, Data(body).GetProperty("subscription_id").ValueKind);
        Assert.Equal(JsonValueKind.Null, Data(body).GetProperty("custom_data").ValueKind);
        Assert.Empty(stub.Calls);
    }

    [Fact]
    public void GivenTheStubsMalformedBody_WhenTheProviderReadsItSigned_ThenUnreadable()
    {
        // Given: a body Paddle would never send, which lacks what every event of Paddle's carries
        using var stub = PaddleStub.Start();
        var provider = stub.Provider();

        // When
        var body = stub.MalformedEventBody();
        var reading = provider.ReadWebhook(PaddleEvents.Headers(body, s_webhookNow), body, s_webhookNow);

        // Then
        Assert.Same(WebhookReading.Unreadable.Instance, reading);
        Assert.Empty(stub.Calls);
    }

    [Fact]
    public void GivenAKitEventOfACodeThePriceMapLacks_WhenTheStubWritesItsBody_ThenItSaysWhichCode()
    {
        // Given: a fixture whose settings do not map what the kit's catalog names is a fault of the fixture's
        using var stub = PaddleStub.Start();
        var subscribed = new StubSubscriptionEvent("evt_fake_kit_0001", "sub_fake_kit_0001", "active", s_webhookNow)
        {
            PlanCode = "a-plan-of-no-map",
            Cycle = BillingCycles.Monthly
        };
        var bought = new StubPurchaseEvent("evt_fake_kit_0002", "txn_fake_kit_0001", "a-product-of-no-map",
            s_webhookNow);

        // Then
        Assert.Contains("a-plan-of-no-map",
            Assert.Throws<InvalidOperationException>(() => stub.SubscriptionEventBody(subscribed)).Message);
        Assert.Contains("a-product-of-no-map",
            Assert.Throws<InvalidOperationException>(() => stub.PurchaseEventBody(bought)).Message);
    }

    [Fact]
    public async Task GivenASubscription_WhenTheAppChangesItsPlan_ThenItsItemIsReplacedWithTheNewPriceAtItsQuantity()
    {
        // Given (UC-05, main flow): a subscription to the starter plan, monthly, for three seats
        using var stub = Subscribed(PaddleSettings.StarterMonthly, 3);
        Changes(stub, PaddleSettings.GrowthYearly, 3);

        // When
        var result = await stub.Provider().ChangePlanAsync(SubscriptionId, "growth", BillingCycles.Yearly, PlanKey,
            Token);

        // Then (step 5)
        Assert.Equal((BillingOutcomes.Ok, true, null), (result.Outcome, result.Value, result.ErrorCode));

        // And: the subscription is read, then its items replaced with the new price at the quantity it had, prorated
        // and charged at once, and nothing else (steps 2 to 4, FR-SU-01, FR-SU-02, FR-SU-05)
        Assert.Equal(new[] { $"GET {s_subscriptionPath}", $"PATCH {s_subscriptionPath}" }, Routes(stub));
        Assert.Equal(("", null), (stub.Requests[0].Query, stub.Requests[0].Body));
        Assert.Equal("", stub.Requests[1].Query);
        Assert.Equal(
            "{\"items\":[{\"price_id\":\"pri_fake_growth_yearly\",\"quantity\":3}]," +
            "\"proration_billing_mode\":\"prorated_immediately\"}", stub.Requests[1].Body);
        Assert.StartsWith("application/json", stub.Requests[1].Headers["Content-Type"]);

        // And: each request carries the API key, and neither the app's key, which Paddle takes none of (FR-CL-12,
        // FR-CL-13)
        Assert.All(stub.Requests, request =>
        {
            Assert.Equal($"Bearer {PaddleSettings.ApiKey}", request.Headers["Authorization"]);
            Assert.DoesNotContain(request.Headers.Keys,
                name => name.Contains("idempotency", StringComparison.OrdinalIgnoreCase));
            Assert.DoesNotContain(request.Headers, header => header.Value.Contains(PlanKey, StringComparison.Ordinal));
        });
        Assert.DoesNotContain(PlanKey, stub.Requests[1].Body!);
        Assert.Empty(stub.Logs.Lines);
    }

    [Theory]
    [InlineData("starter", BillingCycles.Monthly, PaddleSettings.StarterMonthly)]
    [InlineData("starter", BillingCycles.Yearly, PaddleSettings.StarterYearly)]
    [InlineData("growth", BillingCycles.Monthly, PaddleSettings.GrowthMonthly)]
    [InlineData("SCALE", BillingCycles.Yearly, PaddleSettings.ScaleYearly)]
    public async Task GivenAPlanAndACycle_WhenThePlanChanges_ThenTheirPriceReplacesTheSubscriptions(string planCode,
        BillingCycles cycle, string priceId)
    {
        // Given (step 2, FR-SU-01): another plan, or the same plan in its other cycle, its code in any case
        using var stub = Subscribed(PaddleSettings.GrowthYearly, 2);
        Changes(stub, priceId, 2);

        // When
        var result = await stub.Provider().ChangePlanAsync(SubscriptionId, planCode, cycle, PlanKey, Token);

        // Then
        Assert.Equal((BillingOutcomes.Ok, true), (result.Outcome, result.Value));
        var item = Assert.Single(Body(stub.Requests[1]).GetProperty("items").EnumerateArray());
        Assert.Equal(priceId, item.GetProperty("price_id").GetString());
        Assert.Equal(2, item.GetProperty("quantity").GetInt32());
    }

    [Theory]
    [InlineData(1)]
    [InlineData(25)]
    public async Task GivenASubscriptionOfAnyQuantity_WhenThePlanChanges_ThenTheQuantityIsKept(int quantity)
    {
        // Given (steps 3 and 4): Paddle replaces the whole item list, so the quantity must be sent again
        using var stub = Subscribed(PaddleSettings.StarterMonthly, quantity);
        Changes(stub, PaddleSettings.ScaleMonthly, quantity);

        // When
        var result = await stub.Provider().ChangePlanAsync(SubscriptionId, "scale", BillingCycles.Monthly, PlanKey,
            Token);

        // Then
        Assert.Equal(BillingOutcomes.Ok, result.Outcome);
        var item = Assert.Single(Body(stub.Requests[1]).GetProperty("items").EnumerateArray());
        Assert.Equal((PaddleSettings.ScaleMonthly, quantity),
            (item.GetProperty("price_id").GetString(), item.GetProperty("quantity").GetInt32()));
    }

    [Fact]
    public async Task GivenASubscriptionOfSeveralItems_WhenThePlanChanges_ThenTheOneItemSentKeepsTheFirstsQuantity()
    {
        // Given: the subscription's item is its first, as in its events (FR-WH-11), and a plan change replaces its
        // items with the new price (FR-SU-02)
        using var stub = PaddleStub.Start();
        stub.Handler.Answer(HttpMethod.Get, s_subscriptionPath, HttpStatusCode.OK, PaddleStub.SubscriptionOf(
            SubscriptionId, "active", PaddleEvents.SubscriptionItem(PaddleSettings.StarterMonthly, 4, null),
            PaddleEvents.SubscriptionItem(PaddleSettings.Ebook, 1, null)));
        Changes(stub, PaddleSettings.GrowthMonthly, 4);

        // When
        var result = await stub.Provider().ChangePlanAsync(SubscriptionId, "growth", BillingCycles.Monthly, PlanKey,
            Token);

        // Then
        Assert.Equal(BillingOutcomes.Ok, result.Outcome);
        var item = Assert.Single(Body(stub.Requests[1]).GetProperty("items").EnumerateArray());
        Assert.Equal((PaddleSettings.GrowthMonthly, 4),
            (item.GetProperty("price_id").GetString(), item.GetProperty("quantity").GetInt32()));
    }

    [Theory]
    [InlineData("team", BillingCycles.Monthly)]
    [InlineData("ebook", BillingCycles.Monthly)]
    [InlineData("", BillingCycles.Yearly)]
    [InlineData(null, BillingCycles.Yearly)]
    [InlineData("starter", (BillingCycles)7)]
    public async Task GivenAPlanThePriceMapLacks_WhenThePlanChanges_ThenItIsRejectedWithoutCallingPaddle(
        string? planCode, BillingCycles cycle)
    {
        // Given (AF-01): a code the map does not hold, a one-off product's, which is no plan, no code at all, and a
        // cycle that is none
        using var stub = Subscribed();

        // When
        var result = await stub.Provider().ChangePlanAsync(SubscriptionId, planCode!, cycle, PlanKey, Token);

        // Then (FR-SU-01)
        Assert.Equal((BillingOutcomes.Rejected, BillingErrorCodes.UnknownPlan), (result.Outcome, result.ErrorCode));
        Assert.False(result.Value);
        Assert.Empty(stub.Requests);
        Assert.Empty(stub.Logs.Lines);
    }

    [Fact]
    public async Task GivenASubscriptionPaddleDoesNotKnow_WhenThePlanChanges_ThenItIsRejectedWithPaddlesCode()
    {
        // Given (AF-02): the read finds no such subscription
        using var stub = PaddleStub.Start();
        stub.Handler.Answer(HttpMethod.Get, s_subscriptionPath, HttpStatusCode.NotFound,
            PaddleStub.Error("not_found"));

        // When
        var result = await ChangeAsync(stub);

        // Then: the read's refusal is the change's (FR-SU-05), and nothing is asked after it
        Assert.Equal((BillingOutcomes.Rejected, "not_found"), (result.Outcome, result.ErrorCode));
        Assert.False(result.Value);
        Assert.Equal($"GET {s_subscriptionPath}", Route(Assert.Single(stub.Requests)));
        Assert.Equal("Paddle refused GET /subscriptions/{id} with 404 not_found",
            Assert.Single(stub.Logs.Lines).Message);
    }

    [Theory]
    [InlineData("canceled", HttpStatusCode.BadRequest, "subscription_update_when_canceled")]
    [InlineData("active", HttpStatusCode.Conflict, "subscription_locked_renewal")]
    [InlineData("past_due", HttpStatusCode.BadRequest, "subscription_update_when_past_due")]
    [InlineData("active", HttpStatusCode.Forbidden, "forbidden")]
    public async Task GivenPaddleRefusesTheChange_WhenThePlanChanges_ThenItIsRejectedWithPaddlesCode(
        string subscriptionStatus, HttpStatusCode status, string code)
    {
        // Given (AF-03): a canceled subscription, or a change within 30 minutes of the next billing. Whether a
        // subscription may be changed is Paddle's to say: the package holds no status against it
        using var stub = Subscribed(status: subscriptionStatus);
        stub.Handler.Answer(HttpMethod.Patch, s_subscriptionPath, status, PaddleStub.Error(code));

        // When
        var result = await ChangeAsync(stub);

        // Then (FR-CL-02)
        Assert.Equal((BillingOutcomes.Rejected, code), (result.Outcome, result.ErrorCode));
        Assert.False(result.Value);
        Assert.Equal(new[] { $"GET {s_subscriptionPath}", $"PATCH {s_subscriptionPath}" }, Routes(stub));
        Assert.Equal($"Paddle refused PATCH /subscriptions/{{id}} with {(int)status} {code}",
            Assert.Single(stub.Logs.Lines).Message);
    }

    [Fact]
    public async Task GivenARefusalWithoutAnErrorCode_WhenThePlanChanges_ThenItIsRejectedWithNoCode()
    {
        // Given: a 4xx that is not Paddle's JSON
        using var stub = Subscribed();
        stub.Handler.Answer(HttpMethod.Patch, s_subscriptionPath, HttpStatusCode.BadRequest, "Bad Request",
            "text/plain");

        // When
        var result = await ChangeAsync(stub);

        // Then (FR-CL-02)
        Assert.Equal((BillingOutcomes.Rejected, null), (result.Outcome, result.ErrorCode));
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, "authentication_malformed")]
    [InlineData(HttpStatusCode.Forbidden, "forbidden")]
    public async Task GivenPaddleRefusesTheApiKey_WhenThePlanChanges_ThenItIsRejectedWithPaddlesCode(
        HttpStatusCode status, string code)
    {
        // Given (AF-04): the read is refused
        using var stub = PaddleStub.Start();
        stub.Handler.Answer(HttpMethod.Get, s_subscriptionPath, status, PaddleStub.Error(code, "authentication"));

        // When
        var result = await ChangeAsync(stub);

        // Then (FR-CL-02, FR-SU-05)
        Assert.Equal((BillingOutcomes.Rejected, code), (result.Outcome, result.ErrorCode));
        Assert.Single(stub.Requests);
    }

    [Fact]
    public async Task GivenTheReadFails_WhenThePlanChanges_ThenItIsUnavailableAndNothingIsChanged()
    {
        // Given (AF-04): a failure, a timeout and an unreachable Paddle, each on the read of a change of its own
        using var failing = PaddleStub.Start();
        failing.Handler.Answer(HttpMethod.Get, s_subscriptionPath, HttpStatusCode.ServiceUnavailable);
        using var timingOut = PaddleStub.Start();
        timingOut.Handler.AnswerTimeout(HttpMethod.Get, s_subscriptionPath);
        using var unreachable = PaddleStub.Start();
        unreachable.Handler.AnswerNetworkFailure(HttpMethod.Get, s_subscriptionPath);

        // When
        var failed = await ChangeAsync(failing);
        var timedOut = await ChangeAsync(timingOut);
        var unreached = await ChangeAsync(unreachable);

        // Then (FR-CL-03 – FR-CL-05, FR-SU-05)
        Assert.Equal((BillingOutcomes.Unavailable, null, false), (failed.Outcome, failed.ErrorCode, failed.Value));
        Assert.Equal(BillingOutcomes.Unavailable, timedOut.Outcome);
        Assert.Equal(BillingOutcomes.Unavailable, unreached.Outcome);
        Assert.Equal("Paddle failed GET /subscriptions/{id} with 503", Assert.Single(failing.Logs.Lines).Message);
        Assert.Equal("Paddle timed out on GET /subscriptions/{id}", Assert.Single(timingOut.Logs.Lines).Message);
        Assert.Equal("Paddle was unreachable on GET /subscriptions/{id}",
            Assert.Single(unreachable.Logs.Lines).Message);
        Assert.All(new[] { failing, timingOut, unreachable },
            stub => Assert.Equal($"GET {s_subscriptionPath}", Route(Assert.Single(stub.Requests))));
    }

    [Fact]
    public async Task GivenTheChangeFails_WhenThePlanChanges_ThenItIsUnavailableAndLoggedByPathTemplate()
    {
        // Given (AF-05): the subscription is read, and the request that changes it fails, times out or cannot be
        // made
        using var failing = Subscribed();
        failing.Handler.Answer(HttpMethod.Patch, s_subscriptionPath, HttpStatusCode.BadGateway);
        using var timingOut = Subscribed();
        timingOut.Handler.AnswerTimeout(HttpMethod.Patch, s_subscriptionPath);
        using var unreachable = Subscribed();
        unreachable.Handler.AnswerNetworkFailure(HttpMethod.Patch, s_subscriptionPath);

        // When
        var failed = await ChangeAsync(failing);
        var timedOut = await ChangeAsync(timingOut);
        var unreached = await ChangeAsync(unreachable);

        // Then: whether Paddle changed it is not known; a repeat reads it and asks for the same change again
        Assert.Equal((BillingOutcomes.Unavailable, null, false), (failed.Outcome, failed.ErrorCode, failed.Value));
        Assert.Equal(BillingOutcomes.Unavailable, timedOut.Outcome);
        Assert.Equal(BillingOutcomes.Unavailable, unreached.Outcome);
        Assert.Equal("Paddle failed PATCH /subscriptions/{id} with 502", Assert.Single(failing.Logs.Lines).Message);
        Assert.Equal("Paddle timed out on PATCH /subscriptions/{id}", Assert.Single(timingOut.Logs.Lines).Message);
        Assert.Equal("Paddle was unreachable on PATCH /subscriptions/{id}",
            Assert.Single(unreachable.Logs.Lines).Message);
    }

    [Theory]
    [InlineData("<html>Maintenance</html>")]
    [InlineData("{\"data\":null}")]
    [InlineData("{\"data\":{\"id\":\"sub_fake_0001\",\"status\":\"active\"}}")]
    [InlineData("{\"data\":{\"id\":\"sub_fake_0001\",\"items\":[]}}")]
    [InlineData("{\"data\":{\"id\":\"sub_fake_0001\",\"items\":[{\"price\":{\"id\":\"pri_fake_starter_monthly\"}}]}}")]
    [InlineData("{\"data\":{\"items\":[{\"price\":{\"id\":\"pri_fake_starter_monthly\"},\"quantity\":0}]}}")]
    [InlineData("{\"data\":{\"id\":\"sub_fake_0001\",\"items\":[{\"quantity\":3}]}}")]
    public async Task GivenASubscriptionWithoutAnItemOfAPriceAndSeats_WhenThePlanChanges_ThenItIsUnavailableUnchanged(
        string answer)
    {
        // Given: a 2xx the read cannot find the subscription's item in: its price and its seats, at least one
        using var stub = PaddleStub.Start();
        stub.Handler.Answer(HttpMethod.Get, s_subscriptionPath, HttpStatusCode.OK, answer);

        // When
        var result = await ChangeAsync(stub);

        // Then: never a change at a quantity that is a guess (FR-CL-06)
        Assert.Equal((BillingOutcomes.Unavailable, null), (result.Outcome, result.ErrorCode));
        Assert.Equal($"GET {s_subscriptionPath}", Route(Assert.Single(stub.Requests)));
        Assert.Equal("Paddle answered GET /subscriptions/{id} with 200, but not what was asked",
            Assert.Single(stub.Logs.Lines).Message);
    }

    [Theory]
    [InlineData("")]
    [InlineData("<html>Maintenance</html>")]
    public async Task GivenAChangeAnsweredWithWhatIsNotJson_WhenThePlanChanges_ThenItIsUnavailable(string answer)
    {
        // Given: a 2xx that is not Paddle's answer
        using var stub = Subscribed();
        stub.Handler.Answer(HttpMethod.Patch, s_subscriptionPath, HttpStatusCode.OK, answer, "text/html");

        // When
        var result = await ChangeAsync(stub);

        // Then (FR-CL-06)
        Assert.Equal((BillingOutcomes.Unavailable, null), (result.Outcome, result.ErrorCode));
        Assert.Equal("Paddle answered PATCH /subscriptions/{id} with 200, but not what was asked",
            Assert.Single(stub.Logs.Lines).Message);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    public async Task GivenNoIdempotencyKey_WhenThePlanChanges_ThenItIsRejectedWithoutCallingPaddle(string? key)
    {
        // Given (AF-06)
        using var stub = Subscribed();

        // When
        var result = await ChangeAsync(stub, key: key!);

        // Then
        Assert.Equal((BillingOutcomes.Rejected, BillingErrorCodes.IdempotencyKeyMissing),
            (result.Outcome, result.ErrorCode));
        Assert.False(result.Value);
        Assert.Empty(stub.Requests);
        Assert.Empty(stub.Logs.Lines);
    }

    [Fact]
    public async Task GivenAnIdempotencyKeyOf256Characters_WhenThePlanChanges_ThenItIsRejectedWithoutCallingPaddle()
    {
        // Given (AF-06): 255 characters pass, 256 do not
        using var stub = Subscribed();
        Changes(stub, PaddleSettings.GrowthYearly, 3);
        var provider = stub.Provider();

        // When
        var tooLong = await provider.ChangePlanAsync(SubscriptionId, "growth", BillingCycles.Yearly,
            new string('k', 256), Token);
        var sentBefore = stub.Requests.Count;
        var longest = await provider.ChangePlanAsync(SubscriptionId, "growth", BillingCycles.Yearly,
            new string('k', 255), Token);

        // Then
        Assert.Equal((BillingOutcomes.Rejected, BillingErrorCodes.IdempotencyKeyTooLong),
            (tooLong.Outcome, tooLong.ErrorCode));
        Assert.Equal(0, sentBefore);
        Assert.Equal((BillingOutcomes.Ok, true), (longest.Outcome, longest.Value));
        Assert.Equal(2, stub.Requests.Count);
    }

    [Fact]
    public async Task GivenAWrongKeyAndAPlanThePriceMapLacks_WhenThePlanChanges_ThenTheKeyIsAnsweredFirst()
    {
        // Given (FR-CL-13): the key is checked before anything else
        using var stub = PaddleStub.Start();

        // When
        var result = await stub.Provider().ChangePlanAsync("..", "team", BillingCycles.Monthly, "", Token);

        // Then
        Assert.Equal((BillingOutcomes.Rejected, BillingErrorCodes.IdempotencyKeyMissing),
            (result.Outcome, result.ErrorCode));
        Assert.Empty(stub.Requests);
    }

    [Theory]
    [InlineData("")]
    [InlineData(".")]
    [InlineData("..")]
    public async Task GivenAnIdThatNamesNoSubscription_WhenThePlanChanges_ThenItIsRejectedWithoutCallingPaddle(
        string id)
    {
        // Given: an id that, as the last segment of the address, would name not one subscription but every
        // subscription ("" and ".") or the API's root (".."): no request that changes something is sent there
        using var stub = PaddleStub.Start();

        // When
        var result = await ChangeAsync(stub, id: id);

        // Then: refused as no subscription's id, with no code, since none is Paddle's and the core has none for an id
        Assert.Equal((BillingOutcomes.Rejected, null), (result.Outcome, result.ErrorCode));
        Assert.False(result.Value);
        Assert.Empty(stub.Requests);
        Assert.Empty(stub.Logs.Lines);
    }

    [Fact]
    public async Task GivenAnUnmappedPlanAndAnIdThatNamesNoSubscription_WhenThePlanChanges_ThenThePlanIsAnsweredFirst()
    {
        // Given: the plan is resolved (step 2) before the subscription is read (step 3), and the id is checked just
        // before that read
        using var stub = PaddleStub.Start();

        // When
        var result = await ChangeAsync(stub, "team", id: "..");

        // Then: the refusal with a code of the library's
        Assert.Equal((BillingOutcomes.Rejected, BillingErrorCodes.UnknownPlan), (result.Outcome, result.ErrorCode));
        Assert.Empty(stub.Requests);
    }

    [Theory]
    [InlineData("...")]
    [InlineData(".sub")]
    [InlineData("%2E%2E")]
    [InlineData(" ")]
    public async Task GivenAnIdThatOnlyLooksLikeADotSegment_WhenThePlanChanges_ThenPaddleIsAsked(string id)
    {
        // Given: an id that stays one segment of the address is Paddle's to know or not
        var path = PaddleStub.SubscriptionPath(id);
        using var stub = PaddleStub.Start();
        stub.Handler.Answer(HttpMethod.Get, path, HttpStatusCode.NotFound, PaddleStub.Error("not_found"));

        // When
        var result = await ChangeAsync(stub, id: id);

        // Then
        Assert.Equal((BillingOutcomes.Rejected, "not_found"), (result.Outcome, result.ErrorCode));
        Assert.Equal($"GET {path}", Route(Assert.Single(stub.Requests)));
    }

    [Fact]
    public async Task GivenAnIdWithCharactersOfAnAddress_WhenThePlanChanges_ThenTheyAreEscapedInBothRequests()
    {
        // Given: an id names one subscription, whatever it holds
        const string id = "sub fake/0001?status=active#x";
        const string escaped = "/subscriptions/sub%20fake%2F0001%3Fstatus%3Dactive%23x";
        using var stub = PaddleStub.Start();
        stub.Handler.Answer(HttpMethod.Get, escaped, HttpStatusCode.OK,
            PaddleStub.Subscription(id, PaddleSettings.StarterMonthly, 3));
        stub.Handler.Answer(HttpMethod.Patch, escaped, HttpStatusCode.OK,
            PaddleStub.Subscription(id, PaddleSettings.GrowthYearly, 3));

        // When
        var result = await ChangeAsync(stub, id: id);

        // Then
        Assert.Equal((BillingOutcomes.Ok, true), (result.Outcome, result.Value));
        Assert.Equal(new[] { $"GET {escaped}", $"PATCH {escaped}" }, Routes(stub));
        Assert.All(stub.Requests, request => Assert.Equal("", request.Query));
    }

    [Fact]
    public async Task GivenTheSameKeyAfterATimeout_WhenThePlanChangesAgain_ThenTheSameChangeIsAskedAgain()
    {
        // Given (BR-26): Paddle takes no idempotency key; the first change reached Paddle and its answer was lost,
        // so the repeat reads the subscription already on the new price
        using var stub = Subscribed(PaddleSettings.StarterMonthly, 3);
        stub.Handler.AnswerTimeout(HttpMethod.Patch, s_subscriptionPath);
        stub.Handler.Answer(HttpMethod.Get, s_subscriptionPath, HttpStatusCode.OK,
            PaddleStub.Subscription(SubscriptionId, PaddleSettings.GrowthYearly, 3));
        Changes(stub, PaddleSettings.GrowthYearly, 3);
        var provider = stub.Provider();

        // When
        var first = await provider.ChangePlanAsync(SubscriptionId, "growth", BillingCycles.Yearly, PlanKey, Token);
        var second = await provider.ChangePlanAsync(SubscriptionId, "growth", BillingCycles.Yearly, PlanKey, Token);

        // Then: the repeat asks for the items the subscription already has, which changes nothing again
        Assert.Equal(BillingOutcomes.Unavailable, first.Outcome);
        Assert.Equal((BillingOutcomes.Ok, true), (second.Outcome, second.Value));
        Assert.Equal(
            new[]
            {
                $"GET {s_subscriptionPath}", $"PATCH {s_subscriptionPath}", $"GET {s_subscriptionPath}",
                $"PATCH {s_subscriptionPath}"
            }, Routes(stub));
        Assert.Equal(stub.Requests[1].Body, stub.Requests[3].Body);
    }

    [Fact]
    public async Task GivenNoSubscriptionId_WhenThePlanChanges_ThenTheArgumentIsRefused()
    {
        // Given
        using var stub = PaddleStub.Start();

        // Then: a programming error, not an answer of Paddle's
        await Assert.ThrowsAsync<ArgumentNullException>(() =>
            stub.Provider().ChangePlanAsync(null!, "growth", BillingCycles.Yearly, PlanKey, Token));
        Assert.Empty(stub.Requests);
    }

    [Fact]
    public async Task GivenTheCallersTokenIsCanceled_WhenThePlanChanges_ThenTheCancellationIsTheCallers()
    {
        // Given: the one way a call throws
        using var stub = Subscribed();
        using var canceled = new CancellationTokenSource();
        await canceled.CancelAsync();

        // Then
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            stub.Provider().ChangePlanAsync(SubscriptionId, "growth", BillingCycles.Yearly, PlanKey, canceled.Token));
    }

    [Fact]
    public async Task GivenAnOkAnswerTheKitQueuesForAPlanChange_WhenAnyPlanChanges_ThenTheStubAnswersBothRequests()
    {
        // Given: the stub as the conformance kit programs it: the next plan change is accepted, whatever
        // subscription it names
        using var stub = PaddleStub.Start();
        var provider = stub.Provider();
        stub.Answer(ProviderOperations.ChangePlan, StubAnswer.Ok());

        // When
        var result = await provider.ChangePlanAsync("sub_fake_kit_0001", "growth", BillingCycles.Yearly, PlanKey,
            Token);

        // Then: the read reports a subscription of the stub's own, and the stub lets its items be replaced
        Assert.Equal((BillingOutcomes.Ok, true), (result.Outcome, result.Value));
        Assert.Equal(new[] { "GET /subscriptions/sub_fake_kit_0001", "PATCH /subscriptions/sub_fake_kit_0001" },
            Routes(stub));
        var item = Assert.Single(Body(stub.Requests[1]).GetProperty("items").EnumerateArray());
        Assert.Equal((PaddleSettings.GrowthYearly, PaddleStub.SubscriptionQuantity),
            (item.GetProperty("price_id").GetString(), item.GetProperty("quantity").GetInt32()));

        // And: both requests are calls of the plan change, neither with a key, and the answer is used up
        Assert.Equal(2, stub.Calls.Count);
        Assert.All(stub.Calls, call => Assert.Equal(new StubCall(ProviderOperations.ChangePlan), call));
        Assert.Empty(stub.Handler.UnmatchedRequests);

        var again = await provider.ChangePlanAsync("sub_fake_kit_0001", "growth", BillingCycles.Yearly, PlanKey,
            Token);

        Assert.Equal(BillingOutcomes.Unavailable, again.Outcome);
        Assert.Single(stub.Handler.UnmatchedRequests);
    }

    [Fact]
    public async Task GivenTwoOkAnswersTheKitQueues_WhenTwoPlansChange_ThenEachChangeUsesOneUp()
    {
        // Given
        using var stub = PaddleStub.Start();
        var provider = stub.Provider();
        stub.Answer(ProviderOperations.ChangePlan, StubAnswer.Ok());
        stub.Answer(ProviderOperations.ChangePlan, StubAnswer.Ok());

        // When
        var first = await provider.ChangePlanAsync("sub_fake_kit_0001", "growth", BillingCycles.Yearly, PlanKey,
            Token);
        var second = await provider.ChangePlanAsync("sub_fake_kit_0002", "scale", BillingCycles.Monthly,
            "plan-key-2", Token);

        // Then: the answer serves the read and is used up by the request that changes
        Assert.Equal((BillingOutcomes.Ok, BillingOutcomes.Ok), (first.Outcome, second.Outcome));
        Assert.Equal(
            new[]
            {
                "GET /subscriptions/sub_fake_kit_0001", "PATCH /subscriptions/sub_fake_kit_0001",
                "GET /subscriptions/sub_fake_kit_0002", "PATCH /subscriptions/sub_fake_kit_0002"
            }, Routes(stub));
        Assert.Equal(Enumerable.Repeat(ProviderOperations.ChangePlan, 4), stub.Calls.Select(call => call.Operation));
        Assert.Empty(stub.Handler.UnmatchedRequests);
    }

    [Fact]
    public async Task GivenEachFailureTheKitQueues_WhenAPlanChanges_ThenItsFirstRequestFailsInPaddlesForm()
    {
        // Given: the kit's neutral answers, each used up by the read a plan change starts with
        using var stub = PaddleStub.Start();
        var provider = stub.Provider();
        StubAnswer[] answers =
        [
            StubAnswer.ClientError("kit_refused"), StubAnswer.ServerError(), StubAnswer.Timeout(),
            StubAnswer.NetworkFailure(), StubAnswer.NotWhatWasAsked()
        ];
        var results = new List<BillingResult<bool>>();

        // When
        foreach (var answer in answers)
        {
            stub.Answer(ProviderOperations.ChangePlan, answer);
            results.Add(await provider.ChangePlanAsync($"sub_fake_kit_{results.Count:D4}", "growth",
                BillingCycles.Yearly, PlanKey, Token));
        }

        // Then
        Assert.Equal((BillingOutcomes.Rejected, "kit_refused"), (results[0].Outcome, results[0].ErrorCode));
        Assert.All(results.Skip(1), result => Assert.Equal(BillingOutcomes.Unavailable, result.Outcome));
        Assert.Equal(Enumerable.Repeat(ProviderOperations.ChangePlan, 5), stub.Calls.Select(call => call.Operation));
        Assert.All(stub.Requests, request => Assert.Equal(HttpMethod.Get, request.Method));
        Assert.Empty(stub.Handler.UnmatchedRequests);
    }

    [Fact]
    public async Task GivenAnAnswerQueuedForAPlanChangeAndOneForACheckoutsCancel_WhenEachIsCalled_ThenEachGetsItsOwn()
    {
        // Given: a subscription's requests and a transaction's are told apart by their paths
        using var stub = PaddleStub.Start();
        var provider = stub.Provider();
        stub.Answer(ProviderOperations.ChangePlan, StubAnswer.ClientError("kit_refused_change"));
        stub.Answer(ProviderOperations.CancelCheckout, StubAnswer.Status("paid"));

        // When
        var canceled = await provider.CancelCheckoutAsync("txn_fake_kit_0001", CancelKey, Token);
        var changed = await provider.ChangePlanAsync("sub_fake_kit_0001", "growth", BillingCycles.Yearly, PlanKey,
            Token);

        // Then
        Assert.Equal((BillingOutcomes.Ok, CheckoutCancellationStates.AlreadyPaid),
            (canceled.Outcome, canceled.Value!.State));
        Assert.Equal((BillingOutcomes.Rejected, "kit_refused_change"), (changed.Outcome, changed.ErrorCode));
        Assert.Equal(new[] { ProviderOperations.CancelCheckout, ProviderOperations.ChangePlan },
            stub.Calls.Select(call => call.Operation));
        Assert.Empty(stub.Handler.UnmatchedRequests);
    }

    [Fact]
    public async Task GivenNoAnswerQueued_WhenAPlanChangesOverTheHandlersOwnAnswers_ThenItsCallsAreRecorded()
    {
        // Given: a test that programs Paddle's answers itself, as the package's own tests do
        using var stub = Subscribed();
        Changes(stub, PaddleSettings.GrowthYearly, 3);

        // When
        await ChangeAsync(stub);

        // Then: the read of a subscription and the request that replaces its items are recorded as a plan change's
        // while no answer of the kit's waits for a quantity change, which makes the same two requests
        Assert.Equal(new[] { ProviderOperations.ChangePlan, ProviderOperations.ChangePlan },
            stub.Calls.Select(call => call.Operation));
        Assert.All(stub.Calls, call => Assert.Equal(new StubCall(ProviderOperations.ChangePlan), call));
    }

    [Fact]
    public async Task GivenASubscription_WhenTheAppChangesItsQuantity_ThenItsItemIsReplacedWithItsPriceAtThatQuantity()
    {
        // Given (UC-06, main flow): a subscription to the starter plan, monthly, for three seats
        using var stub = Subscribed(PaddleSettings.StarterMonthly, 3);
        Changes(stub, PaddleSettings.StarterMonthly, 5);

        // When
        var result = await stub.Provider().ChangeQuantityAsync(SubscriptionId, 5, QuantityKey, Token);

        // Then (step 5)
        Assert.Equal((BillingOutcomes.Ok, true, null), (result.Outcome, result.Value, result.ErrorCode));

        // And: the subscription is read, then its items replaced with the price it had at the new quantity, prorated
        // and charged at once, and nothing else (steps 3 and 4, FR-SU-04, FR-SU-05)
        Assert.Equal(new[] { $"GET {s_subscriptionPath}", $"PATCH {s_subscriptionPath}" }, Routes(stub));
        Assert.Equal(("", null), (stub.Requests[0].Query, stub.Requests[0].Body));
        Assert.Equal("", stub.Requests[1].Query);
        Assert.Equal(
            "{\"items\":[{\"price_id\":\"pri_fake_starter_monthly\",\"quantity\":5}]," +
            "\"proration_billing_mode\":\"prorated_immediately\"}", stub.Requests[1].Body);
        Assert.StartsWith("application/json", stub.Requests[1].Headers["Content-Type"]);

        // And: each request carries the API key, and neither the app's key, which Paddle takes none of (FR-CL-12,
        // FR-CL-13)
        Assert.All(stub.Requests, request =>
        {
            Assert.Equal($"Bearer {PaddleSettings.ApiKey}", request.Headers["Authorization"]);
            Assert.DoesNotContain(request.Headers.Keys,
                name => name.Contains("idempotency", StringComparison.OrdinalIgnoreCase));
            Assert.DoesNotContain(request.Headers,
                header => header.Value.Contains(QuantityKey, StringComparison.Ordinal));
        });
        Assert.DoesNotContain(QuantityKey, stub.Requests[1].Body!);
        Assert.Empty(stub.Logs.Lines);
    }

    [Theory]
    [InlineData(3, 1)]
    [InlineData(3, 4)]
    [InlineData(1, 2)]
    [InlineData(40, 2500)]
    [InlineData(1, int.MaxValue)]
    public async Task GivenAQuantityOfAtLeastOne_WhenTheQuantityChanges_ThenItIsSentWhateverTheSubscriptionHad(
        int had, int asked)
    {
        // Given (steps 2 and 4): fewer seats or more; whether the price allows that many is Paddle's to say (AF-02)
        using var stub = Subscribed(PaddleSettings.GrowthYearly, had);
        Changes(stub, PaddleSettings.GrowthYearly, asked);

        // When
        var result = await ChangeQuantityAsync(stub, asked);

        // Then
        Assert.Equal((BillingOutcomes.Ok, true), (result.Outcome, result.Value));
        Assert.Equal((PaddleSettings.GrowthYearly, asked), ItemSent(stub.Requests[1]));
    }

    [Theory]
    [InlineData(PaddleSettings.StarterYearly)]
    [InlineData(PaddleSettings.ScaleMonthly)]
    [InlineData(PaddleEvents.UnmappedPriceId)]
    public async Task GivenASubscriptionOfAnyPrice_WhenTheQuantityChanges_ThenThePriceIsKeptAsPaddleReportedIt(
        string priceId)
    {
        // Given (step 3, FR-SU-05): Paddle replaces the whole item list, so the price must be sent again. It is the
        // one Paddle reports, never one resolved from the price map: a price the map does not hold is kept too
        using var stub = Subscribed(priceId, 2);
        Changes(stub, priceId, 6);

        // When
        var result = await ChangeQuantityAsync(stub, 6);

        // Then
        Assert.Equal((BillingOutcomes.Ok, true), (result.Outcome, result.Value));
        Assert.Equal((priceId, 6), ItemSent(stub.Requests[1]));
    }

    [Fact]
    public async Task GivenTheQuantityTheSubscriptionAlreadyHas_WhenTheQuantityChanges_ThenPaddleIsStillAsked()
    {
        // Given: the documents except no quantity from step 4, and what Paddle answers the same items is Paddle's
        using var stub = Subscribed(PaddleSettings.StarterMonthly, 3);
        Changes(stub, PaddleSettings.StarterMonthly, 3);

        // When
        var result = await ChangeQuantityAsync(stub, 3);

        // Then
        Assert.Equal((BillingOutcomes.Ok, true), (result.Outcome, result.Value));
        Assert.Equal(new[] { $"GET {s_subscriptionPath}", $"PATCH {s_subscriptionPath}" }, Routes(stub));
        Assert.Equal((PaddleSettings.StarterMonthly, 3), ItemSent(stub.Requests[1]));
    }

    [Fact]
    public async Task GivenASubscriptionOfSeveralItems_WhenTheQuantityChanges_ThenTheOneItemSentIsTheFirstsPrice()
    {
        // Given: the subscription's item is its first, as in its events (FR-WH-11) and in a plan change (FR-SU-02):
        // the items are replaced with its price at the new quantity (FR-SU-04)
        using var stub = PaddleStub.Start();
        stub.Handler.Answer(HttpMethod.Get, s_subscriptionPath, HttpStatusCode.OK, PaddleStub.SubscriptionOf(
            SubscriptionId, "active", PaddleEvents.SubscriptionItem(PaddleSettings.StarterMonthly, 4, null),
            PaddleEvents.SubscriptionItem(PaddleSettings.Ebook, 1, null)));
        Changes(stub, PaddleSettings.StarterMonthly, 9);

        // When
        var result = await ChangeQuantityAsync(stub, 9);

        // Then
        Assert.Equal(BillingOutcomes.Ok, result.Outcome);
        Assert.Equal((PaddleSettings.StarterMonthly, 9), ItemSent(stub.Requests[1]));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(int.MinValue)]
    public async Task GivenAQuantityBelowOne_WhenTheQuantityChanges_ThenItIsRejectedWithoutCallingPaddle(int quantity)
    {
        // Given (AF-01)
        using var stub = Subscribed();

        // When
        var result = await ChangeQuantityAsync(stub, quantity);

        // Then (FR-SU-03)
        Assert.Equal((BillingOutcomes.Rejected, BillingErrorCodes.QuantityInvalid),
            (result.Outcome, result.ErrorCode));
        Assert.False(result.Value);
        Assert.Empty(stub.Requests);
        Assert.Empty(stub.Logs.Lines);
    }

    [Theory]
    [InlineData("active", HttpStatusCode.BadRequest, "subscription_quantity_not_valid")]
    [InlineData("canceled", HttpStatusCode.BadRequest, "subscription_update_when_canceled")]
    [InlineData("active", HttpStatusCode.Conflict, "subscription_locked_renewal")]
    [InlineData("past_due", HttpStatusCode.BadRequest, "subscription_update_when_past_due")]
    [InlineData("active", HttpStatusCode.TooManyRequests, "too_many_requests")]
    public async Task GivenPaddleRefusesTheChange_WhenTheQuantityChanges_ThenItIsRejectedWithPaddlesCode(
        string subscriptionStatus, HttpStatusCode status, string code)
    {
        // Given (AF-02): a quantity outside the range the price allows, which only Paddle knows; and Paddle's other
        // refusals of a change. Whether a subscription may be changed is Paddle's to say: no status is held against it
        using var stub = Subscribed(status: subscriptionStatus);
        stub.Handler.Answer(HttpMethod.Patch, s_subscriptionPath, status, PaddleStub.Error(code));

        // When
        var result = await ChangeQuantityAsync(stub);

        // Then (FR-CL-02)
        Assert.Equal((BillingOutcomes.Rejected, code), (result.Outcome, result.ErrorCode));
        Assert.False(result.Value);
        Assert.Equal(new[] { $"GET {s_subscriptionPath}", $"PATCH {s_subscriptionPath}" }, Routes(stub));
        Assert.Equal($"Paddle refused PATCH /subscriptions/{{id}} with {(int)status} {code}",
            Assert.Single(stub.Logs.Lines).Message);
    }

    [Fact]
    public async Task GivenARefusalWithoutAnErrorCode_WhenTheQuantityChanges_ThenItIsRejectedWithNoCode()
    {
        // Given: a 4xx that is not Paddle's JSON
        using var stub = Subscribed();
        stub.Handler.Answer(HttpMethod.Patch, s_subscriptionPath, HttpStatusCode.BadRequest, "Bad Request",
            "text/plain");

        // When
        var result = await ChangeQuantityAsync(stub);

        // Then (FR-CL-02)
        Assert.Equal((BillingOutcomes.Rejected, null), (result.Outcome, result.ErrorCode));
    }

    [Fact]
    public async Task GivenASubscriptionPaddleDoesNotKnow_WhenTheQuantityChanges_ThenItIsRejectedWithPaddlesCode()
    {
        // Given (AF-03): the read finds no such subscription
        using var stub = PaddleStub.Start();
        stub.Handler.Answer(HttpMethod.Get, s_subscriptionPath, HttpStatusCode.NotFound,
            PaddleStub.Error("not_found"));

        // When
        var result = await ChangeQuantityAsync(stub);

        // Then: the read's refusal is the change's (FR-SU-05), and nothing is asked after it
        Assert.Equal((BillingOutcomes.Rejected, "not_found"), (result.Outcome, result.ErrorCode));
        Assert.False(result.Value);
        Assert.Equal($"GET {s_subscriptionPath}", Route(Assert.Single(stub.Requests)));
        Assert.Equal("Paddle refused GET /subscriptions/{id} with 404 not_found",
            Assert.Single(stub.Logs.Lines).Message);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, "authentication_malformed")]
    [InlineData(HttpStatusCode.Forbidden, "forbidden")]
    public async Task GivenPaddleRefusesTheApiKey_WhenTheQuantityChanges_ThenItIsRejectedWithPaddlesCode(
        HttpStatusCode status, string code)
    {
        // Given (AF-04): the read is refused
        using var stub = PaddleStub.Start();
        stub.Handler.Answer(HttpMethod.Get, s_subscriptionPath, status, PaddleStub.Error(code, "authentication"));

        // When
        var result = await ChangeQuantityAsync(stub);

        // Then (FR-CL-02, FR-SU-05)
        Assert.Equal((BillingOutcomes.Rejected, code), (result.Outcome, result.ErrorCode));
        Assert.Single(stub.Requests);
    }

    [Fact]
    public async Task GivenTheReadFails_WhenTheQuantityChanges_ThenItIsUnavailableAndNothingIsChanged()
    {
        // Given (AF-04): a failure, a timeout and an unreachable Paddle, each on the read of a change of its own
        using var failing = PaddleStub.Start();
        failing.Handler.Answer(HttpMethod.Get, s_subscriptionPath, HttpStatusCode.ServiceUnavailable);
        using var timingOut = PaddleStub.Start();
        timingOut.Handler.AnswerTimeout(HttpMethod.Get, s_subscriptionPath);
        using var unreachable = PaddleStub.Start();
        unreachable.Handler.AnswerNetworkFailure(HttpMethod.Get, s_subscriptionPath);

        // When
        var failed = await ChangeQuantityAsync(failing);
        var timedOut = await ChangeQuantityAsync(timingOut);
        var unreached = await ChangeQuantityAsync(unreachable);

        // Then (FR-CL-03 – FR-CL-05, FR-SU-05)
        Assert.Equal((BillingOutcomes.Unavailable, null, false), (failed.Outcome, failed.ErrorCode, failed.Value));
        Assert.Equal(BillingOutcomes.Unavailable, timedOut.Outcome);
        Assert.Equal(BillingOutcomes.Unavailable, unreached.Outcome);
        Assert.Equal("Paddle failed GET /subscriptions/{id} with 503", Assert.Single(failing.Logs.Lines).Message);
        Assert.Equal("Paddle timed out on GET /subscriptions/{id}", Assert.Single(timingOut.Logs.Lines).Message);
        Assert.Equal("Paddle was unreachable on GET /subscriptions/{id}",
            Assert.Single(unreachable.Logs.Lines).Message);
        Assert.All(new[] { failing, timingOut, unreachable },
            stub => Assert.Equal($"GET {s_subscriptionPath}", Route(Assert.Single(stub.Requests))));
    }

    [Theory]
    [InlineData("<html>Maintenance</html>")]
    [InlineData("{\"data\":null}")]
    [InlineData("{\"data\":{\"id\":\"sub_fake_0001\",\"status\":\"active\"}}")]
    [InlineData("{\"data\":{\"id\":\"sub_fake_0001\",\"items\":[]}}")]
    [InlineData("{\"data\":{\"id\":\"sub_fake_0001\",\"items\":[{\"quantity\":3}]}}")]
    [InlineData("{\"data\":{\"id\":\"sub_fake_0001\",\"items\":[{\"price\":{\"id\":\"\"},\"quantity\":3}]}}")]
    [InlineData("{\"data\":{\"id\":\"sub_fake_0001\",\"items\":[{\"price\":{\"id\":\"pri_fake_starter_monthly\"}}]}}")]
    public async Task GivenASubscriptionWithoutAnItemOfAPriceAndSeats_WhenTheQuantityChanges_ThenItIsUnavailable(
        string answer)
    {
        // Given (AF-04): a 2xx the read cannot find the subscription's item in. The read is the one a plan change
        // makes, so an item without its seats is as unreadable here, though only its price is sent again
        using var stub = PaddleStub.Start();
        stub.Handler.Answer(HttpMethod.Get, s_subscriptionPath, HttpStatusCode.OK, answer);

        // When
        var result = await ChangeQuantityAsync(stub);

        // Then: never a change at a price that is a guess (FR-CL-06)
        Assert.Equal((BillingOutcomes.Unavailable, null), (result.Outcome, result.ErrorCode));
        Assert.Equal($"GET {s_subscriptionPath}", Route(Assert.Single(stub.Requests)));
        Assert.Equal("Paddle answered GET /subscriptions/{id} with 200, but not what was asked",
            Assert.Single(stub.Logs.Lines).Message);
    }

    [Fact]
    public async Task GivenTheChangeFails_WhenTheQuantityChanges_ThenItIsUnavailableAndLoggedByPathTemplate()
    {
        // Given (AF-05): the subscription is read, and the request that changes it fails, times out or cannot be
        // made
        using var failing = Subscribed();
        failing.Handler.Answer(HttpMethod.Patch, s_subscriptionPath, HttpStatusCode.BadGateway);
        using var timingOut = Subscribed();
        timingOut.Handler.AnswerTimeout(HttpMethod.Patch, s_subscriptionPath);
        using var unreachable = Subscribed();
        unreachable.Handler.AnswerNetworkFailure(HttpMethod.Patch, s_subscriptionPath);

        // When
        var failed = await ChangeQuantityAsync(failing);
        var timedOut = await ChangeQuantityAsync(timingOut);
        var unreached = await ChangeQuantityAsync(unreachable);

        // Then: whether Paddle changed it is not known; a repeat reads it and asks for the same quantity again
        Assert.Equal((BillingOutcomes.Unavailable, null, false), (failed.Outcome, failed.ErrorCode, failed.Value));
        Assert.Equal(BillingOutcomes.Unavailable, timedOut.Outcome);
        Assert.Equal(BillingOutcomes.Unavailable, unreached.Outcome);
        Assert.Equal("Paddle failed PATCH /subscriptions/{id} with 502", Assert.Single(failing.Logs.Lines).Message);
        Assert.Equal("Paddle timed out on PATCH /subscriptions/{id}", Assert.Single(timingOut.Logs.Lines).Message);
        Assert.Equal("Paddle was unreachable on PATCH /subscriptions/{id}",
            Assert.Single(unreachable.Logs.Lines).Message);
    }

    [Theory]
    [InlineData("")]
    [InlineData("<html>Maintenance</html>")]
    public async Task GivenAChangeAnsweredWithWhatIsNotJson_WhenTheQuantityChanges_ThenItIsUnavailable(string answer)
    {
        // Given: a 2xx that is not Paddle's answer
        using var stub = Subscribed();
        stub.Handler.Answer(HttpMethod.Patch, s_subscriptionPath, HttpStatusCode.OK, answer, "text/html");

        // When
        var result = await ChangeQuantityAsync(stub);

        // Then (FR-CL-06)
        Assert.Equal((BillingOutcomes.Unavailable, null), (result.Outcome, result.ErrorCode));
        Assert.Equal("Paddle answered PATCH /subscriptions/{id} with 200, but not what was asked",
            Assert.Single(stub.Logs.Lines).Message);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    public async Task GivenNoIdempotencyKey_WhenTheQuantityChanges_ThenItIsRejectedWithoutCallingPaddle(string? key)
    {
        // Given (AF-06)
        using var stub = Subscribed();

        // When
        var result = await ChangeQuantityAsync(stub, key: key!);

        // Then
        Assert.Equal((BillingOutcomes.Rejected, BillingErrorCodes.IdempotencyKeyMissing),
            (result.Outcome, result.ErrorCode));
        Assert.False(result.Value);
        Assert.Empty(stub.Requests);
        Assert.Empty(stub.Logs.Lines);
    }

    [Fact]
    public async Task GivenAnIdempotencyKeyOf256Characters_WhenTheQuantityChanges_ThenItIsRejectedWithoutCallingPaddle()
    {
        // Given (AF-06): 255 characters pass, 256 do not
        using var stub = Subscribed();
        Changes(stub, PaddleSettings.StarterMonthly, 5);
        var provider = stub.Provider();

        // When
        var tooLong = await provider.ChangeQuantityAsync(SubscriptionId, 5, new string('k', 256), Token);
        var sentBefore = stub.Requests.Count;
        var longest = await provider.ChangeQuantityAsync(SubscriptionId, 5, new string('k', 255), Token);

        // Then
        Assert.Equal((BillingOutcomes.Rejected, BillingErrorCodes.IdempotencyKeyTooLong),
            (tooLong.Outcome, tooLong.ErrorCode));
        Assert.Equal(0, sentBefore);
        Assert.Equal((BillingOutcomes.Ok, true), (longest.Outcome, longest.Value));
        Assert.Equal(2, stub.Requests.Count);
    }

    [Fact]
    public async Task GivenAWrongKeyAndAQuantityBelowOne_WhenTheQuantityChanges_ThenTheKeyIsAnsweredFirst()
    {
        // Given (FR-CL-13): the key is checked before anything else
        using var stub = PaddleStub.Start();

        // When
        var result = await stub.Provider().ChangeQuantityAsync("..", 0, "", Token);

        // Then
        Assert.Equal((BillingOutcomes.Rejected, BillingErrorCodes.IdempotencyKeyMissing),
            (result.Outcome, result.ErrorCode));
        Assert.Empty(stub.Requests);
    }

    [Theory]
    [InlineData("")]
    [InlineData(".")]
    [InlineData("..")]
    public async Task GivenAnIdThatNamesNoSubscription_WhenTheQuantityChanges_ThenItIsRejectedWithoutCallingPaddle(
        string id)
    {
        // Given: an id that, as the last segment of the address, would name not one subscription but every
        // subscription ("" and ".") or the API's root (".."): no request that changes something is sent there
        using var stub = PaddleStub.Start();

        // When
        var result = await ChangeQuantityAsync(stub, id: id);

        // Then: refused as no subscription's id, with no code, since none is Paddle's and the core has none for an id
        Assert.Equal((BillingOutcomes.Rejected, null), (result.Outcome, result.ErrorCode));
        Assert.False(result.Value);
        Assert.Empty(stub.Requests);
        Assert.Empty(stub.Logs.Lines);
    }

    [Fact]
    public async Task GivenAQuantityBelowOneAndAnIdOfNoSubscription_WhenItChanges_ThenTheQuantityIsAnsweredFirst()
    {
        // Given: the quantity is checked (step 2) before the subscription is read (step 3), and the id is checked just
        // before that read
        using var stub = PaddleStub.Start();

        // When
        var result = await ChangeQuantityAsync(stub, 0, "..");

        // Then: the refusal with a code of the library's
        Assert.Equal((BillingOutcomes.Rejected, BillingErrorCodes.QuantityInvalid),
            (result.Outcome, result.ErrorCode));
        Assert.Empty(stub.Requests);
    }

    [Theory]
    [InlineData("...")]
    [InlineData(".sub")]
    [InlineData("%2E%2E")]
    [InlineData(" ")]
    public async Task GivenAnIdThatOnlyLooksLikeADotSegment_WhenTheQuantityChanges_ThenPaddleIsAsked(string id)
    {
        // Given: an id that stays one segment of the address is Paddle's to know or not
        var path = PaddleStub.SubscriptionPath(id);
        using var stub = PaddleStub.Start();
        stub.Handler.Answer(HttpMethod.Get, path, HttpStatusCode.NotFound, PaddleStub.Error("not_found"));

        // When
        var result = await ChangeQuantityAsync(stub, id: id);

        // Then
        Assert.Equal((BillingOutcomes.Rejected, "not_found"), (result.Outcome, result.ErrorCode));
        Assert.Equal($"GET {path}", Route(Assert.Single(stub.Requests)));
    }

    [Fact]
    public async Task GivenAnIdWithCharactersOfAnAddress_WhenTheQuantityChanges_ThenTheyAreEscapedInBothRequests()
    {
        // Given: an id names one subscription, whatever it holds
        const string id = "sub fake/0001?status=active#x";
        const string escaped = "/subscriptions/sub%20fake%2F0001%3Fstatus%3Dactive%23x";
        using var stub = PaddleStub.Start();
        stub.Handler.Answer(HttpMethod.Get, escaped, HttpStatusCode.OK,
            PaddleStub.Subscription(id, PaddleSettings.StarterMonthly, 3));
        stub.Handler.Answer(HttpMethod.Patch, escaped, HttpStatusCode.OK,
            PaddleStub.Subscription(id, PaddleSettings.StarterMonthly, 5));

        // When
        var result = await ChangeQuantityAsync(stub, id: id);

        // Then
        Assert.Equal((BillingOutcomes.Ok, true), (result.Outcome, result.Value));
        Assert.Equal(new[] { $"GET {escaped}", $"PATCH {escaped}" }, Routes(stub));
        Assert.All(stub.Requests, request => Assert.Equal("", request.Query));
    }

    [Fact]
    public async Task GivenTheSameKeyAfterATimeout_WhenTheQuantityChangesAgain_ThenTheSameQuantityIsAskedAgain()
    {
        // Given (BR-26): Paddle takes no idempotency key; the first change reached Paddle and its answer was lost,
        // so the repeat reads the subscription already at the new quantity
        using var stub = Subscribed(PaddleSettings.StarterMonthly, 3);
        stub.Handler.AnswerTimeout(HttpMethod.Patch, s_subscriptionPath);
        stub.Handler.Answer(HttpMethod.Get, s_subscriptionPath, HttpStatusCode.OK,
            PaddleStub.Subscription(SubscriptionId, PaddleSettings.StarterMonthly, 5));
        Changes(stub, PaddleSettings.StarterMonthly, 5);
        var provider = stub.Provider();

        // When
        var first = await provider.ChangeQuantityAsync(SubscriptionId, 5, QuantityKey, Token);
        var second = await provider.ChangeQuantityAsync(SubscriptionId, 5, QuantityKey, Token);

        // Then: the quantity asked is the one to end at, never a number of seats to add, so the repeat asks for the
        // items the subscription already has, which changes nothing again
        Assert.Equal(BillingOutcomes.Unavailable, first.Outcome);
        Assert.Equal((BillingOutcomes.Ok, true), (second.Outcome, second.Value));
        Assert.Equal(
            new[]
            {
                $"GET {s_subscriptionPath}", $"PATCH {s_subscriptionPath}", $"GET {s_subscriptionPath}",
                $"PATCH {s_subscriptionPath}"
            }, Routes(stub));
        Assert.Equal(stub.Requests[1].Body, stub.Requests[3].Body);
    }

    [Fact]
    public async Task GivenNoSubscriptionId_WhenTheQuantityChanges_ThenTheArgumentIsRefused()
    {
        // Given
        using var stub = PaddleStub.Start();

        // Then: a programming error, not an answer of Paddle's
        await Assert.ThrowsAsync<ArgumentNullException>(() =>
            stub.Provider().ChangeQuantityAsync(null!, 5, QuantityKey, Token));
        Assert.Empty(stub.Requests);
    }

    [Fact]
    public async Task GivenTheCallersTokenIsCanceled_WhenTheQuantityChanges_ThenTheCancellationIsTheCallers()
    {
        // Given: the one way a call throws
        using var stub = Subscribed();
        using var canceled = new CancellationTokenSource();
        await canceled.CancelAsync();

        // Then
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            stub.Provider().ChangeQuantityAsync(SubscriptionId, 5, QuantityKey, canceled.Token));
    }

    [Fact]
    public async Task GivenAnOkAnswerTheKitQueuesForAQuantityChange_WhenAnyQuantityChanges_ThenTheStubAnswersBoth()
    {
        // Given: the stub as the conformance kit programs it: the next quantity change is accepted, whatever
        // subscription it names
        using var stub = PaddleStub.Start();
        var provider = stub.Provider();
        stub.Answer(ProviderOperations.ChangeQuantity, StubAnswer.Ok());

        // When
        var result = await provider.ChangeQuantityAsync("sub_fake_kit_0001", 2, QuantityKey, Token);

        // Then: the read reports a subscription of the stub's own, and the stub lets its items be replaced
        Assert.Equal((BillingOutcomes.Ok, true), (result.Outcome, result.Value));
        Assert.Equal(new[] { "GET /subscriptions/sub_fake_kit_0001", "PATCH /subscriptions/sub_fake_kit_0001" },
            Routes(stub));
        Assert.Equal((PaddleStub.SubscriptionPriceId, 2), ItemSent(stub.Requests[1]));

        // And: both requests are calls of the quantity change, neither with a key, and the answer is used up
        Assert.Equal(2, stub.Calls.Count);
        Assert.All(stub.Calls, call => Assert.Equal(new StubCall(ProviderOperations.ChangeQuantity), call));
        Assert.Empty(stub.Handler.UnmatchedRequests);

        var again = await provider.ChangeQuantityAsync("sub_fake_kit_0001", 2, QuantityKey, Token);

        Assert.Equal(BillingOutcomes.Unavailable, again.Outcome);
        Assert.Single(stub.Handler.UnmatchedRequests);
    }

    [Fact]
    public async Task GivenTwoOkAnswersTheKitQueues_WhenTwoQuantitiesChange_ThenEachChangeUsesOneUp()
    {
        // Given
        using var stub = PaddleStub.Start();
        var provider = stub.Provider();
        stub.Answer(ProviderOperations.ChangeQuantity, StubAnswer.Ok());
        stub.Answer(ProviderOperations.ChangeQuantity, StubAnswer.Ok());

        // When
        var first = await provider.ChangeQuantityAsync("sub_fake_kit_0001", 2, QuantityKey, Token);
        var second = await provider.ChangeQuantityAsync("sub_fake_kit_0002", 7, "quantity-key-2", Token);

        // Then: the answer serves the read and is used up by the request that changes
        Assert.Equal((BillingOutcomes.Ok, BillingOutcomes.Ok), (first.Outcome, second.Outcome));
        Assert.Equal(
            new[]
            {
                "GET /subscriptions/sub_fake_kit_0001", "PATCH /subscriptions/sub_fake_kit_0001",
                "GET /subscriptions/sub_fake_kit_0002", "PATCH /subscriptions/sub_fake_kit_0002"
            }, Routes(stub));
        Assert.Equal(Enumerable.Repeat(ProviderOperations.ChangeQuantity, 4),
            stub.Calls.Select(call => call.Operation));
        Assert.Empty(stub.Handler.UnmatchedRequests);
    }

    [Fact]
    public async Task GivenEachFailureTheKitQueues_WhenAQuantityChanges_ThenItsFirstRequestFailsInPaddlesForm()
    {
        // Given: the kit's neutral answers, each used up by the read a quantity change starts with
        using var stub = PaddleStub.Start();
        var provider = stub.Provider();
        StubAnswer[] answers =
        [
            StubAnswer.ClientError("kit_refused"), StubAnswer.ServerError(), StubAnswer.Timeout(),
            StubAnswer.NetworkFailure(), StubAnswer.NotWhatWasAsked()
        ];
        var results = new List<BillingResult<bool>>();

        // When
        foreach (var answer in answers)
        {
            stub.Answer(ProviderOperations.ChangeQuantity, answer);
            results.Add(await provider.ChangeQuantityAsync($"sub_fake_kit_{results.Count:D4}", 2, QuantityKey,
                Token));
        }

        // Then
        Assert.Equal((BillingOutcomes.Rejected, "kit_refused"), (results[0].Outcome, results[0].ErrorCode));
        Assert.All(results.Skip(1), result => Assert.Equal(BillingOutcomes.Unavailable, result.Outcome));
        Assert.Equal(Enumerable.Repeat(ProviderOperations.ChangeQuantity, 5),
            stub.Calls.Select(call => call.Operation));
        Assert.All(stub.Requests, request => Assert.Equal(HttpMethod.Get, request.Method));
        Assert.Empty(stub.Handler.UnmatchedRequests);
    }

    [Fact]
    public async Task GivenAnswersQueuedInTurnForAQuantityChangeAndAPlanChange_WhenEachIsCalled_ThenEachGetsItsOwn()
    {
        // Given: a quantity change and a plan change make the same two requests, so the stub tells them apart by the
        // answer that waits, which the kit queues just before it calls
        using var stub = PaddleStub.Start();
        var provider = stub.Provider();

        // When
        stub.Answer(ProviderOperations.ChangeQuantity, StubAnswer.Ok());
        var seats = await provider.ChangeQuantityAsync("sub_fake_kit_0001", 2, QuantityKey, Token);
        stub.Answer(ProviderOperations.ChangePlan, StubAnswer.ClientError("kit_refused_plan"));
        var plan = await provider.ChangePlanAsync("sub_fake_kit_0001", "growth", BillingCycles.Yearly, PlanKey,
            Token);
        stub.Answer(ProviderOperations.ChangeQuantity, StubAnswer.ClientError("kit_refused_quantity"));
        var refused = await provider.ChangeQuantityAsync("sub_fake_kit_0001", 2, QuantityKey, Token);
        stub.Answer(ProviderOperations.ChangePlan, StubAnswer.Ok());
        var moved = await provider.ChangePlanAsync("sub_fake_kit_0001", "growth", BillingCycles.Yearly, PlanKey,
            Token);

        // Then
        Assert.Equal((BillingOutcomes.Ok, true), (seats.Outcome, seats.Value));
        Assert.Equal((BillingOutcomes.Rejected, "kit_refused_plan"), (plan.Outcome, plan.ErrorCode));
        Assert.Equal((BillingOutcomes.Rejected, "kit_refused_quantity"), (refused.Outcome, refused.ErrorCode));
        Assert.Equal((BillingOutcomes.Ok, true), (moved.Outcome, moved.Value));
        Assert.Equal(
            new[]
            {
                ProviderOperations.ChangeQuantity, ProviderOperations.ChangeQuantity, ProviderOperations.ChangePlan,
                ProviderOperations.ChangeQuantity, ProviderOperations.ChangePlan, ProviderOperations.ChangePlan
            }, stub.Calls.Select(call => call.Operation));
        Assert.Empty(stub.Handler.UnmatchedRequests);
    }

    [Fact]
    public async Task GivenAnswersQueuedForAQuantityChangeAndACheckoutsCancel_WhenEachIsCalled_ThenEachGetsItsOwn()
    {
        // Given: a subscription's requests and a transaction's are told apart by their paths
        using var stub = PaddleStub.Start();
        var provider = stub.Provider();
        stub.Answer(ProviderOperations.ChangeQuantity, StubAnswer.ClientError("kit_refused_change"));
        stub.Answer(ProviderOperations.CancelCheckout, StubAnswer.Status("paid"));

        // When
        var canceled = await provider.CancelCheckoutAsync("txn_fake_kit_0001", CancelKey, Token);
        var changed = await provider.ChangeQuantityAsync("sub_fake_kit_0001", 2, QuantityKey, Token);

        // Then
        Assert.Equal((BillingOutcomes.Ok, CheckoutCancellationStates.AlreadyPaid),
            (canceled.Outcome, canceled.Value!.State));
        Assert.Equal((BillingOutcomes.Rejected, "kit_refused_change"), (changed.Outcome, changed.ErrorCode));
        Assert.Equal(new[] { ProviderOperations.CancelCheckout, ProviderOperations.ChangeQuantity },
            stub.Calls.Select(call => call.Operation));
        Assert.Empty(stub.Handler.UnmatchedRequests);
    }

    [Fact]
    public async Task GivenNoAnswerQueued_WhenAQuantityChangesOverTheHandlersOwnAnswers_ThenItsCallsAreAPlanChanges()
    {
        // Given: a test that programs Paddle's answers itself, as the package's own tests do
        using var stub = Subscribed();
        Changes(stub, PaddleSettings.StarterMonthly, 5);

        // When
        var result = await ChangeQuantityAsync(stub);

        // Then: with no answer of the kit's waiting, nothing tells the two requests from a plan change's, and they
        // are recorded as one's; the kit always queues an answer before a call it then looks for
        Assert.Equal((BillingOutcomes.Ok, true), (result.Outcome, result.Value));
        Assert.Equal(new[] { ProviderOperations.ChangePlan, ProviderOperations.ChangePlan },
            stub.Calls.Select(call => call.Operation));
    }

    [Fact]
    public async Task GivenASubscription_WhenTheAppCancelsItAtOnce_ThenPaddleIsAskedToCancelItImmediately()
    {
        // Given (UC-07, main flow): a subscription Paddle cancels when asked
        using var stub = Canceling();

        // When (step 1)
        var result = await stub.Provider().CancelSubscriptionAsync(SubscriptionId,
            SubscriptionCancellationTimings.Immediately, SubscriptionCancelKey, Token);

        // Then (step 3)
        Assert.Equal((BillingOutcomes.Ok, true, null), (result.Outcome, result.Value, result.ErrorCode));

        // And: one request, which asks Paddle to cancel the subscription at once, and nothing else: the subscription
        // is not read first (step 2, FR-SU-06)
        var request = Assert.Single(stub.Requests);
        Assert.Equal((HttpMethod.Post, s_subscriptionCancelPath, ""), (request.Method, request.Path, request.Query));
        Assert.Equal("{\"effective_from\":\"immediately\"}", request.Body);
        Assert.StartsWith("application/json", request.Headers["Content-Type"]);

        // And: it carries the API key, and not the app's key, which Paddle takes none of (FR-CL-12, FR-CL-13)
        Assert.Equal($"Bearer {PaddleSettings.ApiKey}", request.Headers["Authorization"]);
        Assert.DoesNotContain(request.Headers.Keys,
            name => name.Contains("idempotency", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(request.Headers,
            header => header.Value.Contains(SubscriptionCancelKey, StringComparison.Ordinal));
        Assert.DoesNotContain(SubscriptionCancelKey, request.Body);
        Assert.Empty(stub.Logs.Lines);
    }

    [Fact]
    public async Task GivenASubscription_WhenTheAppCancelsItAtPeriodEnd_ThenPaddleIsAskedForTheNextBillingPeriod()
    {
        // Given (AF-03): Paddle keeps the subscription active, with the cancellation scheduled for the end of its
        // period
        using var stub = Canceling(atPeriodEnd: true);

        // When
        var result = await stub.Provider().CancelSubscriptionAsync(SubscriptionId,
            SubscriptionCancellationTimings.AtPeriodEnd, SubscriptionCancelKey, Token);

        // Then (FR-SU-10): scheduled is done, and answered as the cancellation at once is
        Assert.Equal((BillingOutcomes.Ok, true, null), (result.Outcome, result.Value, result.ErrorCode));

        // And: the one request, to the same address, says when
        var request = Assert.Single(stub.Requests);
        Assert.Equal((HttpMethod.Post, s_subscriptionCancelPath, ""), (request.Method, request.Path, request.Query));
        Assert.Equal("{\"effective_from\":\"next_billing_period\"}", request.Body);
        Assert.DoesNotContain(request.Headers.Keys,
            name => name.Contains("idempotency", StringComparison.OrdinalIgnoreCase));
        Assert.Empty(stub.Logs.Lines);
    }

    [Theory]
    [InlineData(SubscriptionCancellationTimings.Immediately, false)]
    [InlineData(SubscriptionCancellationTimings.Immediately, true)]
    [InlineData(SubscriptionCancellationTimings.AtPeriodEnd, false)]
    [InlineData(SubscriptionCancellationTimings.AtPeriodEnd, true)]
    public async Task GivenPaddleAcceptsACancellation_WhenItIsAnswered_ThenWhatTheSubscriptionIsLeftAsIsNotHeldAgainstIt(
        SubscriptionCancellationTimings timing, bool leftScheduled)
    {
        // Given: Paddle's 2xx is its word that it canceled the subscription, or scheduled it; the cancellation asks
        // for nothing back, and what the answer holds is not read
        using var stub = Canceling(leftScheduled);

        // When
        var result = await CancelSubscriptionAsync(stub, timing);

        // Then (FR-CL-01)
        Assert.Equal((BillingOutcomes.Ok, true), (result.Outcome, result.Value));
    }

    [Theory]
    [InlineData(SubscriptionCancellationTimings.Immediately, HttpStatusCode.BadRequest,
        "subscription_is_canceled_action_invalid")]
    [InlineData(SubscriptionCancellationTimings.AtPeriodEnd, HttpStatusCode.BadRequest,
        "subscription_is_canceled_action_invalid")]
    [InlineData(SubscriptionCancellationTimings.Immediately, HttpStatusCode.Conflict, "subscription_locked_renewal")]
    [InlineData(SubscriptionCancellationTimings.AtPeriodEnd, HttpStatusCode.Conflict,
        "subscription_locked_pending_changes")]
    [InlineData(SubscriptionCancellationTimings.Immediately, HttpStatusCode.NotFound, "not_found")]
    [InlineData(SubscriptionCancellationTimings.AtPeriodEnd, HttpStatusCode.NotFound, "not_found")]
    [InlineData(SubscriptionCancellationTimings.Immediately, HttpStatusCode.TooManyRequests, "too_many_requests")]
    public async Task GivenPaddleRefusesTheCancellation_WhenASubscriptionIsCanceled_ThenItIsRejectedWithPaddlesCode(
        SubscriptionCancellationTimings timing, HttpStatusCode status, string code)
    {
        // Given (AF-01): a subscription already canceled, one within 30 minutes of its next billing or with a change
        // pending, an id Paddle does not know, and any other 4xx
        using var stub = PaddleStub.Start();
        stub.Handler.Answer(HttpMethod.Post, s_subscriptionCancelPath, status, PaddleStub.Error(code));

        // When
        var result = await CancelSubscriptionAsync(stub, timing);

        // Then (FR-SU-06, FR-CL-02): every 4xx is Rejected with Paddle's code, and never read as canceled already;
        // the app may ask whether it is
        Assert.Equal((BillingOutcomes.Rejected, code), (result.Outcome, result.ErrorCode));
        Assert.False(result.Value);
        Assert.Equal($"POST {s_subscriptionCancelPath}", Route(Assert.Single(stub.Requests)));
        Assert.Equal($"Paddle refused POST /subscriptions/{{id}}/cancel with {(int)status} {code}",
            Assert.Single(stub.Logs.Lines).Message);
    }

    [Fact]
    public async Task GivenARefusalWithoutAnErrorCode_WhenASubscriptionIsCanceled_ThenItIsRejectedWithNoCode()
    {
        // Given: a 4xx that is not Paddle's JSON
        using var stub = PaddleStub.Start();
        stub.Handler.Answer(HttpMethod.Post, s_subscriptionCancelPath, HttpStatusCode.BadRequest, "Bad Request",
            "text/plain");

        // When
        var result = await CancelSubscriptionAsync(stub);

        // Then (FR-CL-02)
        Assert.Equal((BillingOutcomes.Rejected, null), (result.Outcome, result.ErrorCode));
        Assert.False(result.Value);
        Assert.Equal("Paddle refused POST /subscriptions/{id}/cancel with 400 and no error code",
            Assert.Single(stub.Logs.Lines).Message);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, "authentication_malformed")]
    [InlineData(HttpStatusCode.Forbidden, "forbidden")]
    public async Task GivenPaddleRefusesTheApiKey_WhenASubscriptionIsCanceled_ThenItIsRejectedWithPaddlesCode(
        HttpStatusCode status, string code)
    {
        // Given (AF-01): a key Paddle does not take, or one without the permission to write subscriptions
        using var stub = PaddleStub.Start();
        stub.Handler.Answer(HttpMethod.Post, s_subscriptionCancelPath, status,
            PaddleStub.Error(code, "authentication"));

        // When
        var result = await CancelSubscriptionAsync(stub);

        // Then (FR-CL-02)
        Assert.Equal((BillingOutcomes.Rejected, code), (result.Outcome, result.ErrorCode));
        Assert.Single(stub.Requests);
    }

    [Theory]
    [InlineData(SubscriptionCancellationTimings.Immediately)]
    [InlineData(SubscriptionCancellationTimings.AtPeriodEnd)]
    public async Task GivenTheCancellationFails_WhenASubscriptionIsCanceled_ThenItIsUnavailableAndLoggedByPathTemplate(
        SubscriptionCancellationTimings timing)
    {
        // Given (AF-02): Paddle fails, times out or cannot be reached
        using var failing = PaddleStub.Start();
        failing.Handler.Answer(HttpMethod.Post, s_subscriptionCancelPath, HttpStatusCode.ServiceUnavailable);
        using var timingOut = PaddleStub.Start();
        timingOut.Handler.AnswerTimeout(HttpMethod.Post, s_subscriptionCancelPath);
        using var unreachable = PaddleStub.Start();
        unreachable.Handler.AnswerNetworkFailure(HttpMethod.Post, s_subscriptionCancelPath);

        // When
        var failed = await CancelSubscriptionAsync(failing, timing);
        var timedOut = await CancelSubscriptionAsync(timingOut, timing);
        var unreached = await CancelSubscriptionAsync(unreachable, timing);

        // Then (FR-CL-03 – FR-CL-05): whether Paddle canceled it is not known
        Assert.Equal((BillingOutcomes.Unavailable, null, false), (failed.Outcome, failed.ErrorCode, failed.Value));
        Assert.Equal(BillingOutcomes.Unavailable, timedOut.Outcome);
        Assert.Equal(BillingOutcomes.Unavailable, unreached.Outcome);
        Assert.Equal("Paddle failed POST /subscriptions/{id}/cancel with 503",
            Assert.Single(failing.Logs.Lines).Message);
        Assert.Equal("Paddle timed out on POST /subscriptions/{id}/cancel",
            Assert.Single(timingOut.Logs.Lines).Message);
        Assert.Equal("Paddle was unreachable on POST /subscriptions/{id}/cancel",
            Assert.Single(unreachable.Logs.Lines).Message);
        Assert.All(new[] { failing, timingOut, unreachable },
            stub => Assert.Equal($"POST {s_subscriptionCancelPath}", Route(Assert.Single(stub.Requests))));
    }

    [Theory]
    [InlineData("")]
    [InlineData("<html>Maintenance</html>")]
    public async Task GivenACancellationAnsweredWithWhatIsNotJson_WhenASubscriptionIsCanceled_ThenItIsUnavailable(
        string answer)
    {
        // Given: a 2xx that is not Paddle's answer
        using var stub = PaddleStub.Start();
        stub.Handler.Answer(HttpMethod.Post, s_subscriptionCancelPath, HttpStatusCode.OK, answer, "text/html");

        // When
        var result = await CancelSubscriptionAsync(stub);

        // Then (FR-CL-06)
        Assert.Equal((BillingOutcomes.Unavailable, null, false), (result.Outcome, result.ErrorCode, result.Value));
        Assert.Equal("Paddle answered POST /subscriptions/{id}/cancel with 200, but not what was asked",
            Assert.Single(stub.Logs.Lines).Message);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    public async Task GivenNoIdempotencyKey_WhenASubscriptionIsCanceled_ThenItIsRejectedWithoutCallingPaddle(
        string? key)
    {
        // Given (AF-04)
        using var stub = Canceling();

        // When
        var result = await CancelSubscriptionAsync(stub, key: key!);

        // Then
        Assert.Equal((BillingOutcomes.Rejected, BillingErrorCodes.IdempotencyKeyMissing),
            (result.Outcome, result.ErrorCode));
        Assert.False(result.Value);
        Assert.Empty(stub.Requests);
        Assert.Empty(stub.Logs.Lines);
    }

    [Theory]
    [InlineData(SubscriptionCancellationTimings.Immediately)]
    [InlineData(SubscriptionCancellationTimings.AtPeriodEnd)]
    public async Task GivenAnIdempotencyKeyOf256Characters_WhenASubscriptionIsCanceled_ThenItIsRejectedBeforePaddle(
        SubscriptionCancellationTimings timing)
    {
        // Given (AF-04): 255 characters pass, 256 do not
        using var stub = Canceling();
        var provider = stub.Provider();

        // When
        var tooLong = await provider.CancelSubscriptionAsync(SubscriptionId, timing, new string('k', 256), Token);
        var sentBefore = stub.Requests.Count;
        var longest = await provider.CancelSubscriptionAsync(SubscriptionId, timing, new string('k', 255), Token);

        // Then
        Assert.Equal((BillingOutcomes.Rejected, BillingErrorCodes.IdempotencyKeyTooLong),
            (tooLong.Outcome, tooLong.ErrorCode));
        Assert.Equal(0, sentBefore);
        Assert.Equal((BillingOutcomes.Ok, true), (longest.Outcome, longest.Value));
        Assert.Single(stub.Requests);
    }

    [Fact]
    public async Task GivenAWrongKeyATimingOfNoneAndAnIdOfNoSubscription_WhenItIsCanceled_ThenTheKeyIsAnsweredFirst()
    {
        // Given (FR-CL-13): the key is checked before anything else
        using var stub = PaddleStub.Start();

        // When
        var result = await stub.Provider().CancelSubscriptionAsync("..", (SubscriptionCancellationTimings)42, "",
            Token);

        // Then
        Assert.Equal((BillingOutcomes.Rejected, BillingErrorCodes.IdempotencyKeyMissing),
            (result.Outcome, result.ErrorCode));
        Assert.Empty(stub.Requests);
    }

    [Theory]
    [InlineData((SubscriptionCancellationTimings)2)]
    [InlineData((SubscriptionCancellationTimings)42)]
    [InlineData((SubscriptionCancellationTimings)(-1))]
    public async Task GivenATimingTheContractDoesNotDefine_WhenASubscriptionIsCanceled_ThenItIsUnavailableUnasked(
        SubscriptionCancellationTimings timing)
    {
        // Given: a value that is neither Immediately nor AtPeriodEnd, which only a cast makes. The documents name no
        // answer for it; it is answered as the sibling package answers it
        using var stub = Canceling();

        // When
        var result = await CancelSubscriptionAsync(stub, timing);

        // Then: never guessed into a cancellation at once, nor into one at the period's end: Paddle is not asked
        Assert.Equal((BillingOutcomes.Unavailable, null, false), (result.Outcome, result.ErrorCode, result.Value));
        Assert.Empty(stub.Requests);
        Assert.Empty(stub.Logs.Lines);
    }

    [Theory]
    [InlineData("", SubscriptionCancellationTimings.Immediately)]
    [InlineData(".", SubscriptionCancellationTimings.Immediately)]
    [InlineData("..", SubscriptionCancellationTimings.Immediately)]
    [InlineData("", SubscriptionCancellationTimings.AtPeriodEnd)]
    [InlineData(".", SubscriptionCancellationTimings.AtPeriodEnd)]
    [InlineData("..", SubscriptionCancellationTimings.AtPeriodEnd)]
    public async Task GivenAnIdThatNamesNoSubscription_WhenItIsCanceled_ThenItIsRejectedWithoutCallingPaddle(string id,
        SubscriptionCancellationTimings timing)
    {
        // Given: an id that, as a segment of the address, would not name one subscription: the request would go to
        // /subscriptions//cancel (""), to /subscriptions/cancel ("."), which cancels no subscription of that id, or
        // to /cancel (".."), which is not even under the subscriptions. No request that changes something is sent
        // there
        using var stub = PaddleStub.Start();

        // When
        var result = await CancelSubscriptionAsync(stub, timing, id);

        // Then: refused as no subscription's id, with no code, since none is Paddle's and the core has none for an id
        Assert.Equal((BillingOutcomes.Rejected, null), (result.Outcome, result.ErrorCode));
        Assert.False(result.Value);
        Assert.Empty(stub.Requests);
        Assert.Empty(stub.Logs.Lines);
    }

    [Fact]
    public async Task GivenATimingOfNoneAndAnIdOfNoSubscription_WhenItIsCanceled_ThenTheTimingIsAnsweredFirst()
    {
        // Given: the request's own value is checked before the id, which is checked just before the request, as a
        // plan change and a quantity change check theirs
        using var stub = PaddleStub.Start();

        // When
        var result = await CancelSubscriptionAsync(stub, (SubscriptionCancellationTimings)42, "..");

        // Then
        Assert.Equal(BillingOutcomes.Unavailable, result.Outcome);
        Assert.Empty(stub.Requests);
    }

    [Theory]
    [InlineData("...")]
    [InlineData(".sub")]
    [InlineData("%2E%2E")]
    [InlineData(" ")]
    [InlineData("cancel")]
    public async Task GivenAnIdThatOnlyLooksLikeADotSegment_WhenASubscriptionIsCanceled_ThenPaddleIsAsked(string id)
    {
        // Given: an id that stays one segment of the address is Paddle's to know or not
        var path = PaddleStub.SubscriptionCancelPath(id);
        using var stub = PaddleStub.Start();
        stub.Handler.Answer(HttpMethod.Post, path, HttpStatusCode.NotFound, PaddleStub.Error("not_found"));

        // When
        var result = await CancelSubscriptionAsync(stub, id: id);

        // Then
        Assert.Equal((BillingOutcomes.Rejected, "not_found"), (result.Outcome, result.ErrorCode));
        Assert.Equal($"POST {path}", Route(Assert.Single(stub.Requests)));
    }

    [Fact]
    public async Task GivenAnIdWithCharactersOfAnAddress_WhenASubscriptionIsCanceled_ThenTheyAreEscaped()
    {
        // Given: an id names one subscription, whatever it holds
        const string id = "sub fake/0001?status=active#x";
        const string escaped = "/subscriptions/sub%20fake%2F0001%3Fstatus%3Dactive%23x/cancel";
        using var stub = PaddleStub.Start();
        stub.Handler.Answer(HttpMethod.Post, escaped, HttpStatusCode.OK, PaddleStub.CanceledSubscription(id));

        // When
        var result = await CancelSubscriptionAsync(stub, id: id);

        // Then: one path segment before /cancel, and no query
        Assert.Equal((BillingOutcomes.Ok, true), (result.Outcome, result.Value));
        var request = Assert.Single(stub.Requests);
        Assert.Equal((escaped, ""), (request.Path, request.Query));
    }

    [Fact]
    public async Task GivenTheSameKeyAfterATimeout_WhenASubscriptionIsCanceledAgain_ThenPaddlesRefusalIsAnswered()
    {
        // Given (BR-26): Paddle takes no idempotency key; the first cancellation reached Paddle and its answer was
        // lost, so the repeat asks Paddle to cancel a subscription that is canceled already, which Paddle refuses
        using var stub = PaddleStub.Start();
        stub.Handler.AnswerTimeout(HttpMethod.Post, s_subscriptionCancelPath);
        stub.Handler.Answer(HttpMethod.Post, s_subscriptionCancelPath, HttpStatusCode.BadRequest,
            PaddleStub.Error("subscription_is_canceled_action_invalid"));
        var provider = stub.Provider();

        // When
        var first = await provider.CancelSubscriptionAsync(SubscriptionId,
            SubscriptionCancellationTimings.Immediately, SubscriptionCancelKey, Token);
        var second = await provider.CancelSubscriptionAsync(SubscriptionId,
            SubscriptionCancellationTimings.Immediately, SubscriptionCancelKey, Token);

        // Then: the repeat changes nothing again, and is answered Rejected with Paddle's code, never Ok on a guess
        // that it is canceled: the app may ask whether it is (AF-01)
        Assert.Equal(BillingOutcomes.Unavailable, first.Outcome);
        Assert.Equal((BillingOutcomes.Rejected, "subscription_is_canceled_action_invalid", false),
            (second.Outcome, second.ErrorCode, second.Value));
        Assert.Equal(new[] { $"POST {s_subscriptionCancelPath}", $"POST {s_subscriptionCancelPath}" }, Routes(stub));
        Assert.Equal(stub.Requests[0].Body, stub.Requests[1].Body);
    }

    [Fact]
    public async Task GivenNoSubscriptionId_WhenASubscriptionIsCanceled_ThenTheArgumentIsRefused()
    {
        // Given
        using var stub = PaddleStub.Start();

        // Then: a programming error, not an answer of Paddle's
        await Assert.ThrowsAsync<ArgumentNullException>(() => stub.Provider().CancelSubscriptionAsync(null!,
            SubscriptionCancellationTimings.Immediately, SubscriptionCancelKey, Token));
        Assert.Empty(stub.Requests);
    }

    [Fact]
    public async Task GivenTheCallersTokenIsCanceled_WhenASubscriptionIsCanceled_ThenTheCancellationIsTheCallers()
    {
        // Given: the one way a call throws
        using var stub = Canceling();
        using var canceled = new CancellationTokenSource();
        await canceled.CancelAsync();

        // Then
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => stub.Provider().CancelSubscriptionAsync(
            SubscriptionId, SubscriptionCancellationTimings.Immediately, SubscriptionCancelKey, canceled.Token));
    }

    [Theory]
    [InlineData(SubscriptionCancellationTimings.Immediately)]
    [InlineData(SubscriptionCancellationTimings.AtPeriodEnd)]
    public async Task GivenAnOkAnswerTheKitQueuesForACancellation_WhenAnySubscriptionIsCanceled_ThenItsTimingIsRecorded(
        SubscriptionCancellationTimings timing)
    {
        // Given: the stub as the conformance kit programs it: the next cancellation is accepted, whatever
        // subscription it names, at once or at the end of the period
        using var stub = PaddleStub.Start();
        var provider = stub.Provider();
        stub.Answer(ProviderOperations.CancelSubscription, StubAnswer.Ok());

        // When
        var result = await provider.CancelSubscriptionAsync("sub_fake_kit_0001", timing, SubscriptionCancelKey,
            Token);

        // Then
        Assert.Equal((BillingOutcomes.Ok, true), (result.Outcome, result.Value));
        Assert.Equal(new[] { "POST /subscriptions/sub_fake_kit_0001/cancel" }, Routes(stub));

        // And: the request is one call of the cancellation, with the timing it asked for and no key, and the answer
        // is used up
        Assert.Equal(new StubCall(ProviderOperations.CancelSubscription) { CancellationTiming = timing },
            Assert.Single(stub.Calls));
        Assert.Empty(stub.Handler.UnmatchedRequests);

        var again = await provider.CancelSubscriptionAsync("sub_fake_kit_0001", timing, SubscriptionCancelKey,
            Token);

        Assert.Equal(BillingOutcomes.Unavailable, again.Outcome);
        Assert.Single(stub.Handler.UnmatchedRequests);
    }

    [Theory]
    [InlineData("immediately", "canceled", JsonValueKind.Null)]
    [InlineData("next_billing_period", "active", JsonValueKind.Object)]
    public async Task GivenAnOkAnswerTheKitQueuesForACancellation_WhenTheStubAnswersIt_ThenItIsAsPaddleLeavesIt(
        string effectiveFrom, string status, JsonValueKind scheduledChange)
    {
        // Given: a request to cancel as Paddle's API takes it, sent to the stub itself to see its answer, which the
        // provider does not read
        const string id = "sub_fake_kit_0001";
        using var stub = PaddleStub.Start();
        stub.Answer(ProviderOperations.CancelSubscription, StubAnswer.Ok());

        // When
        var answer = await PostToAsync(stub, PaddleStub.SubscriptionCancelPath(id),
            $"{{\"effective_from\":\"{effectiveFrom}\"}}");

        // Then: Paddle's form of a subscription canceled at once, or left active with its cancellation scheduled
        var subscription = Data(answer);
        Assert.Equal((id, status), (subscription.GetProperty("id").GetString(),
            subscription.GetProperty("status").GetString()));
        Assert.Equal(scheduledChange, subscription.GetProperty("scheduled_change").ValueKind);

        if (scheduledChange == JsonValueKind.Object)
        {
            Assert.Equal("cancel", subscription.GetProperty("scheduled_change").GetProperty("action").GetString());
        }
    }

    [Theory]
    [InlineData("")]
    [InlineData("{}")]
    [InlineData("{\"effective_from\":null}")]
    [InlineData("{\"effective_from\":\"kit_timing_0001\"}")]
    [InlineData("{\"effective_from\":1}")]
    [InlineData("not json")]
    public async Task GivenARequestToCancelThatSaysNoTimingOfPaddles_WhenTheStubRecordsIt_ThenItsCallHasNoTiming(
        string body)
    {
        // Given: a request the provider never makes, sent to the stub itself: one that does not say when, or says it
        // in a word Paddle does not take
        using var stub = PaddleStub.Start();

        // When
        await PostToAsync(stub, s_subscriptionCancelPath, body);

        // Then: the call reports what the request said, and never Paddle's default for it
        Assert.Equal(new StubCall(ProviderOperations.CancelSubscription), Assert.Single(stub.Calls));
    }

    [Fact]
    public async Task GivenEachFailureTheKitQueues_WhenASubscriptionIsCanceled_ThenItsRequestFailsInPaddlesForm()
    {
        // Given: the kit's neutral answers, each used up by the one request a cancellation makes
        using var stub = PaddleStub.Start();
        var provider = stub.Provider();
        StubAnswer[] answers =
        [
            StubAnswer.ClientError("kit_refused"), StubAnswer.ServerError(), StubAnswer.Timeout(),
            StubAnswer.NetworkFailure(), StubAnswer.NotWhatWasAsked()
        ];
        var results = new List<BillingResult<bool>>();

        // When
        foreach (var answer in answers)
        {
            stub.Answer(ProviderOperations.CancelSubscription, answer);
            results.Add(await provider.CancelSubscriptionAsync($"sub_fake_kit_{results.Count:D4}",
                SubscriptionCancellationTimings.AtPeriodEnd, SubscriptionCancelKey, Token));
        }

        // Then: an answer that is not what was asked is one the cancellation cannot read, which is none in JSON: it
        // asks for nothing back
        Assert.Equal((BillingOutcomes.Rejected, "kit_refused"), (results[0].Outcome, results[0].ErrorCode));
        Assert.All(results.Skip(1), result => Assert.Equal(BillingOutcomes.Unavailable, result.Outcome));
        Assert.Equal(5, stub.Calls.Count);
        Assert.All(stub.Calls, call => Assert.Equal(
            new StubCall(ProviderOperations.CancelSubscription)
            {
                CancellationTiming = SubscriptionCancellationTimings.AtPeriodEnd
            }, call));
        Assert.All(stub.Requests, request => Assert.Equal(HttpMethod.Post, request.Method));
        Assert.Empty(stub.Handler.UnmatchedRequests);
    }

    [Fact]
    public async Task GivenAnswersQueuedForACancellationAPlanChangeAndACheckoutsCancel_WhenCalled_ThenEachGetsItsOwn()
    {
        // Given: a subscription's cancellation is told from its other requests, and from a transaction's, by its path
        using var stub = PaddleStub.Start();
        var provider = stub.Provider();
        stub.Answer(ProviderOperations.CancelSubscription, StubAnswer.ClientError("kit_refused_cancellation"));
        stub.Answer(ProviderOperations.ChangePlan, StubAnswer.Ok());
        stub.Answer(ProviderOperations.CancelCheckout, StubAnswer.Status("paid"));

        // When
        var checkout = await provider.CancelCheckoutAsync("txn_fake_kit_0001", CancelKey, Token);
        var plan = await provider.ChangePlanAsync("sub_fake_kit_0001", "growth", BillingCycles.Yearly, PlanKey,
            Token);
        var canceled = await provider.CancelSubscriptionAsync("sub_fake_kit_0001",
            SubscriptionCancellationTimings.Immediately, SubscriptionCancelKey, Token);

        // Then
        Assert.Equal((BillingOutcomes.Ok, CheckoutCancellationStates.AlreadyPaid),
            (checkout.Outcome, checkout.Value!.State));
        Assert.Equal((BillingOutcomes.Ok, true), (plan.Outcome, plan.Value));
        Assert.Equal((BillingOutcomes.Rejected, "kit_refused_cancellation"), (canceled.Outcome, canceled.ErrorCode));
        Assert.Equal(
            new[]
            {
                ProviderOperations.CancelCheckout, ProviderOperations.ChangePlan, ProviderOperations.ChangePlan,
                ProviderOperations.CancelSubscription
            }, stub.Calls.Select(call => call.Operation));
        Assert.Empty(stub.Handler.UnmatchedRequests);
    }

    [Fact]
    public async Task GivenNoAnswerQueued_WhenASubscriptionIsCanceledOverTheHandlersOwnAnswers_ThenItsCallIsRecorded()
    {
        // Given: a test that programs Paddle's answers itself, as the package's own tests do
        using var stub = Canceling(atPeriodEnd: true);

        // When
        await CancelSubscriptionAsync(stub, SubscriptionCancellationTimings.AtPeriodEnd);

        // Then: the request's path alone says it is a cancellation's, so its call is recorded whatever waits
        Assert.Equal(
            new StubCall(ProviderOperations.CancelSubscription)
            {
                CancellationTiming = SubscriptionCancellationTimings.AtPeriodEnd
            }, Assert.Single(stub.Calls));
    }

    [Theory]
    [InlineData("canceled", SubscriptionCancellationStates.Canceled)]
    [InlineData("active", SubscriptionCancellationStates.NotCanceled)]
    [InlineData("trialing", SubscriptionCancellationStates.NotCanceled)]
    [InlineData("past_due", SubscriptionCancellationStates.NotCanceled)]
    [InlineData("paused", SubscriptionCancellationStates.NotCanceled)]
    public async Task GivenASubscriptionInADocumentedStatus_WhenTheAppAsksWhetherItIsCanceled_ThenOnlyCanceledIs(
        string status, SubscriptionCancellationStates expected)
    {
        // Given
        using var stub = Subscribed(status: status);

        // When
        var result = await ReadSubscriptionAsync(stub);

        // Then: Canceled for Paddle's canceled alone; every other status Paddle documents may still take a payment
        // (step 3, FR-SU-07)
        Assert.Equal((BillingOutcomes.Ok, expected, null), (result.Outcome, result.Value, result.ErrorCode));

        // And: one read of the subscription, which sends nothing but its id and the key (step 2)
        var request = Assert.Single(stub.Requests);
        Assert.Equal(($"GET {s_subscriptionPath}", "", null), (Route(request), request.Query, request.Body));
        Assert.Equal($"Bearer {PaddleSettings.ApiKey}", request.Headers["Authorization"]);
        Assert.DoesNotContain(request.Headers.Keys,
            name => name.Contains("idempotency", StringComparison.OrdinalIgnoreCase));
        Assert.Empty(stub.Logs.Lines);
    }

    [Fact]
    public async Task GivenASubscriptionCanceledAtPeriodEnd_WhenTheAppAsksWhetherItIsCanceled_ThenItIsNotCanceledYet()
    {
        // Given: Paddle keeps a subscription canceled at the end of its period in its status, with the cancellation
        // as its scheduled change, until the period ends (UC-07 AF-03)
        using var stub = PaddleStub.Start();
        stub.Handler.Answer(HttpMethod.Get, s_subscriptionPath, HttpStatusCode.OK,
            PaddleStub.CanceledSubscription(SubscriptionId, true));

        // When
        var result = await ReadSubscriptionAsync(stub);

        // Then: the customer still has what was paid for; only Paddle's status answers Canceled
        Assert.Equal((BillingOutcomes.Ok, SubscriptionCancellationStates.NotCanceled), (result.Outcome, result.Value));
    }

    [Fact]
    public async Task GivenASubscriptionCanceledAtOnce_WhenTheAppAsksWhetherItIsCanceled_ThenItIsCanceled()
    {
        // Given: what Paddle answers for a subscription a cancellation ended, as after a cancel whose answer was lost
        using var stub = PaddleStub.Start();
        stub.Handler.Answer(HttpMethod.Get, s_subscriptionPath, HttpStatusCode.OK,
            PaddleStub.CanceledSubscription(SubscriptionId));

        // When
        var result = await ReadSubscriptionAsync(stub);

        // Then
        Assert.Equal((BillingOutcomes.Ok, SubscriptionCancellationStates.Canceled), (result.Outcome, result.Value));
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound, "not_found", "request_error")]
    [InlineData(HttpStatusCode.Unauthorized, "authentication_malformed", "authentication")]
    [InlineData(HttpStatusCode.Forbidden, "forbidden", "authentication")]
    [InlineData(HttpStatusCode.BadRequest, "bad_request", "request_error")]
    [InlineData(HttpStatusCode.Conflict, "subscription_is_canceled_action_invalid", "request_error")]
    [InlineData(HttpStatusCode.TooManyRequests, "too_many_requests", "request_error")]
    public async Task GivenPaddleAnswersA4xx_WhenTheAppAsksWhetherASubscriptionIsCanceled_ThenItIsUnavailable(
        HttpStatusCode status, string code, string type)
    {
        // Given (AF-01): any refusal of Paddle's, an id it does not know and the API key included
        using var stub = PaddleStub.Start();
        stub.Handler.Answer(HttpMethod.Get, s_subscriptionPath, status, PaddleStub.Error(code, type));

        // When
        var result = await ReadSubscriptionAsync(stub);

        // Then: Unavailable, never Rejected and never Canceled: read as canceled, a subscription that cannot be
        // read could suspend a customer who still pays (FR-SU-08). Paddle's code is logged, not answered
        Assert.Equal((BillingOutcomes.Unavailable, null), (result.Outcome, result.ErrorCode));
        Assert.Equal($"Paddle refused GET /subscriptions/{{id}} with {(int)status} {code}",
            Assert.Single(stub.Logs.Lines).Message);
        Assert.Single(stub.Requests);
    }

    [Fact]
    public async Task GivenA4xxWithoutAnErrorCode_WhenTheAppAsksWhetherASubscriptionIsCanceled_ThenItIsUnavailable()
    {
        // Given (AF-01): a 4xx that is not Paddle's JSON
        using var stub = PaddleStub.Start();
        stub.Handler.Answer(HttpMethod.Get, s_subscriptionPath, HttpStatusCode.NotFound, "Not Found", "text/plain");

        // When
        var result = await ReadSubscriptionAsync(stub);

        // Then
        Assert.Equal((BillingOutcomes.Unavailable, null), (result.Outcome, result.ErrorCode));
        Assert.Equal("Paddle refused GET /subscriptions/{id} with 404 and no error code",
            Assert.Single(stub.Logs.Lines).Message);
    }

    [Theory]
    [InlineData("deleted")]
    [InlineData("inactive")]
    [InlineData("Canceled")]
    [InlineData("CANCELED")]
    [InlineData("cancelled")]
    [InlineData(" canceled")]
    [InlineData("Active")]
    [InlineData("")]
    public async Task GivenAStatusThePackageDoesNotKnow_WhenTheAppAsksWhetherItIsCanceled_ThenItIsUnavailableAndLogged(
        string status)
    {
        // Given (AF-02): a status Paddle does not document, or not as Paddle writes it
        using var stub = Subscribed(status: status);

        // When
        var result = await ReadSubscriptionAsync(stub);

        // Then: never a guess, either way; the status is logged with the path template, without the subscription's
        // id (FR-SU-09)
        Assert.Equal((BillingOutcomes.Unavailable, null), (result.Outcome, result.ErrorCode));
        Assert.Equal($"Paddle answered GET /subscriptions/{{id}} with a status the package does not map: {status}",
            Assert.Single(stub.Logs.Lines).Message);
    }

    [Theory]
    [InlineData(HttpStatusCode.InternalServerError)]
    [InlineData(HttpStatusCode.BadGateway)]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    public async Task GivenPaddleFails_WhenTheAppAsksWhetherASubscriptionIsCanceled_ThenItIsUnavailableAndLogged(
        HttpStatusCode status)
    {
        // Given (AF-03)
        using var stub = PaddleStub.Start();
        stub.Handler.Answer(HttpMethod.Get, s_subscriptionPath, status);

        // When
        var result = await ReadSubscriptionAsync(stub);

        // Then
        Assert.Equal((BillingOutcomes.Unavailable, null), (result.Outcome, result.ErrorCode));
        Assert.Equal($"Paddle failed GET /subscriptions/{{id}} with {(int)status}",
            Assert.Single(stub.Logs.Lines).Message);
    }

    [Fact]
    public async Task GivenPaddleTimesOut_WhenTheAppAsksWhetherASubscriptionIsCanceled_ThenItIsUnavailableAndLogged()
    {
        // Given (AF-03)
        using var stub = PaddleStub.Start();
        stub.Handler.AnswerTimeout(HttpMethod.Get, s_subscriptionPath);

        // When
        var result = await ReadSubscriptionAsync(stub);

        // Then
        Assert.Equal(BillingOutcomes.Unavailable, result.Outcome);
        Assert.Equal("Paddle timed out on GET /subscriptions/{id}", Assert.Single(stub.Logs.Lines).Message);
    }

    [Fact]
    public async Task GivenPaddleCannotBeReached_WhenTheAppAsksWhetherASubscriptionIsCanceled_ThenItIsUnavailable()
    {
        // Given (AF-03)
        using var stub = PaddleStub.Start();
        stub.Handler.AnswerNetworkFailure(HttpMethod.Get, s_subscriptionPath);

        // When
        var result = await ReadSubscriptionAsync(stub);

        // Then
        Assert.Equal(BillingOutcomes.Unavailable, result.Outcome);
        Assert.Equal("Paddle was unreachable on GET /subscriptions/{id}", Assert.Single(stub.Logs.Lines).Message);
    }

    [Theory]
    [InlineData("<html>Maintenance</html>")]
    [InlineData("{\"data\":null}")]
    [InlineData("{\"data\":{\"id\":\"sub_fake_0001\"}}")]
    [InlineData("{\"data\":{\"id\":\"sub_fake_0001\",\"status\":null}}")]
    [InlineData("{\"data\":{\"id\":\"sub_fake_0001\",\"canceled_at\":\"2026-12-05T10:00:00.000000Z\"}}")]
    public async Task GivenASubscriptionWithoutAStatus_WhenTheAppAsksWhetherItIsCanceled_ThenItIsUnavailable(
        string answer)
    {
        // Given: a 2xx the read cannot find a status in, whatever else it holds
        using var stub = PaddleStub.Start();
        stub.Handler.Answer(HttpMethod.Get, s_subscriptionPath, HttpStatusCode.OK, answer);

        // When
        var result = await ReadSubscriptionAsync(stub);

        // Then (FR-CL-06, FR-SU-08)
        Assert.Equal(BillingOutcomes.Unavailable, result.Outcome);
        Assert.Equal("Paddle answered GET /subscriptions/{id} with 200, but not what was asked",
            Assert.Single(stub.Logs.Lines).Message);
    }

    [Theory]
    [InlineData("", "/subscriptions/")]
    [InlineData(".", "/subscriptions/")]
    [InlineData("..", "/")]
    public async Task GivenAnIdThatNamesNoSubscription_WhenTheAppAsksWhetherItIsCanceled_ThenItIsUnavailable(string id,
        string path)
    {
        // Given: an id that, as a segment of the address, names no one subscription: the read goes to the list of
        // subscriptions, or to the API's root, and Paddle answers a list, canceled subscriptions in it
        using var stub = PaddleStub.Start();
        stub.Handler.Answer(HttpMethod.Get, path, HttpStatusCode.OK,
            "{\"data\":[{\"id\":\"sub_fake_0001\",\"status\":\"canceled\"}]}");

        // When
        var result = await ReadSubscriptionAsync(stub, id);

        // Then: a read changes nothing wherever it goes, and what is no subscription is never read as one, canceled
        // or not
        Assert.Equal((BillingOutcomes.Unavailable, null), (result.Outcome, result.ErrorCode));
        Assert.Equal($"GET {path}", Route(Assert.Single(stub.Requests)));
        Assert.Empty(stub.Handler.UnmatchedRequests);
    }

    [Fact]
    public async Task GivenAnIdWithCharactersOfAnAddress_WhenTheAppAsksWhetherItIsCanceled_ThenTheyAreEscaped()
    {
        // Given: an id is the app's to pass and Paddle's to know; it names one subscription, whatever it holds
        const string id = "sub fake/0001?status=canceled#x";
        const string escaped = "/subscriptions/sub%20fake%2F0001%3Fstatus%3Dcanceled%23x";
        using var stub = PaddleStub.Start();
        stub.Handler.Answer(HttpMethod.Get, escaped, HttpStatusCode.OK,
            PaddleStub.Subscription(id, PaddleSettings.StarterMonthly, 1));

        // When
        var result = await ReadSubscriptionAsync(stub, id);

        // Then: one path segment, and no query
        Assert.Equal((BillingOutcomes.Ok, SubscriptionCancellationStates.NotCanceled), (result.Outcome, result.Value));
        var request = Assert.Single(stub.Requests);
        Assert.Equal((escaped, ""), (request.Path, request.Query));
    }

    [Fact]
    public async Task GivenNoSubscriptionId_WhenTheAppAsksWhetherItIsCanceled_ThenTheArgumentIsRefused()
    {
        // Given
        using var stub = PaddleStub.Start();

        // Then: a programming error, not an answer of Paddle's
        await Assert.ThrowsAsync<ArgumentNullException>(() =>
            stub.Provider().GetSubscriptionStateAsync(null!, Token));
        Assert.Empty(stub.Requests);
    }

    [Fact]
    public async Task GivenTheCallersTokenIsCanceled_WhenTheAppAsksWhetherItIsCanceled_ThenTheCancellationIsTheCallers()
    {
        // Given: the one way a call throws
        using var stub = Subscribed();
        using var canceled = new CancellationTokenSource();
        await canceled.CancelAsync();

        // Then
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            stub.Provider().GetSubscriptionStateAsync(SubscriptionId, canceled.Token));
    }

    [Fact]
    public async Task GivenACancelPaddleRefusedAsAlreadyCanceled_WhenTheAppAsksWhetherItIsCanceled_ThenPaddleSaysSo()
    {
        // Given: what the read is for (UC-07 AF-01): a cancellation Paddle refuses, since an earlier one, whose
        // answer was lost, ended the subscription already
        using var stub = PaddleStub.Start();
        stub.Handler.Answer(HttpMethod.Post, s_subscriptionCancelPath, HttpStatusCode.BadRequest,
            PaddleStub.Error("subscription_is_canceled_action_invalid"));
        stub.Handler.Answer(HttpMethod.Get, s_subscriptionPath, HttpStatusCode.OK,
            PaddleStub.CanceledSubscription(SubscriptionId));
        var provider = stub.Provider();

        // When
        var refused = await provider.CancelSubscriptionAsync(SubscriptionId,
            SubscriptionCancellationTimings.Immediately, SubscriptionCancelKey, Token);
        var state = await provider.GetSubscriptionStateAsync(SubscriptionId, Token);

        // Then: the refusal is not read as done; Paddle's own word for the subscription is
        Assert.Equal(BillingOutcomes.Rejected, refused.Outcome);
        Assert.Equal((BillingOutcomes.Ok, SubscriptionCancellationStates.Canceled), (state.Outcome, state.Value));
        Assert.Equal(new[] { $"POST {s_subscriptionCancelPath}", $"GET {s_subscriptionPath}" }, Routes(stub));
    }

    [Fact]
    public async Task GivenStatusesTheKitQueues_WhenAnySubscriptionsStateIsRead_ThenTheStubReportsEachExactlyAsGiven()
    {
        // Given: the stub as the conformance kit programs it, with two statuses Paddle documents and one of the
        // kit's own making, each for the next read, whatever subscription it names
        using var stub = PaddleStub.Start();
        var provider = stub.Provider();
        stub.Answer(ProviderOperations.GetSubscriptionState, StubAnswer.Status("canceled"));
        stub.Answer(ProviderOperations.GetSubscriptionState, StubAnswer.Status("past_due"));
        stub.Answer(ProviderOperations.GetSubscriptionState, StubAnswer.Status("kit-status-0001"));

        // When
        var canceled = await provider.GetSubscriptionStateAsync("sub_fake_kit_0001", Token);
        var pastDue = await provider.GetSubscriptionStateAsync("sub_fake_kit_0002", Token);
        var undocumented = await provider.GetSubscriptionStateAsync("sub_fake_kit_0003", Token);

        // Then
        Assert.Equal((BillingOutcomes.Ok, SubscriptionCancellationStates.Canceled),
            (canceled.Outcome, canceled.Value));
        Assert.Equal((BillingOutcomes.Ok, SubscriptionCancellationStates.NotCanceled),
            (pastDue.Outcome, pastDue.Value));
        Assert.Equal(BillingOutcomes.Unavailable, undocumented.Outcome);
        Assert.EndsWith("does not map: kit-status-0001", Assert.Single(stub.Logs.Lines).Message);

        // And: each read is a call of the operation, answered as Paddle answers the subscription it names, and
        // each answer is used up by its one read
        Assert.Equal(
            new[]
            {
                "GET /subscriptions/sub_fake_kit_0001", "GET /subscriptions/sub_fake_kit_0002",
                "GET /subscriptions/sub_fake_kit_0003"
            }, Routes(stub));
        Assert.Equal(3, stub.Calls.Count);
        Assert.All(stub.Calls, call => Assert.Equal(new StubCall(ProviderOperations.GetSubscriptionState), call));
        Assert.Empty(stub.Handler.UnmatchedRequests);

        var again = await provider.GetSubscriptionStateAsync("sub_fake_kit_0003", Token);

        Assert.Equal(BillingOutcomes.Unavailable, again.Outcome);
        Assert.Single(stub.Handler.UnmatchedRequests);
    }

    [Fact]
    public async Task GivenAnOkAnswerTheKitQueues_WhenASubscriptionsStateIsRead_ThenItIsASubscriptionStillActive()
    {
        // Given: Ok says no status, so the stub reports a subscription that is billed as usual
        using var stub = PaddleStub.Start();
        stub.Answer(ProviderOperations.GetSubscriptionState, StubAnswer.Ok());

        // When
        var result = await stub.Provider().GetSubscriptionStateAsync("sub_fake_kit_0001", Token);

        // Then
        Assert.Equal((BillingOutcomes.Ok, SubscriptionCancellationStates.NotCanceled), (result.Outcome, result.Value));
        Assert.Equal(new StubCall(ProviderOperations.GetSubscriptionState), Assert.Single(stub.Calls));
        Assert.Empty(stub.Logs.Lines);
    }

    [Theory]
    [InlineData("active", true)]
    [InlineData("active", false)]
    [InlineData("canceled", false)]
    [InlineData("kit-status-0001", false)]
    public async Task GivenAStatusTheKitQueuesForAStateRead_WhenTheStubAnswersIt_ThenItIsThatSubscriptionInPaddlesForm(
        string status, bool scheduled)
    {
        // Given: a read as Paddle's API takes it, sent to the stub itself to see the whole of its answer, of which
        // the provider reads the status alone
        const string id = "sub_fake_kit_0001";
        var cancelsAt = new DateTimeOffset(2027, 1, 5, 10, 0, 0, TimeSpan.Zero);
        using var stub = PaddleStub.Start();
        stub.Answer(ProviderOperations.GetSubscriptionState,
            StubAnswer.Status(status, cancelsAt: scheduled ? cancelsAt : null));

        // When
        var answer = await GetFromAsync(stub, PaddleStub.SubscriptionPath(id));

        // Then: the subscription the read names, in the status exactly as given, with one item of the stub's own
        var subscription = Data(answer);
        Assert.Equal((id, status), (subscription.GetProperty("id").GetString(),
            subscription.GetProperty("status").GetString()));
        var item = Assert.Single(subscription.GetProperty("items").EnumerateArray());
        Assert.Equal((PaddleStub.SubscriptionPriceId, PaddleStub.SubscriptionQuantity),
            (item.GetProperty("price").GetProperty("id").GetString(), item.GetProperty("quantity").GetInt32()));

        // And: a cancellation the kit says is scheduled is Paddle's scheduled change, at that time, and none otherwise
        var change = subscription.GetProperty("scheduled_change");
        Assert.Equal(scheduled ? JsonValueKind.Object : JsonValueKind.Null, change.ValueKind);

        if (scheduled)
        {
            Assert.Equal(("cancel", PaddleEvents.Time(cancelsAt)),
                (change.GetProperty("action").GetString(), change.GetProperty("effective_at").GetString()));
        }
    }

    [Fact]
    public async Task GivenAStatusScheduledToCancelTheKitQueues_WhenASubscriptionsStateIsRead_ThenItIsNotCanceled()
    {
        // Given: the kit's word for a subscription canceled at the end of its period
        using var stub = PaddleStub.Start();
        stub.Answer(ProviderOperations.GetSubscriptionState,
            StubAnswer.Status("active", cancelsAt: new DateTimeOffset(2027, 1, 5, 10, 0, 0, TimeSpan.Zero)));

        // When
        var result = await stub.Provider().GetSubscriptionStateAsync("sub_fake_kit_0001", Token);

        // Then
        Assert.Equal((BillingOutcomes.Ok, SubscriptionCancellationStates.NotCanceled), (result.Outcome, result.Value));
    }

    [Fact]
    public async Task GivenEachFailureTheKitQueues_WhenASubscriptionsStateIsRead_ThenEveryOneIsUnavailable()
    {
        // Given: the kit's neutral answers, each used up by the one read
        using var stub = PaddleStub.Start();
        var provider = stub.Provider();
        StubAnswer[] answers =
        [
            StubAnswer.ClientError("kit_refused"), StubAnswer.ServerError(), StubAnswer.Timeout(),
            StubAnswer.NetworkFailure(), StubAnswer.NotWhatWasAsked()
        ];
        var results = new List<BillingResult<SubscriptionCancellationStates>>();

        // When
        foreach (var answer in answers)
        {
            stub.Answer(ProviderOperations.GetSubscriptionState, answer);
            results.Add(await provider.GetSubscriptionStateAsync($"sub_fake_kit_{results.Count:D4}", Token));
        }

        // Then: the client error too, which every other operation answers Rejected (core BR-13, FR-SU-08); the stub
        // answered it in Paddle's form, with its code, which is logged and not answered
        Assert.All(results, result =>
            Assert.Equal((BillingOutcomes.Unavailable, null), (result.Outcome, result.ErrorCode)));
        Assert.Equal("Paddle refused GET /subscriptions/{id} with 400 kit_refused", stub.Logs.Lines[0].Message);
        Assert.Equal(Enumerable.Repeat(ProviderOperations.GetSubscriptionState, 5),
            stub.Calls.Select(call => call.Operation));
        Assert.All(stub.Requests, request => Assert.Equal(HttpMethod.Get, request.Method));
        Assert.Empty(stub.Handler.UnmatchedRequests);
    }

    [Fact]
    public async Task GivenAnswersQueuedInTurnForAStateReadAndTheTwoChanges_WhenEachIsCalled_ThenEachGetsItsOwn()
    {
        // Given: the read of whether a subscription is canceled is the request a plan change and a quantity change
        // start with, so the stub tells the three apart by the answer that waits, which the kit queues just before
        // it calls
        const string id = "sub_fake_kit_0001";
        using var stub = PaddleStub.Start();
        var provider = stub.Provider();

        // When
        stub.Answer(ProviderOperations.GetSubscriptionState, StubAnswer.Status("canceled"));
        var canceled = await provider.GetSubscriptionStateAsync(id, Token);
        stub.Answer(ProviderOperations.ChangePlan, StubAnswer.Ok());
        var plan = await provider.ChangePlanAsync(id, "growth", BillingCycles.Yearly, PlanKey, Token);
        stub.Answer(ProviderOperations.GetSubscriptionState, StubAnswer.ClientError("kit_refused_read"));
        var unread = await provider.GetSubscriptionStateAsync(id, Token);
        stub.Answer(ProviderOperations.ChangeQuantity, StubAnswer.Ok());
        var seats = await provider.ChangeQuantityAsync(id, 2, QuantityKey, Token);
        stub.Answer(ProviderOperations.GetSubscriptionState, StubAnswer.Ok());
        var active = await provider.GetSubscriptionStateAsync(id, Token);

        // Then
        Assert.Equal((BillingOutcomes.Ok, SubscriptionCancellationStates.Canceled),
            (canceled.Outcome, canceled.Value));
        Assert.Equal((BillingOutcomes.Ok, true), (plan.Outcome, plan.Value));
        Assert.Equal(BillingOutcomes.Unavailable, unread.Outcome);
        Assert.Equal((BillingOutcomes.Ok, true), (seats.Outcome, seats.Value));
        Assert.Equal((BillingOutcomes.Ok, SubscriptionCancellationStates.NotCanceled), (active.Outcome, active.Value));
        Assert.Equal(
            new[]
            {
                ProviderOperations.GetSubscriptionState, ProviderOperations.ChangePlan, ProviderOperations.ChangePlan,
                ProviderOperations.GetSubscriptionState, ProviderOperations.ChangeQuantity,
                ProviderOperations.ChangeQuantity, ProviderOperations.GetSubscriptionState
            }, stub.Calls.Select(call => call.Operation));
        Assert.Empty(stub.Handler.UnmatchedRequests);
    }

    [Fact]
    public async Task GivenAnswersWaitingForAStateReadAndForOtherOperations_WhenEachIsCalled_ThenEachGetsItsOwn()
    {
        // Given: answers queued together; a transaction's requests and a subscription's cancellation are told from
        // the read of a subscription by their paths, and a quantity change's requests by its answer, which is
        // looked for first
        using var stub = PaddleStub.Start();
        var provider = stub.Provider();
        stub.Answer(ProviderOperations.GetSubscriptionState, StubAnswer.Status("paused"));
        stub.Answer(ProviderOperations.ChangeQuantity, StubAnswer.Ok());
        stub.Answer(ProviderOperations.CancelSubscription, StubAnswer.ClientError("kit_refused_cancellation"));
        stub.Answer(ProviderOperations.GetCheckoutState, StubAnswer.Status("paid"));

        // When
        var checkout = await provider.GetCheckoutStateAsync("txn_fake_kit_0001", Token);
        var cancellation = await provider.CancelSubscriptionAsync("sub_fake_kit_0001",
            SubscriptionCancellationTimings.Immediately, SubscriptionCancelKey, Token);
        var seats = await provider.ChangeQuantityAsync("sub_fake_kit_0001", 2, QuantityKey, Token);
        var state = await provider.GetSubscriptionStateAsync("sub_fake_kit_0001", Token);

        // Then
        Assert.Equal((BillingOutcomes.Ok, CheckoutStates.Paid), (checkout.Outcome, checkout.Value!.State));
        Assert.Equal((BillingOutcomes.Rejected, "kit_refused_cancellation"),
            (cancellation.Outcome, cancellation.ErrorCode));
        Assert.Equal((BillingOutcomes.Ok, true), (seats.Outcome, seats.Value));
        Assert.Equal((BillingOutcomes.Ok, SubscriptionCancellationStates.NotCanceled), (state.Outcome, state.Value));
        Assert.Equal(
            new[]
            {
                ProviderOperations.GetCheckoutState, ProviderOperations.CancelSubscription,
                ProviderOperations.ChangeQuantity, ProviderOperations.ChangeQuantity,
                ProviderOperations.GetSubscriptionState
            }, stub.Calls.Select(call => call.Operation));
        Assert.Empty(stub.Handler.UnmatchedRequests);
    }

    [Fact]
    public async Task GivenNoAnswerQueued_WhenAStateIsReadOverTheHandlersOwnAnswers_ThenItsCallIsAPlanChanges()
    {
        // Given: a test that programs Paddle's answers itself, as the package's own tests do
        using var stub = Subscribed(status: "canceled");

        // When
        var result = await ReadSubscriptionAsync(stub);

        // Then: with no answer of the kit's waiting, nothing tells the read from the one a plan change starts with,
        // and it is recorded as one's; the kit always queues an answer before a call it then looks for
        Assert.Equal((BillingOutcomes.Ok, SubscriptionCancellationStates.Canceled), (result.Outcome, result.Value));
        Assert.Equal(new StubCall(ProviderOperations.ChangePlan), Assert.Single(stub.Calls));
    }

    [Fact]
    public async Task GivenACustomer_WhenTheAppOpensThePortal_ThenASessionIsCreatedAndItsOverviewAddressIsAnswered()
    {
        // Given (UC-09, main flow): a customer Paddle opens a portal session for
        using var stub = Opening();

        // When (step 1): the app names no subscription
        var result = await stub.Provider().CreatePortalSessionAsync(CustomerId, null, Token);

        // Then (step 3, FR-PT-02): the session's general overview address, exactly as Paddle wrote it, its token
        // included
        Assert.Equal((BillingOutcomes.Ok, null), (result.Outcome, result.ErrorCode));
        Assert.True(result.Value!.IsAbsoluteUri);
        Assert.Equal(PaddleStub.PortalOverviewUrl, result.Value.OriginalString);

        // And (step 2, FR-PT-01): one request creates the session, for that customer, and names no subscription
        var request = Assert.Single(stub.Requests);
        Assert.Equal((HttpMethod.Post, s_portalPath, ""), (request.Method, request.Path, request.Query));
        Assert.Equal("/customers/ctm_fake_0001/portal-sessions", request.Path);
        Assert.Equal("{}", request.Body);
        Assert.StartsWith("application/json", request.Headers["Content-Type"]);

        // And: it carries the API key (FR-CL-12), and no key of the app's: the contract gives the operation none
        Assert.Equal($"Bearer {PaddleSettings.ApiKey}", request.Headers["Authorization"]);
        Assert.DoesNotContain(request.Headers.Keys,
            name => name.Contains("idempotency", StringComparison.OrdinalIgnoreCase));
        Assert.Empty(stub.Logs.Lines);
    }

    [Fact]
    public async Task GivenASubscriptionId_WhenTheAppOpensThePortal_ThenTheSessionNamesItAndTheOverviewIsAnswered()
    {
        // Given (main flow, with a subscription): Paddle answers the session with that subscription's own links
        // beside the general overview address
        using var stub = Opening(SubscriptionId);

        // When
        var result = await OpenPortalAsync(stub, subscriptionId: SubscriptionId);

        // Then (FR-PT-02): the general overview address still, and none of the subscription's links
        Assert.Equal(BillingOutcomes.Ok, result.Outcome);
        Assert.Equal(PaddleStub.PortalOverviewUrl, result.Value!.OriginalString);

        // And (step 2, FR-PT-01): the request names the one subscription, in subscription_ids, and nothing else
        var request = Assert.Single(stub.Requests);
        Assert.Equal((HttpMethod.Post, s_portalPath, ""), (request.Method, request.Path, request.Query));
        Assert.Equal("{\"subscription_ids\":[\"sub_fake_0001\"]}", request.Body);
        Assert.Empty(stub.Logs.Lines);
    }

    [Theory]
    [InlineData("https://customer-portal.paddle.com/cpl_fake_0001?action=overview&token=pga_fake_token_0001")]
    [InlineData("https://sandbox-customer-portal.paddle.com/cpl_fake_0001?action=overview&token=pga_fake_token_0001")]
    [InlineData("https://portal.example.com/billing/overview")]
    public async Task GivenAnOverviewAddressOfPaddles_WhenThePortalIsOpened_ThenItIsAnsweredAsPaddleWroteIt(
        string overview)
    {
        // Given: the live account's portal, the sandbox's, and a portal on a domain of the seller's
        using var stub = PaddleStub.Start();
        stub.Handler.Answer(HttpMethod.Post, s_portalPath, HttpStatusCode.Created,
            PaddleStub.PortalSession(CustomerId, overviewUrl: overview));

        // When
        var result = await OpenPortalAsync(stub);

        // Then: nothing is added to the address, and nothing taken from it
        Assert.Equal(BillingOutcomes.Ok, result.Outcome);
        Assert.Equal(overview, result.Value!.OriginalString);
    }

    [Fact]
    public async Task GivenThePortalIsOpenedTwice_WhenEachIsAnswered_ThenEachIsASessionOfItsOwn()
    {
        // Given: a portal session is temporary, and so is its address: Paddle is asked for a new one every time,
        // and the package keeps none
        const string first = $"{PaddleStub.PortalUrl}?action=overview&token=pga_fake_token_0001";
        const string second = $"{PaddleStub.PortalUrl}?action=overview&token=pga_fake_token_0002";
        using var stub = PaddleStub.Start();
        stub.Handler.Answer(HttpMethod.Post, s_portalPath, HttpStatusCode.Created,
            PaddleStub.PortalSession(CustomerId, overviewUrl: first));
        stub.Handler.Answer(HttpMethod.Post, s_portalPath, HttpStatusCode.Created,
            PaddleStub.PortalSession(CustomerId, overviewUrl: second, id: "cpls_fake_0002"));
        var provider = stub.Provider();

        // When
        var opened = await provider.CreatePortalSessionAsync(CustomerId, null, Token);
        var again = await provider.CreatePortalSessionAsync(CustomerId, null, Token);

        // Then
        Assert.Equal((first, second), (opened.Value!.OriginalString, again.Value!.OriginalString));
        Assert.Equal(new[] { $"POST {s_portalPath}", $"POST {s_portalPath}" }, Routes(stub));
    }

    [Theory]
    [InlineData(null, HttpStatusCode.NotFound, "not_found")]
    [InlineData(SubscriptionId, HttpStatusCode.NotFound, "not_found")]
    [InlineData(SubscriptionId, HttpStatusCode.BadRequest, "bad_request")]
    [InlineData(null, HttpStatusCode.Conflict, "conflict")]
    [InlineData(null, HttpStatusCode.TooManyRequests, "too_many_requests")]
    public async Task GivenAnIdPaddleDoesNotKnow_WhenThePortalIsOpened_ThenItIsRejectedWithPaddlesCode(
        string? subscriptionId, HttpStatusCode status, string code)
    {
        // Given (AF-01): a customer id or a subscription id Paddle does not know, and any other 4xx
        using var stub = PaddleStub.Start();
        stub.Handler.Answer(HttpMethod.Post, s_portalPath, status, PaddleStub.Error(code));

        // When
        var result = await OpenPortalAsync(stub, subscriptionId: subscriptionId);

        // Then (FR-CL-02): Rejected with Paddle's code, and no address
        Assert.Equal((BillingOutcomes.Rejected, code, null), (result.Outcome, result.ErrorCode, result.Value));
        Assert.Equal($"POST {s_portalPath}", Route(Assert.Single(stub.Requests)));
        Assert.Equal($"Paddle refused POST /customers/{{id}}/portal-sessions with {(int)status} {code}",
            Assert.Single(stub.Logs.Lines).Message);
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden, "forbidden")]
    [InlineData(HttpStatusCode.Unauthorized, "authentication_malformed")]
    public async Task GivenAKeyWithoutThePortalPermission_WhenThePortalIsOpened_ThenItIsRejectedWithPaddlesCode(
        HttpStatusCode status, string code)
    {
        // Given (AF-02): a key that may not write customer portal sessions, or one Paddle does not take at all
        using var stub = PaddleStub.Start();
        stub.Handler.Answer(HttpMethod.Post, s_portalPath, status, PaddleStub.Error(code, "authentication"));

        // When
        var result = await OpenPortalAsync(stub);

        // Then (FR-CL-02)
        Assert.Equal((BillingOutcomes.Rejected, code, null), (result.Outcome, result.ErrorCode, result.Value));
        Assert.Single(stub.Requests);
        Assert.Equal($"Paddle refused POST /customers/{{id}}/portal-sessions with {(int)status} {code}",
            Assert.Single(stub.Logs.Lines).Message);
    }

    [Fact]
    public async Task GivenARefusalWithoutAnErrorCode_WhenThePortalIsOpened_ThenItIsRejectedWithNoCode()
    {
        // Given: a 4xx that is not Paddle's JSON
        using var stub = PaddleStub.Start();
        stub.Handler.Answer(HttpMethod.Post, s_portalPath, HttpStatusCode.BadRequest, "Bad Request", "text/plain");

        // When
        var result = await OpenPortalAsync(stub);

        // Then (FR-CL-02)
        Assert.Equal((BillingOutcomes.Rejected, null, null), (result.Outcome, result.ErrorCode, result.Value));
        Assert.Equal("Paddle refused POST /customers/{id}/portal-sessions with 400 and no error code",
            Assert.Single(stub.Logs.Lines).Message);
    }

    [Theory]
    [InlineData("")]
    [InlineData("<html>Maintenance</html>")]
    [InlineData("{\"data\":null}")]
    [InlineData("{\"data\":{\"id\":\"cpls_fake_0001\",\"customer_id\":\"ctm_fake_0001\"}}")]
    [InlineData("{\"data\":{\"id\":\"cpls_fake_0001\",\"urls\":{\"general\":{},\"subscriptions\":[]}}}")]
    [InlineData("{\"data\":{\"id\":\"cpls_fake_0001\",\"urls\":{\"general\":{\"overview\":null}}}}")]
    [InlineData("{\"data\":{\"id\":\"cpls_fake_0001\",\"urls\":{\"general\":{\"overview\":\"\"}}}}")]
    public async Task GivenASessionWithoutAnOverviewAddress_WhenThePortalIsOpened_ThenItIsUnavailable(string answer)
    {
        // Given (AF-03): a 2xx in which Paddle gives no general overview address
        using var stub = PaddleStub.Start();
        stub.Handler.Answer(HttpMethod.Post, s_portalPath, HttpStatusCode.Created, answer);

        // When
        var result = await OpenPortalAsync(stub);

        // Then (FR-CL-06): no address is made up, and what the answer held is not logged
        Assert.Equal((BillingOutcomes.Unavailable, null, null), (result.Outcome, result.ErrorCode, result.Value));
        Assert.Equal("Paddle answered POST /customers/{id}/portal-sessions with 201, but not what was asked",
            Assert.Single(stub.Logs.Lines).Message);
    }

    [Fact]
    public async Task GivenASessionWithASubscriptionsLinksAlone_WhenThePortalIsOpened_ThenNoneStandsInForTheOverview()
    {
        // Given (AF-03): the subscription the app named has its links, and the session no general overview address
        using var stub = PaddleStub.Start();
        stub.Handler.Answer(HttpMethod.Post, s_portalPath, HttpStatusCode.Created,
            "{\"data\":{\"id\":\"cpls_fake_0001\",\"customer_id\":\"ctm_fake_0001\",\"urls\":{\"general\":{}," +
            "\"subscriptions\":[{\"id\":\"sub_fake_0001\"," +
            $"\"cancel_subscription\":\"{PaddleStub.PortalUrl}?action=cancel_subscription\"," +
            $"\"update_subscription_payment_method\":\"{PaddleStub.PortalUrl}?action=update\"," +
            $"\"view_subscription\":\"{PaddleStub.PortalUrl}?action=view_subscription\"}}]}}}}}}");

        // When
        var result = await OpenPortalAsync(stub, subscriptionId: SubscriptionId);

        // Then (FR-PT-02): the overview address is the one address answered; another is never answered in its place
        Assert.Equal((BillingOutcomes.Unavailable, null), (result.Outcome, result.Value));
    }

    [Fact]
    public async Task GivenPaddleFails_WhenThePortalIsOpened_ThenItIsUnavailableAndLoggedByPathTemplate()
    {
        // Given (AF-04): Paddle fails, times out or cannot be reached
        using var failing = PaddleStub.Start();
        failing.Handler.Answer(HttpMethod.Post, s_portalPath, HttpStatusCode.ServiceUnavailable);
        using var timingOut = PaddleStub.Start();
        timingOut.Handler.AnswerTimeout(HttpMethod.Post, s_portalPath);
        using var unreachable = PaddleStub.Start();
        unreachable.Handler.AnswerNetworkFailure(HttpMethod.Post, s_portalPath);

        // When
        var failed = await OpenPortalAsync(failing);
        var timedOut = await OpenPortalAsync(timingOut, subscriptionId: SubscriptionId);
        var unreached = await OpenPortalAsync(unreachable);

        // Then (FR-CL-03 – FR-CL-05)
        Assert.Equal((BillingOutcomes.Unavailable, null, null), (failed.Outcome, failed.ErrorCode, failed.Value));
        Assert.Equal(BillingOutcomes.Unavailable, timedOut.Outcome);
        Assert.Equal(BillingOutcomes.Unavailable, unreached.Outcome);
        Assert.Equal("Paddle failed POST /customers/{id}/portal-sessions with 503",
            Assert.Single(failing.Logs.Lines).Message);
        Assert.Equal("Paddle timed out on POST /customers/{id}/portal-sessions",
            Assert.Single(timingOut.Logs.Lines).Message);
        Assert.Equal("Paddle was unreachable on POST /customers/{id}/portal-sessions",
            Assert.Single(unreachable.Logs.Lines).Message);
        Assert.All(new[] { failing, timingOut, unreachable },
            stub => Assert.Equal($"POST {s_portalPath}", Route(Assert.Single(stub.Requests))));
    }

    [Theory]
    [InlineData("", null)]
    [InlineData(".", null)]
    [InlineData("..", null)]
    [InlineData("", SubscriptionId)]
    [InlineData(".", SubscriptionId)]
    [InlineData("..", SubscriptionId)]
    public async Task GivenAnIdThatNamesNoCustomer_WhenThePortalIsOpened_ThenItIsRejectedWithoutCallingPaddle(
        string id, string? subscriptionId)
    {
        // Given: an id that, as a segment of the address, would not name one customer: the request would go to
        // /customers//portal-sessions (""), to /customers/portal-sessions ("."), which is no customer's of that id,
        // or to /portal-sessions (".."), which is not even under the customers. No request that creates something
        // is sent there
        using var stub = PaddleStub.Start();

        // When
        var result = await OpenPortalAsync(stub, id, subscriptionId);

        // Then: refused as no customer's id, with no code, since none is Paddle's and the core has none for an id
        Assert.Equal((BillingOutcomes.Rejected, null, null), (result.Outcome, result.ErrorCode, result.Value));
        Assert.Empty(stub.Requests);
        Assert.Empty(stub.Logs.Lines);
    }

    [Theory]
    [InlineData("...")]
    [InlineData(".ctm")]
    [InlineData("%2E%2E")]
    [InlineData(" ")]
    [InlineData("portal-sessions")]
    public async Task GivenAnIdThatOnlyLooksLikeADotSegment_WhenThePortalIsOpened_ThenPaddleIsAsked(string id)
    {
        // Given: an id that stays one segment of the address is Paddle's to know or not
        var path = PaddleStub.PortalSessionsPath(id);
        using var stub = PaddleStub.Start();
        stub.Handler.Answer(HttpMethod.Post, path, HttpStatusCode.NotFound, PaddleStub.Error("not_found"));

        // When
        var result = await OpenPortalAsync(stub, id);

        // Then
        Assert.Equal((BillingOutcomes.Rejected, "not_found"), (result.Outcome, result.ErrorCode));
        Assert.Equal($"POST {path}", Route(Assert.Single(stub.Requests)));
    }

    [Fact]
    public async Task GivenACustomerIdWithCharactersOfAnAddress_WhenThePortalIsOpened_ThenTheyAreEscaped()
    {
        // Given: an id names one customer, whatever it holds
        const string id = "ctm fake/0001?status=active#x";
        const string escaped = "/customers/ctm%20fake%2F0001%3Fstatus%3Dactive%23x/portal-sessions";
        using var stub = PaddleStub.Start();
        stub.Handler.Answer(HttpMethod.Post, escaped, HttpStatusCode.Created, PaddleStub.PortalSession(id));

        // When
        var result = await OpenPortalAsync(stub, id);

        // Then: one path segment before /portal-sessions, and no query
        Assert.Equal(BillingOutcomes.Ok, result.Outcome);
        var request = Assert.Single(stub.Requests);
        Assert.Equal((escaped, ""), (request.Path, request.Query));
    }

    [Theory]
    [InlineData("")]
    [InlineData(".")]
    [InlineData("..")]
    [InlineData(" ")]
    [InlineData("sub fake/0001?status=active#x\"")]
    public async Task GivenASubscriptionIdOfAnyText_WhenThePortalIsOpened_ThenItIsSentAsGivenAndPaddleAnswersForIt(
        string subscriptionId)
    {
        // Given (AF-01): a subscription id is sent in the body, where no text changes where the request goes: an
        // id that names no subscription is Paddle's to refuse, as one it does not know is
        using var stub = PaddleStub.Start();
        stub.Handler.Answer(HttpMethod.Post, s_portalPath, HttpStatusCode.BadRequest,
            PaddleStub.Error("bad_request"));

        // When
        var result = await OpenPortalAsync(stub, subscriptionId: subscriptionId);

        // Then: the one id, exactly as the app gave it, and Paddle's refusal as the answer
        Assert.Equal((BillingOutcomes.Rejected, "bad_request"), (result.Outcome, result.ErrorCode));
        var request = Assert.Single(stub.Requests);
        Assert.Equal((s_portalPath, ""), (request.Path, request.Query));
        Assert.Equal(subscriptionId,
            Assert.Single(Body(request).GetProperty("subscription_ids").EnumerateArray()).GetString());
    }

    [Fact]
    public async Task GivenNoCustomerId_WhenThePortalIsOpened_ThenTheArgumentIsRefused()
    {
        // Given
        using var stub = PaddleStub.Start();

        // Then: a programming error, not an answer of Paddle's
        await Assert.ThrowsAsync<ArgumentNullException>(() =>
            stub.Provider().CreatePortalSessionAsync(null!, SubscriptionId, Token));
        Assert.Empty(stub.Requests);
    }

    [Fact]
    public async Task GivenTheCallersTokenIsCanceled_WhenThePortalIsOpened_ThenTheCancellationIsTheCallers()
    {
        // Given: the one way a call throws
        using var stub = Opening();
        using var canceled = new CancellationTokenSource();
        await canceled.CancelAsync();

        // Then
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            stub.Provider().CreatePortalSessionAsync(CustomerId, null, canceled.Token));
    }

    [Fact]
    public async Task GivenAnOkAnswerTheKitQueues_WhenAnyCustomersPortalIsOpened_ThenTheStubAnswersItsAddress()
    {
        // Given: the stub as the conformance kit programs it: the next portal session is accepted, whatever
        // customer it is for, and the kit names no subscription
        using var stub = PaddleStub.Start();
        var provider = stub.Provider();
        stub.Answer(ProviderOperations.CreatePortalSession, StubAnswer.Ok());

        // When
        var result = await provider.CreatePortalSessionAsync("ctm_fake_kit_0001", null, Token);

        // Then: the portal's address, absolute, as the kit's portal check asks
        Assert.Equal(BillingOutcomes.Ok, result.Outcome);
        Assert.True(result.Value!.IsAbsoluteUri);
        Assert.Equal(PaddleStub.PortalOverviewUrl, result.Value.OriginalString);
        Assert.Equal(new[] { "POST /customers/ctm_fake_kit_0001/portal-sessions" }, Routes(stub));

        // And: the request is one call of the operation, with nothing of a checkout's, and the answer is used up
        Assert.Equal(new StubCall(ProviderOperations.CreatePortalSession), Assert.Single(stub.Calls));
        Assert.Empty(stub.Handler.UnmatchedRequests);
        Assert.Empty(stub.Logs.Lines);

        var again = await provider.CreatePortalSessionAsync("ctm_fake_kit_0001", null, Token);

        Assert.Equal(BillingOutcomes.Unavailable, again.Outcome);
        Assert.Single(stub.Handler.UnmatchedRequests);
    }

    [Theory]
    [InlineData("", "")]
    [InlineData("{}", "")]
    [InlineData("not json", "")]
    [InlineData("{\"subscription_ids\":null}", "")]
    [InlineData("{\"subscription_ids\":[]}", "")]
    [InlineData("{\"subscription_ids\":[\"sub_fake_kit_0001\"]}", "sub_fake_kit_0001")]
    [InlineData("{\"subscription_ids\":[\"sub_fake_kit_0001\",\"sub_fake_kit_0002\"]}",
        "sub_fake_kit_0001 sub_fake_kit_0002")]
    public async Task GivenAnOkAnswerTheKitQueuesForAPortalSession_WhenTheStubAnswersIt_ThenItIsASessionInPaddlesForm(
        string body, string named)
    {
        var subscriptionIds = named.Split(' ', StringSplitOptions.RemoveEmptyEntries);

        // Given: a request as Paddle's API takes it, sent to the stub itself to see the whole of its answer, of
        // which the provider reads the general overview address alone
        const string id = "ctm_fake_kit_0001";
        using var stub = PaddleStub.Start();
        stub.Answer(ProviderOperations.CreatePortalSession, StubAnswer.Ok());

        // When
        var answer = await PostToAsync(stub, PaddleStub.PortalSessionsPath(id), body);

        // Then: a session of the customer the request names, with the general overview address
        var session = Data(answer);
        Assert.StartsWith("cpls_fake_stub_", session.GetProperty("id").GetString());
        Assert.Equal(id, session.GetProperty("customer_id").GetString());
        Assert.Equal(PaddleStub.PortalOverviewUrl,
            session.GetProperty("urls").GetProperty("general").GetProperty("overview").GetString());

        // And: the links of each subscription the request named, and of no other
        var subscriptions = session.GetProperty("urls").GetProperty("subscriptions").EnumerateArray().ToList();
        Assert.Equal(subscriptionIds, subscriptions.Select(subscription => subscription.GetProperty("id").GetString()));
        Assert.All(subscriptions, subscription =>
        {
            var named = subscription.GetProperty("id").GetString();

            foreach (var link in new[]
                     {
                         "cancel_subscription", "update_subscription_payment_method", "view_subscription"
                     })
            {
                Assert.Equal(
                    $"{PaddleStub.PortalUrl}?action={link}&subscription_id={named}&token={PaddleStub.PortalToken}",
                    subscription.GetProperty(link).GetString());
            }
        });
    }

    [Fact]
    public async Task GivenEachFailureTheKitQueues_WhenAPortalIsOpened_ThenItsRequestFailsInPaddlesForm()
    {
        // Given: the kit's neutral answers, each used up by the one request a portal session makes
        using var stub = PaddleStub.Start();
        var provider = stub.Provider();
        StubAnswer[] answers =
        [
            StubAnswer.ClientError("kit_refused"), StubAnswer.ServerError(), StubAnswer.Timeout(),
            StubAnswer.NetworkFailure(), StubAnswer.NotWhatWasAsked()
        ];
        var results = new List<BillingResult<Uri>>();

        // When
        foreach (var answer in answers)
        {
            stub.Answer(ProviderOperations.CreatePortalSession, answer);
            results.Add(await provider.CreatePortalSessionAsync($"ctm_fake_kit_{results.Count:D4}", null, Token));
        }

        // Then
        Assert.Equal((BillingOutcomes.Rejected, "kit_refused"), (results[0].Outcome, results[0].ErrorCode));
        Assert.All(results.Skip(1), result => Assert.Equal(BillingOutcomes.Unavailable, result.Outcome));
        Assert.All(results, result => Assert.Null(result.Value));
        Assert.Equal(5, stub.Calls.Count);
        Assert.All(stub.Calls, call => Assert.Equal(new StubCall(ProviderOperations.CreatePortalSession), call));
        Assert.All(stub.Requests, request => Assert.Equal(HttpMethod.Post, request.Method));
        Assert.Empty(stub.Handler.UnmatchedRequests);
    }

    [Fact]
    public async Task GivenAnswersQueuedForAPortalSessionAndACheckoutWithAnEmail_WhenEachIsCalled_ThenEachGetsItsOwn()
    {
        // Given: a checkout with an email looks for its customer, and creates it, under /customers; a portal
        // session is created under one customer's id, and is told from both by its path
        using var stub = PaddleStub.Start();
        var provider = stub.Provider();
        stub.Answer(ProviderOperations.CreatePortalSession, StubAnswer.ClientError("kit_refused_portal"));
        stub.Answer(ProviderOperations.CreateCheckout, StubAnswer.Ok());
        stub.Answer(ProviderOperations.CancelSubscription, StubAnswer.Ok());

        // When
        var checkout = await provider.CreateCheckoutAsync(Plan(email: Email), Key, Token);
        var canceled = await provider.CancelSubscriptionAsync("sub_fake_kit_0001",
            SubscriptionCancellationTimings.Immediately, SubscriptionCancelKey, Token);
        var portal = await provider.CreatePortalSessionAsync("ctm_fake_kit_0001", "sub_fake_kit_0001", Token);

        // Then
        Assert.Equal(BillingOutcomes.Ok, checkout.Outcome);
        Assert.Equal((BillingOutcomes.Ok, true), (canceled.Outcome, canceled.Value));
        Assert.Equal((BillingOutcomes.Rejected, "kit_refused_portal"), (portal.Outcome, portal.ErrorCode));
        Assert.Equal(
            new[]
            {
                ProviderOperations.CreateCheckout, ProviderOperations.CreateCheckout,
                ProviderOperations.CreateCheckout, ProviderOperations.CancelSubscription,
                ProviderOperations.CreatePortalSession
            }, stub.Calls.Select(call => call.Operation));
        Assert.Empty(stub.Handler.UnmatchedRequests);
    }

    [Fact]
    public async Task GivenNoAnswerQueued_WhenAPortalIsOpenedOverTheHandlersOwnAnswers_ThenItsCallIsRecorded()
    {
        // Given: a test that programs Paddle's answers itself, as the package's own tests do
        using var stub = Opening(SubscriptionId);

        // When
        await OpenPortalAsync(stub, subscriptionId: SubscriptionId);

        // Then: the request's path alone says it is a portal session's, so its call is recorded whatever waits
        Assert.Equal(new StubCall(ProviderOperations.CreatePortalSession), Assert.Single(stub.Calls));
    }

    [Theory]
    [InlineData("GET", "/customers/ctm_fake_kit_0001/portal-sessions")]
    [InlineData("PATCH", "/customers/ctm_fake_kit_0001/portal-sessions")]
    [InlineData("POST", "/customers//portal-sessions")]
    [InlineData("POST", "/customers/portal-sessions")]
    [InlineData("POST", "/portal-sessions")]
    [InlineData("POST", "/customers/ctm_fake_kit_0001/portal-sessions/cpls_fake_0001")]
    [InlineData("POST", "/customers/ctm_fake_kit_0001/sub/portal-sessions")]
    [InlineData("POST", "/subscriptions/sub_fake_kit_0001/portal-sessions")]
    public async Task GivenARequestThatOnlyResemblesAPortalSessions_WhenTheStubReceivesIt_ThenNoCallIsRecorded(
        string method, string path)
    {
        // Given: requests the provider never makes, sent to the stub itself while an answer for a portal session
        // waits: only the creation of a session under one customer's id is the operation's
        using var stub = PaddleStub.Start();
        stub.Answer(ProviderOperations.CreatePortalSession, StubAnswer.Ok());

        // When
        await SendToAsync(stub, new HttpMethod(method), path, new StringContent("{}"));

        // Then: no call of any operation, and the answer still waits for the request that is one
        Assert.Empty(stub.Calls);
        Assert.Single(stub.Handler.UnmatchedRequests);

        var result = await stub.Provider().CreatePortalSessionAsync("ctm_fake_kit_0001", null, Token);

        Assert.Equal(BillingOutcomes.Ok, result.Outcome);
    }

    [Fact]
    public async Task GivenThePriceMap_WhenTheAppReadsThePrices_ThenEachIsAnsweredUnderItsPlanAndCycleOrItsProduct()
    {
        // Given: Paddle lists the price of every id the settings map
        using var stub = Listing(
            PaddleStub.PriceEntity(PaddleSettings.Ebook, "1900", "EUR", null),
            PaddleStub.PriceEntity(PaddleSettings.ScaleYearly, "990000", interval: "year"),
            PaddleStub.PriceEntity(PaddleSettings.ScaleMonthly, "99000"),
            PaddleStub.PriceEntity(PaddleSettings.GrowthYearly, "490000", interval: "year"),
            PaddleStub.PriceEntity(PaddleSettings.GrowthMonthly, "49000"),
            PaddleStub.PriceEntity(PaddleSettings.StarterYearly, "29000", interval: "year"),
            PaddleStub.PriceEntity(PaddleSettings.StarterMonthly));

        // When
        var result = await stub.Provider().GetPricesAsync(Token);

        // Then (UC-10, FR-PR-02, FR-PR-04): a price for every plan and cycle and for the one-off product, which has
        // no cycle, each with one amount in minor units and its currency
        Assert.Equal((BillingOutcomes.Ok, null), (result.Outcome, result.ErrorCode));
        Assert.Equal(
            new[]
            {
                Priced("ebook", null, 1900, "EUR"), Priced("scale", BillingCycles.Yearly, 990000),
                Priced("scale", BillingCycles.Monthly, 99000), Priced("growth", BillingCycles.Yearly, 490000),
                Priced("growth", BillingCycles.Monthly, 49000), Priced("starter", BillingCycles.Yearly, 29000),
                Priced("starter", BillingCycles.Monthly, 2900)
            }, result.Value);

        // And (FR-PR-01): one listing, filtered by the seven ids of the map and no other
        var request = Assert.Single(stub.Requests);
        Assert.Equal((HttpMethod.Get, PaddleStub.PricesPath, null), (request.Method, request.Path, request.Body));
        Assert.Equal(
            new[]
            {
                PaddleSettings.StarterMonthly, PaddleSettings.StarterYearly, PaddleSettings.GrowthMonthly,
                PaddleSettings.GrowthYearly, PaddleSettings.ScaleMonthly, PaddleSettings.ScaleYearly,
                PaddleSettings.Ebook
            }, IdsAsked(request));
        Assert.Equal($"Bearer {PaddleSettings.ApiKey}", request.Headers["Authorization"]);
        Assert.Empty(stub.Logs.Lines);
    }

    [Fact]
    public async Task GivenAnotherPriceMap_WhenTheAppReadsThePrices_ThenItIsThatMapsIdsPaddleIsAskedFor()
    {
        // Given: an app that sells one plan and one product
        var settings = PaddleSettings.Valid();
        settings[PaddleSettings.PriceIdsName] = "Team:pri_fake_team_monthly:pri_fake_team_yearly,Guide:pri_fake_guide";
        using var stub = Listing(
            PaddleStub.PriceEntity("pri_fake_guide", "500", "GBP", null),
            PaddleStub.PriceEntity("pri_fake_team_yearly", "120000", "GBP", "year"),
            PaddleStub.PriceEntity("pri_fake_team_monthly", "12000", "GBP"));

        // When
        var result = await stub.Provider(settings).GetPricesAsync(Token);

        // Then: under the app's codes, as the map holds them
        Assert.Equal(
            new[]
            {
                Priced("guide", null, 500, "GBP"), Priced("team", BillingCycles.Yearly, 120000, "GBP"),
                Priced("team", BillingCycles.Monthly, 12000, "GBP")
            }, result.Value);
        Assert.Equal(new[] { "pri_fake_team_monthly", "pri_fake_team_yearly", "pri_fake_guide" },
            IdsAsked(Assert.Single(stub.Requests)));
    }

    [Fact]
    public async Task GivenPricesOverTwoPages_WhenTheAppReadsThem_ThenBothPagesAreReadAndAnsweredAsOneList()
    {
        // Given: Paddle answers the listing in two pages
        using var stub = PaddleStub.Start();
        stub.Handler.Answer(HttpMethod.Get, PaddleStub.PricesPath, HttpStatusCode.OK, PaddleStub.PricePage(
        [
            PaddleStub.PriceEntity(PaddleSettings.Ebook, interval: null),
            PaddleStub.PriceEntity(PaddleSettings.GrowthMonthly, "49000")
        ], true));
        stub.Handler.Answer(HttpMethod.Get, PaddleStub.PricesPath, HttpStatusCode.OK, PaddleStub.PricePage(
            [PaddleStub.PriceEntity(PaddleSettings.StarterMonthly)]));

        // When
        var result = await stub.Provider().GetPricesAsync(Token);

        // Then (UC-10 step 2, FR-PR-01): page by page, the second asked for after the last price of the first
        Assert.Equal(
            new[]
            {
                Priced("ebook", null, 2900), Priced("growth", BillingCycles.Monthly, 49000),
                Priced("starter", BillingCycles.Monthly, 2900)
            }, result.Value);
        Assert.Equal(2, stub.Requests.Count);
        Assert.DoesNotContain("after=", stub.Requests[0].Query);
        Assert.EndsWith($"&after={PaddleSettings.GrowthMonthly}", stub.Requests[1].Query);
        Assert.Equal(IdsAsked(stub.Requests[0]), IdsAsked(stub.Requests[1]));
    }

    [Fact]
    public async Task GivenPaddleListsAPriceThatIsNotInTheMap_WhenTheAppReadsThePrices_ThenItIsLeftOut()
    {
        // Given: the growth plan's two prices, and one the settings do not map
        using var stub = Listing(
            PaddleStub.PriceEntity(PaddleSettings.GrowthMonthly, "4900"),
            PaddleStub.PriceEntity(PaddleSettings.GrowthYearly, "49000", interval: "year"),
            PaddleStub.PriceEntity("pri_fake_not_ours", "1"));

        // When
        var result = await stub.Provider().GetPricesAsync(Token);

        // Then (UC-10 AF-01, FR-PR-03): the two of the map, and no price under a code that is a guess
        Assert.Equal(BillingOutcomes.Ok, result.Outcome);
        Assert.Equal(
            new[] { Priced("growth", BillingCycles.Monthly, 4900), Priced("growth", BillingCycles.Yearly, 49000) },
            result.Value);
    }

    [Theory]
    [InlineData("{\"unit_price\":{\"amount\":\"2900\",\"currency_code\":\"USD\"}}")]
    [InlineData("{\"id\":\"pri_fake_starter_monthly\",\"unit_price\":{\"currency_code\":\"USD\"}}")]
    [InlineData("{\"id\":\"pri_fake_starter_monthly\",\"unit_price\":{\"amount\":\"2900\"}}")]
    [InlineData("{\"id\":\"pri_fake_starter_monthly\"}")]
    public async Task GivenAListedPriceWithoutAnIdAnAmountOrACurrency_WhenTheAppReadsThePrices_ThenItIsUnavailable(
        string price)
    {
        // Given: a price that reads, and one that lacks its id, its amount or its currency
        using var stub = PaddleStub.Start();
        stub.Handler.Answer(HttpMethod.Get, PaddleStub.PricesPath, HttpStatusCode.OK,
            "{\"data\":[{\"id\":\"pri_fake_ebook\",\"unit_price\":{\"amount\":\"1900\",\"currency_code\":\"USD\"}}," +
            $"{price}]}}");

        // When
        var result = await stub.Provider().GetPricesAsync(Token);

        // Then (UC-10 AF-02, FR-PR-05): no list short of a price, and it is logged by the path alone
        Assert.Equal((BillingOutcomes.Unavailable, null, null), (result.Outcome, result.ErrorCode, result.Value));
        Assert.Equal("Paddle answered GET /prices with 200, but not what was asked",
            Assert.Single(stub.Logs.Lines).Message);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, "authentication_malformed")]
    [InlineData(HttpStatusCode.Forbidden, "forbidden")]
    [InlineData(HttpStatusCode.Forbidden, "invalid_token")]
    public async Task GivenPaddleRefusesTheApiKey_WhenTheAppReadsThePrices_ThenItIsRejectedWithPaddlesCode(
        HttpStatusCode status, string code)
    {
        // Given: a key Paddle does not take, or one without the permission to read prices
        using var stub = PaddleStub.Start();
        stub.Handler.Answer(HttpMethod.Get, PaddleStub.PricesPath, status, PaddleStub.Error(code, "authentication"));

        // When
        var result = await stub.Provider().GetPricesAsync(Token);

        // Then (UC-10 AF-03, FR-CL-02)
        Assert.Equal((BillingOutcomes.Rejected, code, null), (result.Outcome, result.ErrorCode, result.Value));
        Assert.Single(stub.Requests);
    }

    [Fact]
    public async Task GivenARefusalWithoutAnErrorCode_WhenTheAppReadsThePrices_ThenItIsRejectedWithNoCode()
    {
        // Given
        using var stub = PaddleStub.Start();
        stub.Handler.Answer(HttpMethod.Get, PaddleStub.PricesPath, HttpStatusCode.BadRequest, "Bad Request",
            "text/plain");

        // When
        var result = await stub.Provider().GetPricesAsync(Token);

        // Then (FR-CL-02)
        Assert.Equal((BillingOutcomes.Rejected, null), (result.Outcome, result.ErrorCode));
    }

    [Fact]
    public async Task GivenPaddleFailsTimesOutOrCannotBeReached_WhenTheAppReadsThePrices_ThenItIsUnavailable()
    {
        // Given: each on the listing's one request
        using var failing = PaddleStub.Start();
        failing.Handler.Answer(HttpMethod.Get, PaddleStub.PricesPath, HttpStatusCode.InternalServerError,
            PaddleStub.Error("internal_error", "api_error"));
        using var timingOut = PaddleStub.Start();
        timingOut.Handler.AnswerTimeout(HttpMethod.Get, PaddleStub.PricesPath);
        using var unreachable = PaddleStub.Start();
        unreachable.Handler.AnswerNetworkFailure(HttpMethod.Get, PaddleStub.PricesPath);

        // When
        var results = new[]
        {
            await failing.Provider().GetPricesAsync(Token), await timingOut.Provider().GetPricesAsync(Token),
            await unreachable.Provider().GetPricesAsync(Token)
        };

        // Then (UC-10 AF-04, FR-CL-03 – FR-CL-05, FR-CL-07): nothing thrown, and each logged by the path alone
        Assert.All(results, result =>
            Assert.Equal((BillingOutcomes.Unavailable, null, null), (result.Outcome, result.ErrorCode, result.Value)));
        Assert.Equal("Paddle failed GET /prices with 500", Assert.Single(failing.Logs.Lines).Message);
        Assert.Equal("Paddle timed out on GET /prices", Assert.Single(timingOut.Logs.Lines).Message);
        Assert.Equal("Paddle was unreachable on GET /prices", Assert.Single(unreachable.Logs.Lines).Message);
    }

    [Fact]
    public async Task GivenPaddleFailsOnALaterPage_WhenTheAppReadsThePrices_ThenItIsUnavailableWithNoPriceAnswered()
    {
        // Given: a first page that reads, and a second that Paddle fails
        using var stub = PaddleStub.Start();
        stub.Handler.Answer(HttpMethod.Get, PaddleStub.PricesPath, HttpStatusCode.OK,
            PaddleStub.PricePage([PaddleStub.PriceEntity(PaddleSettings.Ebook, interval: null)], true));
        stub.Handler.Answer(HttpMethod.Get, PaddleStub.PricesPath, HttpStatusCode.ServiceUnavailable);

        // When
        var result = await stub.Provider().GetPricesAsync(Token);

        // Then (UC-10 AF-04: on any page)
        Assert.Equal((BillingOutcomes.Unavailable, null), (result.Outcome, result.Value));
        Assert.Equal(2, stub.Requests.Count);
        Assert.Equal("Paddle failed GET /prices with 503", Assert.Single(stub.Logs.Lines).Message);
    }

    [Fact]
    public async Task GivenAPriceMapWithNoEntry_WhenTheAppReadsThePrices_ThenItIsOkWithNoneAndPaddleIsNotCalled()
    {
        // Given: options an app built itself around a map that holds nothing, which registration accepts
        using var stub = PaddleStub.Start();
        var services = new ServiceCollection();
        services.AddLogging(logging => logging.AddProvider(stub.Logs));
        services.AddPaddleBilling(PaddleSettings.Options(priceIds: ""));
        services.AddHttpClient(PaddleBillingRegistration.HttpClientName)
            .ConfigurePrimaryHttpMessageHandler(() => stub.Transport);
        await using var built = services.BuildServiceProvider();

        // When
        var result = await built.GetRequiredService<IBillingProvider>().GetPricesAsync(Token);

        // Then: no price to read, and never a listing of every price of the account
        Assert.Equal(BillingOutcomes.Ok, result.Outcome);
        Assert.Empty(result.Value!);
        Assert.Empty(stub.Requests);
    }

    [Fact]
    public async Task GivenTheCallersTokenIsCanceled_WhenTheAppReadsThePrices_ThenTheCancellationIsTheCallers()
    {
        // Given: the one way a call throws
        using var stub = Listing(PaddleStub.PriceEntity(PaddleSettings.Ebook, interval: null));
        using var canceled = new CancellationTokenSource();
        await canceled.CancelAsync();

        // Then
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => stub.Provider().GetPricesAsync(canceled.Token));
    }

    [Fact]
    public async Task GivenAnOkAnswerTheKitQueues_WhenThePricesAreRead_ThenTheStubListsAPriceForEveryIdOfTheMap()
    {
        // Given: the stub as the conformance kit programs it: the next read of the prices lists them
        using var stub = PaddleStub.Start();
        var provider = stub.Provider();
        stub.Answer(ProviderOperations.GetPrices, StubAnswer.Ok());

        // When
        var result = await provider.GetPricesAsync(Token);

        // Then: one price for each plan and cycle and for the product of the map the provider was registered with,
        // each with an amount in the one currency the fixture declares, as the kit's price checks ask
        Assert.Equal(BillingOutcomes.Ok, result.Outcome);
        Assert.Equal(
            new[]
            {
                Priced("starter", BillingCycles.Monthly, 2900), Priced("starter", BillingCycles.Yearly, 2900),
                Priced("growth", BillingCycles.Monthly, 2900), Priced("growth", BillingCycles.Yearly, 2900),
                Priced("scale", BillingCycles.Monthly, 2900), Priced("scale", BillingCycles.Yearly, 2900),
                Priced("ebook", null, 2900)
            }, result.Value);
        Assert.Equal((PaddleStub.PriceMinorUnits, PaddleStub.PriceCurrency), ("2900", "USD"));

        // And: the request is one call of the operation, with nothing of a checkout's, and the answer is used up
        Assert.Equal(new StubCall(ProviderOperations.GetPrices), Assert.Single(stub.Calls));
        Assert.Empty(stub.Handler.UnmatchedRequests);
        Assert.Empty(stub.Logs.Lines);

        var again = await provider.GetPricesAsync(Token);

        Assert.Equal(BillingOutcomes.Unavailable, again.Outcome);
        Assert.Single(stub.Handler.UnmatchedRequests);
    }

    [Fact]
    public async Task GivenAnOkAnswerTheKitQueuesForThePrices_WhenTheStubAnswersIt_ThenItIsAPageOfPricesInPaddlesForm()
    {
        // Given: a listing as Paddle's API takes it, sent to the stub itself to see the whole of its answer, of
        // which the provider reads each price's id and unit_price, and whether another page follows
        using var stub = PaddleStub.Start();
        stub.Answer(ProviderOperations.GetPrices, StubAnswer.Ok());

        // When: for two prices of the map and one the stub's account does not have
        var answer = await GetFromAsync(stub,
            $"/prices?id={PaddleSettings.StarterYearly},pri_fake_unknown,{PaddleSettings.Ebook}&per_page=50");

        // Then: the prices asked for that the map holds, in the map's order, as Paddle writes a price
        using var page = JsonDocument.Parse(answer);
        var listed = page.RootElement.GetProperty("data").EnumerateArray().ToList();
        Assert.Equal(new[] { PaddleSettings.StarterYearly, PaddleSettings.Ebook },
            listed.Select(price => price.GetProperty("id").GetString()));
        Assert.All(listed, price =>
        {
            var unit = price.GetProperty("unit_price");
            Assert.Equal(("2900", "USD"),
                (unit.GetProperty("amount").GetString(), unit.GetProperty("currency_code").GetString()));
            Assert.Equal("active", price.GetProperty("status").GetString());
            Assert.Equal(JsonValueKind.Array, price.GetProperty("unit_price_overrides").ValueKind);
        });

        // And: a plan's price with its billing cycle, a one-off product's with none
        Assert.Equal("year", listed[0].GetProperty("billing_cycle").GetProperty("interval").GetString());
        Assert.Equal(JsonValueKind.Null, listed[1].GetProperty("billing_cycle").ValueKind);

        // And: the last page, with the address Paddle writes for a next one all the same
        var pagination = page.RootElement.GetProperty("meta").GetProperty("pagination");
        Assert.False(pagination.GetProperty("has_more").GetBoolean());
        Assert.Equal($"https://sandbox-api.paddle.com/prices?after={PaddleSettings.Ebook}",
            pagination.GetProperty("next").GetString());
    }

    [Fact]
    public async Task GivenAnOkAnswerTheKitQueuesForThePrices_WhenAListingNamesNoId_ThenTheStubListsEveryPrice()
    {
        // Given: a request the provider never makes, sent to the stub itself
        using var stub = PaddleStub.Start();
        stub.Answer(ProviderOperations.GetPrices, StubAnswer.Ok());

        // When
        var answer = await GetFromAsync(stub, PaddleStub.PricesPath);

        // Then: Paddle's answer to a listing without a filter, every price of the account, which uses the answer up
        using var page = JsonDocument.Parse(answer);
        Assert.Equal(7, page.RootElement.GetProperty("data").GetArrayLength());
        Assert.Equal(new StubCall(ProviderOperations.GetPrices), Assert.Single(stub.Calls));

        await GetFromAsync(stub, PaddleStub.PricesPath);

        Assert.Single(stub.Handler.UnmatchedRequests);
    }

    [Fact]
    public async Task GivenAMapOfMoreIdsThanOneRequestAsksFor_WhenTheKitsOkAnswerServesIt_ThenItServesEveryRequest()
    {
        // Given: a map of fifty-two ids, which the provider reads with two requests, and one Ok answer of the kit's
        var settings = PaddleSettings.Valid();
        settings[PaddleSettings.PriceIdsName] = string.Join(',', Enumerable.Range(1, 26).Select(plan =>
            $"plan{plan:D2}:pri_fake_plan{plan:D2}_monthly:pri_fake_plan{plan:D2}_yearly"));
        using var stub = PaddleStub.Start();
        var provider = stub.Provider(settings);
        stub.Answer(ProviderOperations.GetPrices, StubAnswer.Ok());

        // When
        var result = await provider.GetPricesAsync(Token);

        // Then: the answer serves every request the package makes to read its prices, and is used up by the last
        Assert.Equal(BillingOutcomes.Ok, result.Outcome);
        Assert.Equal(52, result.Value!.Count);
        Assert.Equal(new[] { 50, 2 }, stub.Requests.Select(request => IdsAsked(request).Length));
        Assert.Equal(2, stub.Calls.Count);
        Assert.All(stub.Calls, call => Assert.Equal(new StubCall(ProviderOperations.GetPrices), call));
        Assert.Empty(stub.Handler.UnmatchedRequests);

        var again = await provider.GetPricesAsync(Token);

        Assert.Equal(BillingOutcomes.Unavailable, again.Outcome);
    }

    [Fact]
    public async Task GivenEachFailureTheKitQueues_WhenThePricesAreRead_ThenTheReadFailsInPaddlesForm()
    {
        // Given: the kit's neutral answers, each used up by the first request a read of the prices makes
        using var stub = PaddleStub.Start();
        var provider = stub.Provider();
        StubAnswer[] answers =
        [
            StubAnswer.ClientError("kit_refused"), StubAnswer.ServerError(), StubAnswer.Timeout(),
            StubAnswer.NetworkFailure(), StubAnswer.NotWhatWasAsked()
        ];
        var results = new List<BillingResult<IReadOnlyList<Price>>>();

        // When
        foreach (var answer in answers)
        {
            stub.Answer(ProviderOperations.GetPrices, answer);
            results.Add(await provider.GetPricesAsync(Token));
        }

        // Then
        Assert.Equal((BillingOutcomes.Rejected, "kit_refused"), (results[0].Outcome, results[0].ErrorCode));
        Assert.All(results.Skip(1), result => Assert.Equal(BillingOutcomes.Unavailable, result.Outcome));
        Assert.All(results, result => Assert.Null(result.Value));
        Assert.Equal(5, stub.Calls.Count);
        Assert.All(stub.Calls, call => Assert.Equal(new StubCall(ProviderOperations.GetPrices), call));
        Assert.Empty(stub.Handler.UnmatchedRequests);

        // And: an Ok answer queued after them serves a whole read of its own
        stub.Answer(ProviderOperations.GetPrices, StubAnswer.Ok());

        Assert.Equal(7, (await provider.GetPricesAsync(Token)).Value!.Count);
    }

    [Fact]
    public async Task GivenAnswersQueuedForThePricesAndForACheckoutWithAnEmail_WhenEachIsCalled_ThenEachGetsItsOwn()
    {
        // Given: a checkout with an email reads the list of customers, and a read of the prices the list of prices:
        // each is told by its path
        using var stub = PaddleStub.Start();
        var provider = stub.Provider();
        stub.Answer(ProviderOperations.GetPrices, StubAnswer.ClientError("kit_refused_prices"));
        stub.Answer(ProviderOperations.CreateCheckout, StubAnswer.Ok());
        stub.Answer(ProviderOperations.CreatePortalSession, StubAnswer.Ok());

        // When
        var checkout = await provider.CreateCheckoutAsync(Plan(email: Email), Key, Token);
        var portal = await provider.CreatePortalSessionAsync("ctm_fake_kit_0001", null, Token);
        var prices = await provider.GetPricesAsync(Token);

        // Then
        Assert.Equal(BillingOutcomes.Ok, checkout.Outcome);
        Assert.Equal(BillingOutcomes.Ok, portal.Outcome);
        Assert.Equal((BillingOutcomes.Rejected, "kit_refused_prices"), (prices.Outcome, prices.ErrorCode));
        Assert.Equal(
            new[]
            {
                ProviderOperations.CreateCheckout, ProviderOperations.CreateCheckout,
                ProviderOperations.CreateCheckout, ProviderOperations.CreatePortalSession,
                ProviderOperations.GetPrices
            }, stub.Calls.Select(call => call.Operation));
        Assert.Empty(stub.Handler.UnmatchedRequests);
    }

    [Fact]
    public async Task GivenNoAnswerQueued_WhenThePricesAreReadOverTheHandlersOwnAnswers_ThenItsCallsAreRecorded()
    {
        // Given: a test that programs Paddle's answers itself, as the package's own tests do, in two pages
        using var stub = PaddleStub.Start();
        stub.Handler.Answer(HttpMethod.Get, PaddleStub.PricesPath, HttpStatusCode.OK,
            PaddleStub.PricePage([PaddleStub.PriceEntity(PaddleSettings.Ebook, interval: null)], true));
        stub.Handler.Answer(HttpMethod.Get, PaddleStub.PricesPath, HttpStatusCode.OK, PaddleStub.PricePage([]));

        // When
        await stub.Provider().GetPricesAsync(Token);

        // Then: the request's path alone says it is a read of the prices, so each page's call is recorded
        Assert.Equal(2, stub.Calls.Count);
        Assert.All(stub.Calls, call => Assert.Equal(new StubCall(ProviderOperations.GetPrices), call));
    }

    [Theory]
    [InlineData("POST", "/prices")]
    [InlineData("PATCH", "/prices")]
    [InlineData("GET", "/prices/pri_fake_starter_monthly")]
    [InlineData("GET", "/prices/")]
    [InlineData("GET", "/products")]
    [InlineData("GET", "/customers/prices")]
    public async Task GivenARequestThatOnlyResemblesAListingOfPrices_WhenTheStubReceivesIt_ThenNoCallIsRecorded(
        string method, string path)
    {
        // Given: requests the provider never makes, sent to the stub itself while an answer for the prices waits
        using var stub = PaddleStub.Start();
        stub.Answer(ProviderOperations.GetPrices, StubAnswer.Ok());

        // When
        await SendToAsync(stub, new HttpMethod(method), path, method == "GET" ? null : new StringContent("{}"));

        // Then: no call of any operation, and the answer still waits for the listing
        Assert.Empty(stub.Calls);
        Assert.Single(stub.Handler.UnmatchedRequests);

        var result = await stub.Provider().GetPricesAsync(Token);

        Assert.Equal(BillingOutcomes.Ok, result.Outcome);
    }

    [Fact]
    public async Task GivenEveryOperationOfTheKit_WhenAnAnswerIsQueuedForEach_ThenTheStubRoutesEveryOneOfThem()
    {
        // Given: every operation the kit knows, none of which is left without a route
        using var stub = PaddleStub.Start();
        var provider = stub.Provider();
        var calls = new Dictionary<ProviderOperations, Func<Task<BillingOutcomes>>>
        {
            [ProviderOperations.CreateCheckout] = async () =>
                (await provider.CreateCheckoutAsync(Plan(), Key, Token)).Outcome,
            [ProviderOperations.GetCheckoutState] = async () =>
                (await provider.GetCheckoutStateAsync(TransactionId, Token)).Outcome,
            [ProviderOperations.CancelCheckout] = async () =>
                (await provider.CancelCheckoutAsync(TransactionId, CancelKey, Token)).Outcome,
            [ProviderOperations.ChangePlan] = async () =>
                (await provider.ChangePlanAsync(SubscriptionId, "growth", BillingCycles.Yearly, PlanKey, Token))
                .Outcome,
            [ProviderOperations.ChangeQuantity] = async () =>
                (await provider.ChangeQuantityAsync(SubscriptionId, 5, QuantityKey, Token)).Outcome,
            [ProviderOperations.CancelSubscription] = async () =>
                (await provider.CancelSubscriptionAsync(SubscriptionId, SubscriptionCancellationTimings.Immediately,
                    SubscriptionCancelKey, Token)).Outcome,
            [ProviderOperations.GetSubscriptionState] = async () =>
                (await provider.GetSubscriptionStateAsync(SubscriptionId, Token)).Outcome,
            [ProviderOperations.CreatePortalSession] = async () =>
                (await provider.CreatePortalSessionAsync(CustomerId, null, Token)).Outcome,
            [ProviderOperations.GetPrices] = async () => (await provider.GetPricesAsync(Token)).Outcome
        };
        var operations = Enum.GetValues<ProviderOperations>();
        var outcomes = new List<BillingOutcomes>();

        // When: as the kit does, an answer is queued for an operation just before it is called
        foreach (var operation in operations)
        {
            stub.Answer(operation, StubAnswer.ServerError());
            outcomes.Add(await calls[operation]());
        }

        // Then: each got its answer, on the one request it made before it failed, recorded under its operation
        Assert.All(outcomes, outcome => Assert.Equal(BillingOutcomes.Unavailable, outcome));
        Assert.Equal(operations, stub.Calls.Select(call => call.Operation));
        Assert.Empty(stub.Handler.UnmatchedRequests);
    }
}
