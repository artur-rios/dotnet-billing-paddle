using System.Net;
using System.Text.Json;
using ArturRios.Billing.Paddle.Tests.Support;
using ArturRios.Billing.Testing;

namespace ArturRios.Billing.Paddle.Tests;

/// <summary>
///     The provider's operations, each with the use case that built it. UC-02: the app starts a checkout, which
///     becomes a Paddle transaction opened on the app's own page (FR-CK-01 – FR-CK-13, FR-CK-21, FR-CL-13).
/// </summary>
[Trait("Category", "Unit")]
public sealed class PaddleBillingProviderTests
{
    private const string Key = "checkout-key-1";
    private const string Reference = "order-1";
    private const string Email = "ada@example.com";
    private const string TransactionId = "txn_fake_0001";
    private const string CustomerId = "ctm_fake_0001";

    private static CancellationToken Token => TestContext.Current.CancellationToken;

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
    [InlineData(ProviderOperations.GetCheckoutState, "UC-03")]
    [InlineData(ProviderOperations.CancelCheckout, "UC-04")]
    [InlineData(ProviderOperations.ChangePlan, "UC-05")]
    [InlineData(ProviderOperations.ChangeQuantity, "UC-06")]
    [InlineData(ProviderOperations.CancelSubscription, "UC-07")]
    [InlineData(ProviderOperations.GetSubscriptionState, "UC-08")]
    [InlineData(ProviderOperations.CreatePortalSession, "UC-09")]
    [InlineData(ProviderOperations.GetPrices, "UC-10")]
    public void GivenAnOperationOfALaterUseCase_WhenTheKitQueuesAnAnswer_ThenTheStubNamesTheUseCase(
        ProviderOperations operation, string useCase)
    {
        // Given
        using var stub = PaddleStub.Start();

        // Then
        var refusal = Assert.Throws<NotSupportedException>(() => stub.Answer(operation, StubAnswer.Ok()));
        Assert.StartsWith(useCase, refusal.Message);
    }
}
