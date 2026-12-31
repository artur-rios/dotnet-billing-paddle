using System.Net;
using System.Text.Json;
using System.Web;
using ArturRios.Billing.Paddle.Tests.Support;
using ArturRios.Billing.Testing;

namespace ArturRios.Billing.Paddle.Tests;

/// <summary>
///     Paddle's client: what each call sends, and how Paddle's answer becomes the contract's result (FR-CL-01 –
///     FR-CL-07, FR-CL-12, FR-CL-13). A 2xx with what was asked is Ok; a 4xx is Rejected with Paddle's error code; a
///     5xx, a timeout, a network failure and a 2xx the call cannot read are Unavailable. Only the caller's own
///     cancellation throws. The read of whether a subscription is canceled is the one call whose 4xx is Unavailable
///     too (FR-SU-08).
/// </summary>
[Trait("Category", "Unit")]
public sealed class PaddleClientTests
{
    private const string TransactionId = "txn_fake_0001";
    private const string SubscriptionId = "sub_fake_0001";
    private const string CustomerId = "ctm_fake_0001";
    private const string Email = "ada@example.com";

    private static readonly PaddleCheckout s_checkout = new(PaddleSettings.StarterMonthly, 3,
        new Dictionary<string, string> { ["billing_reference"] = "order-1", ["billing_reference_proof"] = "proof-1" },
        PaddleSettings.CheckoutUrl);

    private static readonly string s_transactionPath = PaddleStub.TransactionPath(TransactionId);

    private static readonly string s_subscriptionPath = PaddleStub.SubscriptionPath(SubscriptionId);

    private static readonly string s_subscriptionCancelPath = PaddleStub.SubscriptionCancelPath(SubscriptionId);

    private static readonly string s_portalPath = PaddleStub.PortalSessionsPath(CustomerId);

    // The item a plan change replaces a subscription's with.
    private static readonly PaddleSubscriptionItem s_item = new(PaddleSettings.GrowthYearly, 3);

    // The map of the tests' settings: three plans, each monthly and yearly, and one one-off product.
    private static readonly PlanMap s_prices = PlanMap.Parse(PaddleSettings.PriceIds, PaddleSettings.PriceIdsName);

    // A map of one plan: two ids.
    private static readonly PlanMap s_starter = PlanMap.Parse(
        $"starter:{PaddleSettings.StarterMonthly}:{PaddleSettings.StarterYearly}", PaddleSettings.PriceIdsName);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    // A price as the contract reports it: a code, a plan's cycle, and the one amount of a Paddle price.
    private static Price Priced(string code, BillingCycles? cycle, long amount, string currency) =>
        new(code, cycle, [new PriceAmount(amount, currency)]);

    // A listing of prices with nothing around them, each entry as the test writes it.
    private static string Listing(params string[] entries) => $"{{\"data\":[{string.Join(',', entries)}]}}";

    // One listed price: its id and its unit_price, as the test writes it.
    private static string Entry(string id, string unitPrice) => $"{{\"id\":\"{id}\",\"unit_price\":{unitPrice}}}";

    // A map of plans, each with a monthly and a yearly price id of its own.
    private static PlanMap Plans(int count) => PlanMap.Parse(
        string.Join(',', Enumerable.Range(1, count).Select(plan =>
            $"plan{plan:D2}:pri_fake_plan{plan:D2}_monthly:pri_fake_plan{plan:D2}_yearly")),
        PaddleSettings.PriceIdsName);

    // The ids a listing asks for, in the order its filter names them.
    private static string[] IdsAsked(RecordedRequest request) =>
        HttpUtility.ParseQueryString(request.Query)["id"]!.Split(',');

    private static JsonElement Body(PaddleStub stub) =>
        JsonDocument.Parse(Assert.Single(stub.Requests).Body!).RootElement;

    private static bool Has(JsonElement body, string name) => body.TryGetProperty(name, out _);

    [Fact]
    public async Task GivenACheckout_WhenItIsCreated_ThenATransactionIsPostedAndItsSessionIsAnswered()
    {
        // Given
        using var stub = PaddleStub.Start();
        stub.Handler.Answer(HttpMethod.Post, PaddleStub.TransactionsPath, HttpStatusCode.Created,
            PaddleStub.Transaction(TransactionId));

        // When
        var result = await stub.Client().CreateCheckoutAsync(s_checkout, Token);

        // Then: Ok, in the embedded style, with the transaction's id and the address Paddle returned (FR-CL-01)
        Assert.Equal(BillingOutcomes.Ok, result.Outcome);
        Assert.Equal((TransactionId, CheckoutStyles.Embedded, null, null),
            (result.Value!.Id, result.Value.Style, result.Value.ClientSecret, result.Value.ExpiresAt));
        Assert.Equal(new Uri($"{PaddleSettings.CheckoutUrl}?_ptxn={TransactionId}"), result.Value.Url);

        // And: one POST /transactions with one item, the custom data and the checkout page, and nothing else
        var request = Assert.Single(stub.Requests);
        Assert.Equal((HttpMethod.Post, PaddleStub.TransactionsPath, ""), (request.Method, request.Path, request.Query));
        Assert.StartsWith("application/json", request.Headers["Content-Type"]);

        var body = Body(stub);
        var item = Assert.Single(body.GetProperty("items").EnumerateArray());
        Assert.Equal(PaddleSettings.StarterMonthly, item.GetProperty("price_id").GetString());
        Assert.Equal(3, item.GetProperty("quantity").GetInt32());
        Assert.Equal("order-1", body.GetProperty("custom_data").GetProperty("billing_reference").GetString());
        Assert.Equal("proof-1", body.GetProperty("custom_data").GetProperty("billing_reference_proof").GetString());
        Assert.Equal(PaddleSettings.CheckoutUrl, body.GetProperty("checkout").GetProperty("url").GetString());
        Assert.False(Has(body, "customer_id"));
        Assert.False(Has(body, "discount_id"));
    }

    [Fact]
    public async Task GivenACustomerAndADiscount_WhenTheCheckoutIsCreated_ThenTheTransactionNamesThem()
    {
        // Given
        using var stub = PaddleStub.Start();
        stub.Handler.Answer(HttpMethod.Post, PaddleStub.TransactionsPath, HttpStatusCode.Created,
            PaddleStub.Transaction(TransactionId, "ready", CustomerId));

        // When
        var result = await stub.Client().CreateCheckoutAsync(
            s_checkout with { CustomerId = CustomerId, DiscountId = PaddleSettings.LaunchDiscount }, Token);

        // Then
        Assert.Equal(BillingOutcomes.Ok, result.Outcome);
        var body = Body(stub);
        Assert.Equal(CustomerId, body.GetProperty("customer_id").GetString());
        Assert.Equal(PaddleSettings.LaunchDiscount, body.GetProperty("discount_id").GetString());
    }

    [Fact]
    public async Task GivenAnyCall_WhenItIsSent_ThenItCarriesTheKeyOnceAndNoIdempotencyKey()
    {
        // Given
        using var stub = PaddleStub.Start();
        stub.Handler.Answer(HttpMethod.Post, PaddleStub.TransactionsPath, HttpStatusCode.Created,
            PaddleStub.Transaction(TransactionId));

        // When
        await stub.Client().CreateCheckoutAsync(s_checkout, Token);

        // Then: the registration's bearer key, not added again, and no key of Paddle's own (FR-CL-12, FR-CL-13)
        var request = Assert.Single(stub.Requests);
        Assert.Equal($"Bearer {PaddleSettings.ApiKey}", request.Headers["Authorization"]);
        Assert.DoesNotContain(request.Headers.Keys,
            name => name.Contains("idempotency", StringComparison.OrdinalIgnoreCase));
    }

    [Theory]
    [InlineData(HttpStatusCode.BadRequest, "discount_expired")]
    [InlineData(HttpStatusCode.Forbidden, "forbidden")]
    [InlineData(HttpStatusCode.NotFound, "not_found")]
    [InlineData(HttpStatusCode.Conflict, "transaction_default_checkout_url_not_set")]
    [InlineData(HttpStatusCode.TooManyRequests, "too_many_requests")]
    public async Task GivenA4xxWithAnErrorCode_WhenTheCheckoutIsCreated_ThenItIsRejectedWithPaddlesCode(
        HttpStatusCode status, string code)
    {
        // Given
        using var stub = PaddleStub.Start();
        stub.Handler.Answer(HttpMethod.Post, PaddleStub.TransactionsPath, status, PaddleStub.Error(code));

        // When
        var result = await stub.Client().CreateCheckoutAsync(s_checkout, Token);

        // Then (FR-CL-02)
        Assert.Equal((BillingOutcomes.Rejected, code), (result.Outcome, result.ErrorCode));
        Assert.Null(result.Value);
    }

    [Theory]
    [InlineData("")]
    [InlineData("Bad Request")]
    [InlineData("[]")]
    [InlineData("{}")]
    [InlineData("{\"error\":\"refused\"}")]
    [InlineData("{\"error\":{\"type\":\"request_error\"}}")]
    [InlineData("{\"error\":{\"code\":400}}")]
    public async Task GivenA4xxWithoutAnErrorCode_WhenTheCheckoutIsCreated_ThenItIsRejectedWithNoCode(string answer)
    {
        // Given
        using var stub = PaddleStub.Start();
        stub.Handler.Answer(HttpMethod.Post, PaddleStub.TransactionsPath, HttpStatusCode.BadRequest, answer);

        // When
        var result = await stub.Client().CreateCheckoutAsync(s_checkout, Token);

        // Then (FR-CL-02: the code when the body gives one)
        Assert.Equal(BillingOutcomes.Rejected, result.Outcome);
        Assert.Null(result.ErrorCode);
    }

    [Theory]
    [InlineData(HttpStatusCode.InternalServerError)]
    [InlineData(HttpStatusCode.BadGateway)]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    [InlineData(HttpStatusCode.NotModified)]
    public async Task GivenA5xxOrAnAnswerThatIsNeitherSuccessNorRefusal_WhenTheCheckoutIsCreated_ThenItIsUnavailable(
        HttpStatusCode status)
    {
        // Given
        using var stub = PaddleStub.Start();
        stub.Handler.Answer(HttpMethod.Post, PaddleStub.TransactionsPath, status,
            PaddleStub.Error("internal_error", "api_error"));

        // When
        var result = await stub.Client().CreateCheckoutAsync(s_checkout, Token);

        // Then (FR-CL-03)
        Assert.Equal(BillingOutcomes.Unavailable, result.Outcome);
        Assert.Null(result.ErrorCode);
    }

    [Fact]
    public async Task GivenACallThatTimesOut_WhenTheCheckoutIsCreated_ThenItIsUnavailable()
    {
        // Given
        using var stub = PaddleStub.Start();
        stub.Handler.AnswerTimeout(HttpMethod.Post, PaddleStub.TransactionsPath);

        // When
        var result = await stub.Client().CreateCheckoutAsync(s_checkout, Token);

        // Then (FR-CL-04)
        Assert.Equal(BillingOutcomes.Unavailable, result.Outcome);
    }

    [Fact]
    public async Task GivenANetworkFailure_WhenTheCheckoutIsCreated_ThenItIsUnavailable()
    {
        // Given
        using var stub = PaddleStub.Start();
        stub.Handler.AnswerNetworkFailure(HttpMethod.Post, PaddleStub.TransactionsPath);

        // When
        var result = await stub.Client().CreateCheckoutAsync(s_checkout, Token);

        // Then (FR-CL-05)
        Assert.Equal(BillingOutcomes.Unavailable, result.Outcome);
    }

    [Theory]
    [InlineData("")]
    [InlineData("<html>Maintenance</html>")]
    [InlineData("[]")]
    [InlineData("{}")]
    [InlineData("{\"data\":null}")]
    [InlineData("{\"data\":[]}")]
    [InlineData("{\"data\":{\"checkout\":{\"url\":\"https://checkout.example.com/checkout?_ptxn=txn_fake_0001\"}}}")]
    [InlineData("{\"data\":{\"id\":\"\",\"checkout\":{\"url\":\"https://checkout.example.com/checkout\"}}}")]
    [InlineData("{\"data\":{\"id\":17,\"checkout\":{\"url\":\"https://checkout.example.com/checkout\"}}}")]
    [InlineData("{\"data\":{\"id\":\"txn_fake_0001\"}}")]
    [InlineData("{\"data\":{\"id\":\"txn_fake_0001\",\"checkout\":null}}")]
    [InlineData("{\"data\":{\"id\":\"txn_fake_0001\",\"checkout\":{\"url\":null}}}")]
    [InlineData("{\"data\":{\"id\":\"txn_fake_0001\",\"checkout\":{\"url\":\"/checkout?_ptxn=txn_fake_0001\"}}}")]
    public async Task GivenA2xxTheCallCannotRead_WhenTheCheckoutIsCreated_ThenItIsUnavailable(string answer)
    {
        // Given: no JSON, or a transaction without an id or without the address of its checkout
        using var stub = PaddleStub.Start();
        stub.Handler.Answer(HttpMethod.Post, PaddleStub.TransactionsPath, HttpStatusCode.Created, answer);

        // When
        var result = await stub.Client().CreateCheckoutAsync(s_checkout, Token);

        // Then (FR-CL-06)
        Assert.Equal(BillingOutcomes.Unavailable, result.Outcome);
    }

    [Fact]
    public async Task GivenTheCallersTokenIsCanceled_WhenACallIsMade_ThenTheCancellationIsTheCallers()
    {
        // Given: the one way a call throws
        using var stub = PaddleStub.Start();
        stub.Handler.Answer(HttpMethod.Post, PaddleStub.TransactionsPath, HttpStatusCode.Created,
            PaddleStub.Transaction(TransactionId));
        using var canceled = new CancellationTokenSource();
        await canceled.CancelAsync();

        // Then
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            stub.Client().CreateCheckoutAsync(s_checkout, canceled.Token));
    }

    [Fact]
    public async Task GivenAnEmailPaddleHasACustomerFor_WhenTheCustomerIsLookedFor_ThenItsIdIsAnswered()
    {
        // Given
        using var stub = PaddleStub.Start();
        stub.Handler.Answer(HttpMethod.Get, PaddleStub.CustomersPath, HttpStatusCode.OK,
            PaddleStub.Customers((CustomerId, Email)));

        // When
        var result = await stub.Client().FindCustomerAsync(Email, Token);

        // Then: the customer with exactly that email, active or archived (FR-CK-21)
        Assert.Equal((BillingOutcomes.Ok, CustomerId), (result.Outcome, result.Value!.CustomerId));
        var request = Assert.Single(stub.Requests);
        Assert.Equal((HttpMethod.Get, PaddleStub.CustomersPath), (request.Method, request.Path));
        Assert.Equal("?email=ada%40example.com&status=active,archived", request.Query);
        Assert.Null(request.Body);
    }

    [Fact]
    public async Task GivenAnEmailWithCharactersOfAQuery_WhenTheCustomerIsLookedFor_ThenTheEmailIsEscaped()
    {
        // Given: a plus sign would read as a space, and an ampersand as another parameter
        using var stub = PaddleStub.Start();
        stub.Handler.Answer(HttpMethod.Get, PaddleStub.CustomersPath, HttpStatusCode.OK, PaddleStub.Customers());

        // When
        await stub.Client().FindCustomerAsync("ada+billing&co@example.com", Token);

        // Then
        Assert.Equal("?email=ada%2Bbilling%26co%40example.com&status=active,archived",
            Assert.Single(stub.Requests).Query);
    }

    [Fact]
    public async Task GivenAnEmailPaddleHasNoCustomerFor_WhenTheCustomerIsLookedFor_ThenNoneIsAnswered()
    {
        // Given
        using var stub = PaddleStub.Start();
        stub.Handler.Answer(HttpMethod.Get, PaddleStub.CustomersPath, HttpStatusCode.OK, PaddleStub.Customers());

        // When
        var result = await stub.Client().FindCustomerAsync(Email, Token);

        // Then: Ok, with no customer
        Assert.Equal(BillingOutcomes.Ok, result.Outcome);
        Assert.Null(result.Value!.CustomerId);
    }

    [Fact]
    public async Task GivenTheEmailInAnotherCase_WhenTheCustomerIsLookedFor_ThenItIsTheSameCustomer()
    {
        // Given
        using var stub = PaddleStub.Start();
        stub.Handler.Answer(HttpMethod.Get, PaddleStub.CustomersPath, HttpStatusCode.OK,
            PaddleStub.Customers((CustomerId, "Ada@Example.com")));

        // When
        var result = await stub.Client().FindCustomerAsync(Email, Token);

        // Then
        Assert.Equal(CustomerId, result.Value!.CustomerId);
    }

    [Theory]
    [InlineData("{\"data\":[{\"id\":\"ctm_fake_0002\",\"email\":\"grace@example.com\"}]}")]
    [InlineData("{\"data\":[{\"id\":\"ctm_fake_0002\"}]}")]
    [InlineData("{\"data\":[{\"id\":\"\",\"email\":\"ada@example.com\"}]}")]
    [InlineData("{\"data\":[{\"email\":\"ada@example.com\"}]}")]
    [InlineData("{\"data\":[\"ctm_fake_0002\"]}")]
    public async Task GivenCustomersThatAreNotTheOneAsked_WhenTheCustomerIsLookedFor_ThenNoneIsAnswered(string answer)
    {
        // Given: a customer with another email, or one without an email or an id, is never taken for the one asked
        using var stub = PaddleStub.Start();
        stub.Handler.Answer(HttpMethod.Get, PaddleStub.CustomersPath, HttpStatusCode.OK, answer);

        // When
        var result = await stub.Client().FindCustomerAsync(Email, Token);

        // Then
        Assert.Equal(BillingOutcomes.Ok, result.Outcome);
        Assert.Null(result.Value!.CustomerId);
    }

    [Fact]
    public async Task GivenSeveralCustomers_WhenTheCustomerIsLookedFor_ThenTheOneWithTheEmailIsAnswered()
    {
        // Given
        using var stub = PaddleStub.Start();
        stub.Handler.Answer(HttpMethod.Get, PaddleStub.CustomersPath, HttpStatusCode.OK,
            PaddleStub.Customers(("ctm_fake_0002", "grace@example.com"), (CustomerId, Email)));

        // When
        var result = await stub.Client().FindCustomerAsync(Email, Token);

        // Then
        Assert.Equal(CustomerId, result.Value!.CustomerId);
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("{}")]
    [InlineData("{\"data\":null}")]
    [InlineData("{\"data\":{\"id\":\"ctm_fake_0001\",\"email\":\"ada@example.com\"}}")]
    public async Task GivenAListTheCallCannotRead_WhenTheCustomerIsLookedFor_ThenItIsUnavailable(string answer)
    {
        // Given
        using var stub = PaddleStub.Start();
        stub.Handler.Answer(HttpMethod.Get, PaddleStub.CustomersPath, HttpStatusCode.OK, answer);

        // When
        var result = await stub.Client().FindCustomerAsync(Email, Token);

        // Then (FR-CL-06)
        Assert.Equal(BillingOutcomes.Unavailable, result.Outcome);
    }

    [Fact]
    public async Task GivenPaddleRefusesOrFails_WhenTheCustomerIsLookedFor_ThenTheOutcomeIsTheClients()
    {
        // Given
        using var stub = PaddleStub.Start();
        stub.Handler.Answer(HttpMethod.Get, PaddleStub.CustomersPath, HttpStatusCode.Forbidden,
            PaddleStub.Error("forbidden"));
        stub.Handler.Answer(HttpMethod.Get, PaddleStub.CustomersPath, HttpStatusCode.InternalServerError);
        stub.Handler.AnswerTimeout(HttpMethod.Get, PaddleStub.CustomersPath);
        stub.Handler.AnswerNetworkFailure(HttpMethod.Get, PaddleStub.CustomersPath);
        var client = stub.Client();

        // When
        var refused = await client.FindCustomerAsync(Email, Token);
        var failed = await client.FindCustomerAsync(Email, Token);
        var timedOut = await client.FindCustomerAsync(Email, Token);
        var unreachable = await client.FindCustomerAsync(Email, Token);

        // Then (FR-CL-02 – FR-CL-05)
        Assert.Equal((BillingOutcomes.Rejected, "forbidden"), (refused.Outcome, refused.ErrorCode));
        Assert.Equal(BillingOutcomes.Unavailable, failed.Outcome);
        Assert.Equal(BillingOutcomes.Unavailable, timedOut.Outcome);
        Assert.Equal(BillingOutcomes.Unavailable, unreachable.Outcome);
    }

    [Fact]
    public async Task GivenAnEmail_WhenACustomerIsCreated_ThenItIsPostedAndItsIdIsAnswered()
    {
        // Given
        using var stub = PaddleStub.Start();
        stub.Handler.Answer(HttpMethod.Post, PaddleStub.CustomersPath, HttpStatusCode.Created,
            PaddleStub.Customer(CustomerId, Email));

        // When
        var result = await stub.Client().CreateCustomerAsync(Email, Token);

        // Then: the email and nothing else (FR-CK-21)
        Assert.Equal((BillingOutcomes.Ok, CustomerId), (result.Outcome, result.Value));
        var request = Assert.Single(stub.Requests);
        Assert.Equal((HttpMethod.Post, PaddleStub.CustomersPath, ""), (request.Method, request.Path, request.Query));
        var member = Assert.Single(Body(stub).EnumerateObject());
        Assert.Equal(("email", Email), (member.Name, member.Value.GetString()));
    }

    [Fact]
    public async Task GivenTheEmailIsTaken_WhenACustomerIsCreated_ThenItIsRejectedWithPaddlesCode()
    {
        // Given
        using var stub = PaddleStub.Start();
        stub.Handler.Answer(HttpMethod.Post, PaddleStub.CustomersPath, HttpStatusCode.Conflict,
            PaddleStub.Error(PaddleStub.CustomerAlreadyExists));

        // When
        var result = await stub.Client().CreateCustomerAsync(Email, Token);

        // Then
        Assert.Equal((BillingOutcomes.Rejected, "customer_already_exists"), (result.Outcome, result.ErrorCode));
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("{\"data\":null}")]
    [InlineData("{\"data\":{\"email\":\"ada@example.com\"}}")]
    [InlineData("{\"data\":{\"id\":\"\",\"email\":\"ada@example.com\"}}")]
    public async Task GivenACustomerWithoutAnId_WhenACustomerIsCreated_ThenItIsUnavailable(string answer)
    {
        // Given
        using var stub = PaddleStub.Start();
        stub.Handler.Answer(HttpMethod.Post, PaddleStub.CustomersPath, HttpStatusCode.Created, answer);

        // When
        var result = await stub.Client().CreateCustomerAsync(Email, Token);

        // Then (FR-CL-06)
        Assert.Equal(BillingOutcomes.Unavailable, result.Outcome);
    }

    [Fact]
    public async Task GivenPaddleFails_WhenACustomerIsCreated_ThenItIsUnavailable()
    {
        // Given
        using var stub = PaddleStub.Start();
        stub.Handler.Answer(HttpMethod.Post, PaddleStub.CustomersPath, HttpStatusCode.ServiceUnavailable);
        stub.Handler.AnswerTimeout(HttpMethod.Post, PaddleStub.CustomersPath);
        stub.Handler.AnswerNetworkFailure(HttpMethod.Post, PaddleStub.CustomersPath);
        var client = stub.Client();

        // Then (FR-CL-03 – FR-CL-05)
        Assert.Equal(BillingOutcomes.Unavailable, (await client.CreateCustomerAsync(Email, Token)).Outcome);
        Assert.Equal(BillingOutcomes.Unavailable, (await client.CreateCustomerAsync(Email, Token)).Outcome);
        Assert.Equal(BillingOutcomes.Unavailable, (await client.CreateCustomerAsync(Email, Token)).Outcome);
    }

    [Theory]
    [InlineData("draft", CheckoutStates.Open)]
    [InlineData("ready", CheckoutStates.Open)]
    [InlineData("billed", CheckoutStates.Paid)]
    [InlineData("paid", CheckoutStates.Paid)]
    [InlineData("completed", CheckoutStates.Paid)]
    [InlineData("past_due", CheckoutStates.Paid)]
    [InlineData("canceled", CheckoutStates.Canceled)]
    public async Task GivenATransactionInAStatusTheClientMaps_WhenItsStateIsRead_ThenTheStateAndTheRawStatusAreAnswered(
        string status, CheckoutStates state)
    {
        // Given
        using var stub = PaddleStub.Start();
        stub.Handler.Answer(HttpMethod.Get, s_transactionPath, HttpStatusCode.OK,
            PaddleStub.Transaction(TransactionId, status, CustomerId));

        // When
        var result = await stub.Client().GetCheckoutStateAsync(TransactionId, Token);

        // Then (FR-CK-14, FR-CK-15)
        Assert.Equal(BillingOutcomes.Ok, result.Outcome);
        Assert.Equal((state, status), (result.Value!.State, result.Value.RawStatus));

        // And: one GET /transactions/{id}, with no query and no body
        var request = Assert.Single(stub.Requests);
        Assert.Equal((HttpMethod.Get, s_transactionPath, "", null),
            (request.Method, request.Path, request.Query, request.Body));
    }

    [Theory]
    [InlineData("pending")]
    [InlineData("Paid")]
    [InlineData("paid ")]
    [InlineData("")]
    public async Task GivenAStatusTheClientDoesNotMap_WhenAStateIsRead_ThenItIsUnavailable(string status)
    {
        // Given
        using var stub = PaddleStub.Start();
        stub.Handler.Answer(HttpMethod.Get, s_transactionPath, HttpStatusCode.OK,
            PaddleStub.Transaction(TransactionId, status));

        // When
        var result = await stub.Client().GetCheckoutStateAsync(TransactionId, Token);

        // Then: never Open, Paid or Canceled by a guess (FR-CK-16)
        Assert.Equal((BillingOutcomes.Unavailable, null, null), (result.Outcome, result.ErrorCode, result.Value));
    }

    [Theory]
    [InlineData("")]
    [InlineData("<html>Maintenance</html>")]
    [InlineData("[]")]
    [InlineData("{}")]
    [InlineData("{\"status\":\"paid\"}")]
    [InlineData("{\"data\":null}")]
    [InlineData("{\"data\":[{\"id\":\"txn_fake_0001\",\"status\":\"paid\"}]}")]
    [InlineData("{\"data\":{\"id\":\"txn_fake_0001\"}}")]
    [InlineData("{\"data\":{\"id\":\"txn_fake_0001\",\"status\":null}}")]
    [InlineData("{\"data\":{\"id\":\"txn_fake_0001\",\"status\":7}}")]
    [InlineData("{\"data\":{\"id\":\"txn_fake_0001\",\"status\":[\"paid\"]}}")]
    [InlineData("{\"data\":{\"id\":\"txn_fake_0001\",\"status\":{\"value\":\"paid\"}}}")]
    public async Task GivenA2xxWithoutAStatus_WhenAStateIsRead_ThenItIsUnavailable(string answer)
    {
        // Given
        using var stub = PaddleStub.Start();
        stub.Handler.Answer(HttpMethod.Get, s_transactionPath, HttpStatusCode.OK, answer);

        // When
        var result = await stub.Client().GetCheckoutStateAsync(TransactionId, Token);

        // Then (FR-CL-06)
        Assert.Equal(BillingOutcomes.Unavailable, result.Outcome);
    }

    [Fact]
    public async Task GivenPaddleRefusesOrFails_WhenAStateIsRead_ThenTheOutcomeIsTheClients()
    {
        // Given
        using var stub = PaddleStub.Start();
        stub.Handler.Answer(HttpMethod.Get, s_transactionPath, HttpStatusCode.NotFound,
            PaddleStub.Error("not_found"));
        stub.Handler.Answer(HttpMethod.Get, s_transactionPath, HttpStatusCode.TooManyRequests,
            PaddleStub.Error("too_many_requests"));
        stub.Handler.Answer(HttpMethod.Get, s_transactionPath, HttpStatusCode.BadRequest, "Bad Request",
            "text/plain");
        stub.Handler.Answer(HttpMethod.Get, s_transactionPath, HttpStatusCode.InternalServerError);
        stub.Handler.AnswerTimeout(HttpMethod.Get, s_transactionPath);
        stub.Handler.AnswerNetworkFailure(HttpMethod.Get, s_transactionPath);
        var client = stub.Client();

        // When
        var unknown = await client.GetCheckoutStateAsync(TransactionId, Token);
        var limited = await client.GetCheckoutStateAsync(TransactionId, Token);
        var refused = await client.GetCheckoutStateAsync(TransactionId, Token);
        var failed = await client.GetCheckoutStateAsync(TransactionId, Token);
        var timedOut = await client.GetCheckoutStateAsync(TransactionId, Token);
        var unreachable = await client.GetCheckoutStateAsync(TransactionId, Token);

        // Then (FR-CL-02 – FR-CL-05)
        Assert.Equal((BillingOutcomes.Rejected, "not_found"), (unknown.Outcome, unknown.ErrorCode));
        Assert.Equal((BillingOutcomes.Rejected, "too_many_requests"), (limited.Outcome, limited.ErrorCode));
        Assert.Equal((BillingOutcomes.Rejected, null), (refused.Outcome, refused.ErrorCode));
        Assert.Equal(BillingOutcomes.Unavailable, failed.Outcome);
        Assert.Equal(BillingOutcomes.Unavailable, timedOut.Outcome);
        Assert.Equal(BillingOutcomes.Unavailable, unreachable.Outcome);
    }

    [Fact]
    public async Task GivenAnIdWithCharactersOfAnAddress_WhenAStateIsRead_ThenTheIdIsEscaped()
    {
        // Given
        const string id = "txn fake/0001?status=paid&x#y";
        using var stub = PaddleStub.Start();
        stub.Handler.Answer(HttpMethod.Get, PaddleStub.TransactionPath(id), HttpStatusCode.OK,
            PaddleStub.Transaction(id, "ready"));

        // When
        var result = await stub.Client().GetCheckoutStateAsync(id, Token);

        // Then: one path segment, and no query
        Assert.Equal(BillingOutcomes.Ok, result.Outcome);
        var request = Assert.Single(stub.Requests);
        Assert.Equal(("/transactions/txn%20fake%2F0001%3Fstatus%3Dpaid%26x%23y", ""), (request.Path, request.Query));
    }

    [Fact]
    public async Task GivenATransaction_WhenItIsCanceled_ThenItsStatusIsPatchedToCanceled()
    {
        // Given
        using var stub = PaddleStub.Start();
        stub.Handler.Answer(HttpMethod.Patch, s_transactionPath, HttpStatusCode.OK,
            PaddleStub.Transaction(TransactionId, "canceled", CustomerId));

        // When
        var result = await stub.Client().CancelCheckoutAsync(TransactionId, Token);

        // Then (FR-CK-18)
        Assert.Equal(BillingOutcomes.Ok, result.Outcome);
        Assert.Equal(CheckoutCancellationStates.Canceled, result.Value!.State);
        Assert.Null(result.Value.ExpiresAt);

        // And: one PATCH /transactions/{id} that sets the status and nothing else
        var request = Assert.Single(stub.Requests);
        Assert.Equal((HttpMethod.Patch, s_transactionPath, ""), (request.Method, request.Path, request.Query));
        Assert.StartsWith("application/json", request.Headers["Content-Type"]);
        var body = Body(stub);
        Assert.Equal("canceled", body.GetProperty("status").GetString());
        Assert.Single(body.EnumerateObject());
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("{\"data\":{\"id\":\"txn_fake_0001\"}}")]
    public async Task GivenA2xxInJson_WhenATransactionIsCanceled_ThenItIsCanceledWhateverTheAnswerHolds(string answer)
    {
        // Given: the cancel asks for nothing back; Paddle's 2xx is its word that the status was set
        using var stub = PaddleStub.Start();
        stub.Handler.Answer(HttpMethod.Patch, s_transactionPath, HttpStatusCode.OK, answer);

        // When
        var result = await stub.Client().CancelCheckoutAsync(TransactionId, Token);

        // Then (FR-CL-01)
        Assert.Equal(BillingOutcomes.Ok, result.Outcome);
        Assert.Equal(CheckoutCancellationStates.Canceled, result.Value!.State);
    }

    [Theory]
    [InlineData("")]
    [InlineData("<html>Maintenance</html>")]
    [InlineData("{\"data\":")]
    public async Task GivenA2xxThatIsNotJson_WhenATransactionIsCanceled_ThenItIsUnavailable(string answer)
    {
        // Given: an answer that is not Paddle's
        using var stub = PaddleStub.Start();
        stub.Handler.Answer(HttpMethod.Patch, s_transactionPath, HttpStatusCode.OK, answer);

        // When
        var result = await stub.Client().CancelCheckoutAsync(TransactionId, Token);

        // Then (FR-CL-06)
        Assert.Equal((BillingOutcomes.Unavailable, null, null), (result.Outcome, result.ErrorCode, result.Value));
    }

    [Fact]
    public async Task GivenPaddleRefusesOrFails_WhenATransactionIsCanceled_ThenTheOutcomeIsTheClients()
    {
        // Given
        using var stub = PaddleStub.Start();
        stub.Handler.Answer(HttpMethod.Patch, s_transactionPath, HttpStatusCode.BadRequest,
            PaddleStub.Error("transaction_immutable"));
        stub.Handler.Answer(HttpMethod.Patch, s_transactionPath, HttpStatusCode.NotFound,
            PaddleStub.Error("not_found"));
        stub.Handler.Answer(HttpMethod.Patch, s_transactionPath, HttpStatusCode.TooManyRequests,
            PaddleStub.Error("too_many_requests"));
        stub.Handler.Answer(HttpMethod.Patch, s_transactionPath, HttpStatusCode.BadRequest, "Bad Request",
            "text/plain");
        stub.Handler.Answer(HttpMethod.Patch, s_transactionPath, HttpStatusCode.InternalServerError);
        stub.Handler.AnswerTimeout(HttpMethod.Patch, s_transactionPath);
        stub.Handler.AnswerNetworkFailure(HttpMethod.Patch, s_transactionPath);
        var client = stub.Client();

        // When
        var immutable = await client.CancelCheckoutAsync(TransactionId, Token);
        var unknown = await client.CancelCheckoutAsync(TransactionId, Token);
        var limited = await client.CancelCheckoutAsync(TransactionId, Token);
        var refused = await client.CancelCheckoutAsync(TransactionId, Token);
        var failed = await client.CancelCheckoutAsync(TransactionId, Token);
        var timedOut = await client.CancelCheckoutAsync(TransactionId, Token);
        var unreachable = await client.CancelCheckoutAsync(TransactionId, Token);

        // Then (FR-CL-02 – FR-CL-05, FR-CK-20)
        Assert.Equal((BillingOutcomes.Rejected, "transaction_immutable"), (immutable.Outcome, immutable.ErrorCode));
        Assert.Equal((BillingOutcomes.Rejected, "not_found"), (unknown.Outcome, unknown.ErrorCode));
        Assert.Equal((BillingOutcomes.Rejected, "too_many_requests"), (limited.Outcome, limited.ErrorCode));
        Assert.Equal((BillingOutcomes.Rejected, null), (refused.Outcome, refused.ErrorCode));
        Assert.Equal(BillingOutcomes.Unavailable, failed.Outcome);
        Assert.Equal(BillingOutcomes.Unavailable, timedOut.Outcome);
        Assert.Equal(BillingOutcomes.Unavailable, unreachable.Outcome);
        Assert.All(new[] { immutable, unknown, limited, refused, failed, timedOut, unreachable },
            result => Assert.Null(result.Value));
    }

    [Fact]
    public async Task GivenAnIdWithCharactersOfAnAddress_WhenATransactionIsCanceled_ThenTheIdIsEscaped()
    {
        // Given
        const string id = "txn fake/0001?status=paid&x#y";
        using var stub = PaddleStub.Start();
        stub.Handler.Answer(HttpMethod.Patch, PaddleStub.TransactionPath(id), HttpStatusCode.OK,
            PaddleStub.Transaction(id, "canceled"));

        // When
        var result = await stub.Client().CancelCheckoutAsync(id, Token);

        // Then: one path segment, and no query
        Assert.Equal(BillingOutcomes.Ok, result.Outcome);
        var request = Assert.Single(stub.Requests);
        Assert.Equal(("/transactions/txn%20fake%2F0001%3Fstatus%3Dpaid%26x%23y", ""), (request.Path, request.Query));
    }

    [Fact]
    public async Task GivenASubscription_WhenItsItemIsRead_ThenItsPriceAndItsQuantityAreAnswered()
    {
        // Given
        using var stub = PaddleStub.Start();
        stub.Handler.Answer(HttpMethod.Get, s_subscriptionPath, HttpStatusCode.OK,
            PaddleStub.Subscription(SubscriptionId, PaddleSettings.StarterMonthly, 7));

        // When
        var result = await stub.Client().GetSubscriptionItemAsync(SubscriptionId, Token);

        // Then (FR-SU-05)
        Assert.Equal(BillingOutcomes.Ok, result.Outcome);
        Assert.Equal(new PaddleSubscriptionItem(PaddleSettings.StarterMonthly, 7), result.Value);

        // And: one GET /subscriptions/{id}, with no query and no body
        var request = Assert.Single(stub.Requests);
        Assert.Equal((HttpMethod.Get, s_subscriptionPath, "", null),
            (request.Method, request.Path, request.Query, request.Body));
    }

    [Theory]
    [InlineData("active")]
    [InlineData("trialing")]
    [InlineData("past_due")]
    [InlineData("paused")]
    [InlineData("canceled")]
    [InlineData("a_status_of_no_document")]
    public async Task GivenASubscriptionInAnyStatus_WhenItsItemIsRead_ThenTheStatusIsNotHeldAgainstIt(string status)
    {
        // Given: whether a subscription in a status may be changed is Paddle's to say, when it is asked to change it
        using var stub = PaddleStub.Start();
        stub.Handler.Answer(HttpMethod.Get, s_subscriptionPath, HttpStatusCode.OK,
            PaddleStub.Subscription(SubscriptionId, PaddleSettings.GrowthYearly, 2, status));

        // When
        var result = await stub.Client().GetSubscriptionItemAsync(SubscriptionId, Token);

        // Then
        Assert.Equal(BillingOutcomes.Ok, result.Outcome);
        Assert.Equal(new PaddleSubscriptionItem(PaddleSettings.GrowthYearly, 2), result.Value);
        Assert.Empty(stub.Logs.Lines);
    }

    [Fact]
    public async Task GivenASubscriptionOfSeveralItems_WhenItsItemIsRead_ThenItIsTheFirst()
    {
        // Given: the item the package sold is the first, as in a subscription's events (FR-WH-10, FR-WH-11)
        using var stub = PaddleStub.Start();
        stub.Handler.Answer(HttpMethod.Get, s_subscriptionPath, HttpStatusCode.OK, PaddleStub.SubscriptionOf(
            SubscriptionId, "active", PaddleEvents.SubscriptionItem(PaddleSettings.ScaleMonthly, 4, null),
            PaddleEvents.SubscriptionItem(PaddleSettings.Ebook, 1, null)));

        // When
        var result = await stub.Client().GetSubscriptionItemAsync(SubscriptionId, Token);

        // Then
        Assert.Equal(new PaddleSubscriptionItem(PaddleSettings.ScaleMonthly, 4), result.Value);
    }

    [Theory]
    [InlineData("")]
    [InlineData("<html>Maintenance</html>")]
    [InlineData("[]")]
    [InlineData("{}")]
    [InlineData("{\"items\":[{\"price\":{\"id\":\"pri_fake_starter_monthly\"},\"quantity\":3}]}")]
    [InlineData("{\"data\":null}")]
    [InlineData("{\"data\":[{\"items\":[{\"price\":{\"id\":\"pri_fake_starter_monthly\"},\"quantity\":3}]}]}")]
    [InlineData("{\"data\":{\"id\":\"sub_fake_0001\",\"status\":\"active\"}}")]
    [InlineData("{\"data\":{\"items\":null}}")]
    [InlineData("{\"data\":{\"items\":[]}}")]
    [InlineData("{\"data\":{\"items\":{\"price\":{\"id\":\"pri_fake_starter_monthly\"},\"quantity\":3}}}")]
    [InlineData("{\"data\":{\"items\":[\"pri_fake_starter_monthly\"]}}")]
    [InlineData("{\"data\":{\"items\":[{\"quantity\":3}]}}")]
    [InlineData("{\"data\":{\"items\":[{\"price\":null,\"quantity\":3}]}}")]
    [InlineData("{\"data\":{\"items\":[{\"price\":\"pri_fake_starter_monthly\",\"quantity\":3}]}}")]
    [InlineData("{\"data\":{\"items\":[{\"price\":{\"id\":null},\"quantity\":3}]}}")]
    [InlineData("{\"data\":{\"items\":[{\"price\":{\"id\":\"\"},\"quantity\":3}]}}")]
    [InlineData("{\"data\":{\"items\":[{\"price\":{\"id\":17},\"quantity\":3}]}}")]
    [InlineData("{\"data\":{\"items\":[{\"price_id\":\"pri_fake_starter_monthly\",\"quantity\":3}]}}")]
    [InlineData("{\"data\":{\"items\":[{\"price\":{\"id\":\"pri_fake_starter_monthly\"}}]}}")]
    [InlineData("{\"data\":{\"items\":[{\"price\":{\"id\":\"pri_fake_starter_monthly\"},\"quantity\":null}]}}")]
    [InlineData("{\"data\":{\"items\":[{\"price\":{\"id\":\"pri_fake_starter_monthly\"},\"quantity\":\"3\"}]}}")]
    [InlineData("{\"data\":{\"items\":[{\"price\":{\"id\":\"pri_fake_starter_monthly\"},\"quantity\":0}]}}")]
    [InlineData("{\"data\":{\"items\":[{\"price\":{\"id\":\"pri_fake_starter_monthly\"},\"quantity\":-2}]}}")]
    [InlineData("{\"data\":{\"items\":[{\"price\":{\"id\":\"pri_fake_starter_monthly\"},\"quantity\":2.5}]}}")]
    [InlineData("{\"data\":{\"items\":[{\"price\":{\"id\":\"pri_fake_starter_monthly\"},\"quantity\":3000000000}]}}")]
    public async Task GivenA2xxWithoutAFirstItemOfAPriceAndSeats_WhenASubscriptionsItemIsRead_ThenItIsUnavailable(
        string answer)
    {
        // Given: an answer that holds no first item, or one without its price's id or a whole number of seats of at
        // least one
        using var stub = PaddleStub.Start();
        stub.Handler.Answer(HttpMethod.Get, s_subscriptionPath, HttpStatusCode.OK, answer);

        // When
        var result = await stub.Client().GetSubscriptionItemAsync(SubscriptionId, Token);

        // Then: never a price or a number of seats by a guess (FR-CL-06)
        Assert.Equal((BillingOutcomes.Unavailable, null, null), (result.Outcome, result.ErrorCode, result.Value));
    }

    [Fact]
    public async Task GivenPaddleRefusesOrFails_WhenASubscriptionsItemIsRead_ThenTheOutcomeIsTheClients()
    {
        // Given
        using var stub = PaddleStub.Start();
        stub.Handler.Answer(HttpMethod.Get, s_subscriptionPath, HttpStatusCode.NotFound,
            PaddleStub.Error("not_found"));
        stub.Handler.Answer(HttpMethod.Get, s_subscriptionPath, HttpStatusCode.TooManyRequests,
            PaddleStub.Error("too_many_requests"));
        stub.Handler.Answer(HttpMethod.Get, s_subscriptionPath, HttpStatusCode.BadRequest, "Bad Request",
            "text/plain");
        stub.Handler.Answer(HttpMethod.Get, s_subscriptionPath, HttpStatusCode.InternalServerError);
        stub.Handler.AnswerTimeout(HttpMethod.Get, s_subscriptionPath);
        stub.Handler.AnswerNetworkFailure(HttpMethod.Get, s_subscriptionPath);
        var client = stub.Client();

        // When
        var unknown = await client.GetSubscriptionItemAsync(SubscriptionId, Token);
        var limited = await client.GetSubscriptionItemAsync(SubscriptionId, Token);
        var refused = await client.GetSubscriptionItemAsync(SubscriptionId, Token);
        var failed = await client.GetSubscriptionItemAsync(SubscriptionId, Token);
        var timedOut = await client.GetSubscriptionItemAsync(SubscriptionId, Token);
        var unreachable = await client.GetSubscriptionItemAsync(SubscriptionId, Token);

        // Then (FR-CL-02 – FR-CL-05)
        Assert.Equal((BillingOutcomes.Rejected, "not_found"), (unknown.Outcome, unknown.ErrorCode));
        Assert.Equal((BillingOutcomes.Rejected, "too_many_requests"), (limited.Outcome, limited.ErrorCode));
        Assert.Equal((BillingOutcomes.Rejected, null), (refused.Outcome, refused.ErrorCode));
        Assert.Equal(BillingOutcomes.Unavailable, failed.Outcome);
        Assert.Equal(BillingOutcomes.Unavailable, timedOut.Outcome);
        Assert.Equal(BillingOutcomes.Unavailable, unreachable.Outcome);
        Assert.All(new[] { unknown, limited, refused, failed, timedOut, unreachable },
            result => Assert.Null(result.Value));
    }

    [Fact]
    public async Task GivenAnIdWithCharactersOfAnAddress_WhenASubscriptionsItemIsRead_ThenTheIdIsEscaped()
    {
        // Given
        const string id = "sub fake/0001?status=active&x#y";
        using var stub = PaddleStub.Start();
        stub.Handler.Answer(HttpMethod.Get, PaddleStub.SubscriptionPath(id), HttpStatusCode.OK,
            PaddleStub.Subscription(id, PaddleSettings.StarterMonthly, 1));

        // When
        var result = await stub.Client().GetSubscriptionItemAsync(id, Token);

        // Then: one path segment, and no query
        Assert.Equal(BillingOutcomes.Ok, result.Outcome);
        var request = Assert.Single(stub.Requests);
        Assert.Equal(("/subscriptions/sub%20fake%2F0001%3Fstatus%3Dactive%26x%23y", ""),
            (request.Path, request.Query));
    }

    [Fact]
    public async Task GivenAnItem_WhenASubscriptionsItemsAreReplaced_ThenItIsPatchedProratedImmediately()
    {
        // Given
        using var stub = PaddleStub.Start();
        stub.Handler.Answer(HttpMethod.Patch, s_subscriptionPath, HttpStatusCode.OK,
            PaddleStub.Subscription(SubscriptionId, PaddleSettings.GrowthYearly, 7));

        // When
        var result = await stub.Client().ReplaceSubscriptionItemAsync(SubscriptionId,
            new PaddleSubscriptionItem(PaddleSettings.GrowthYearly, 7), Token);

        // Then (FR-SU-02)
        Assert.Equal((BillingOutcomes.Ok, true, null), (result.Outcome, result.Value, result.ErrorCode));

        // And: one PATCH /subscriptions/{id} with the whole item list, the one item, and how the change is billed,
        // and nothing else
        var request = Assert.Single(stub.Requests);
        Assert.Equal((HttpMethod.Patch, s_subscriptionPath, ""), (request.Method, request.Path, request.Query));
        Assert.StartsWith("application/json", request.Headers["Content-Type"]);
        Assert.Equal(
            "{\"items\":[{\"price_id\":\"pri_fake_growth_yearly\",\"quantity\":7}]," +
            "\"proration_billing_mode\":\"prorated_immediately\"}", request.Body);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("{\"data\":null}")]
    [InlineData("{\"data\":{\"id\":\"sub_fake_0001\"}}")]
    public async Task GivenA2xxInJson_WhenASubscriptionsItemsAreReplaced_ThenItIsDoneWhateverTheAnswerHolds(
        string answer)
    {
        // Given: the change asks for nothing back; Paddle's 2xx is its word that the items were replaced
        using var stub = PaddleStub.Start();
        stub.Handler.Answer(HttpMethod.Patch, s_subscriptionPath, HttpStatusCode.OK, answer);

        // When
        var result = await stub.Client().ReplaceSubscriptionItemAsync(SubscriptionId, s_item, Token);

        // Then (FR-CL-01)
        Assert.Equal((BillingOutcomes.Ok, true), (result.Outcome, result.Value));
    }

    [Theory]
    [InlineData("")]
    [InlineData("<html>Maintenance</html>")]
    [InlineData("{\"data\":")]
    public async Task GivenA2xxThatIsNotJson_WhenASubscriptionsItemsAreReplaced_ThenItIsUnavailable(string answer)
    {
        // Given: an answer that is not Paddle's
        using var stub = PaddleStub.Start();
        stub.Handler.Answer(HttpMethod.Patch, s_subscriptionPath, HttpStatusCode.OK, answer);

        // When
        var result = await stub.Client().ReplaceSubscriptionItemAsync(SubscriptionId, s_item, Token);

        // Then (FR-CL-06)
        Assert.Equal((BillingOutcomes.Unavailable, null, false), (result.Outcome, result.ErrorCode, result.Value));
    }

    [Fact]
    public async Task GivenPaddleRefusesOrFails_WhenASubscriptionsItemsAreReplaced_ThenTheOutcomeIsTheClients()
    {
        // Given
        using var stub = PaddleStub.Start();
        stub.Handler.Answer(HttpMethod.Patch, s_subscriptionPath, HttpStatusCode.BadRequest,
            PaddleStub.Error("subscription_update_when_canceled"));
        stub.Handler.Answer(HttpMethod.Patch, s_subscriptionPath, HttpStatusCode.NotFound,
            PaddleStub.Error("not_found"));
        stub.Handler.Answer(HttpMethod.Patch, s_subscriptionPath, HttpStatusCode.TooManyRequests,
            PaddleStub.Error("too_many_requests"));
        stub.Handler.Answer(HttpMethod.Patch, s_subscriptionPath, HttpStatusCode.BadRequest, "Bad Request",
            "text/plain");
        stub.Handler.Answer(HttpMethod.Patch, s_subscriptionPath, HttpStatusCode.InternalServerError);
        stub.Handler.AnswerTimeout(HttpMethod.Patch, s_subscriptionPath);
        stub.Handler.AnswerNetworkFailure(HttpMethod.Patch, s_subscriptionPath);
        var client = stub.Client();

        // When
        var canceled = await client.ReplaceSubscriptionItemAsync(SubscriptionId, s_item, Token);
        var unknown = await client.ReplaceSubscriptionItemAsync(SubscriptionId, s_item, Token);
        var limited = await client.ReplaceSubscriptionItemAsync(SubscriptionId, s_item, Token);
        var refused = await client.ReplaceSubscriptionItemAsync(SubscriptionId, s_item, Token);
        var failed = await client.ReplaceSubscriptionItemAsync(SubscriptionId, s_item, Token);
        var timedOut = await client.ReplaceSubscriptionItemAsync(SubscriptionId, s_item, Token);
        var unreachable = await client.ReplaceSubscriptionItemAsync(SubscriptionId, s_item, Token);

        // Then (FR-CL-02 – FR-CL-05)
        Assert.Equal((BillingOutcomes.Rejected, "subscription_update_when_canceled"),
            (canceled.Outcome, canceled.ErrorCode));
        Assert.Equal((BillingOutcomes.Rejected, "not_found"), (unknown.Outcome, unknown.ErrorCode));
        Assert.Equal((BillingOutcomes.Rejected, "too_many_requests"), (limited.Outcome, limited.ErrorCode));
        Assert.Equal((BillingOutcomes.Rejected, null), (refused.Outcome, refused.ErrorCode));
        Assert.Equal((BillingOutcomes.Unavailable, null), (failed.Outcome, failed.ErrorCode));
        Assert.Equal(BillingOutcomes.Unavailable, timedOut.Outcome);
        Assert.Equal(BillingOutcomes.Unavailable, unreachable.Outcome);
        Assert.All(new[] { canceled, unknown, limited, refused, failed, timedOut, unreachable },
            result => Assert.False(result.Value));
    }

    [Fact]
    public async Task GivenAnIdWithCharactersOfAnAddress_WhenASubscriptionsItemsAreReplaced_ThenTheIdIsEscaped()
    {
        // Given
        const string id = "sub fake/0001?status=active&x#y";
        using var stub = PaddleStub.Start();
        stub.Handler.Answer(HttpMethod.Patch, PaddleStub.SubscriptionPath(id), HttpStatusCode.OK,
            PaddleStub.Subscription(id, s_item.PriceId, s_item.Quantity));

        // When
        var result = await stub.Client().ReplaceSubscriptionItemAsync(id, s_item, Token);

        // Then: one path segment, and no query
        Assert.Equal(BillingOutcomes.Ok, result.Outcome);
        var request = Assert.Single(stub.Requests);
        Assert.Equal(("/subscriptions/sub%20fake%2F0001%3Fstatus%3Dactive%26x%23y", ""),
            (request.Path, request.Query));
    }

    [Theory]
    [InlineData(PaddleClient.Immediately, "{\"effective_from\":\"immediately\"}", false)]
    [InlineData(PaddleClient.NextBillingPeriod, "{\"effective_from\":\"next_billing_period\"}", true)]
    public async Task GivenWhenItTakesEffect_WhenASubscriptionIsCanceled_ThenPaddleIsAskedToCancelItThen(
        string effectiveFrom, string body, bool scheduled)
    {
        // Given: Paddle answers the subscription, canceled, or still active with its cancellation scheduled
        using var stub = PaddleStub.Start();
        stub.Handler.Answer(HttpMethod.Post, s_subscriptionCancelPath, HttpStatusCode.OK,
            PaddleStub.CanceledSubscription(SubscriptionId, scheduled));

        // When
        var result = await stub.Client().CancelSubscriptionAsync(SubscriptionId, effectiveFrom, Token);

        // Then (FR-SU-06, FR-SU-10)
        Assert.Equal((BillingOutcomes.Ok, true, null), (result.Outcome, result.Value, result.ErrorCode));

        // And: one POST /subscriptions/{id}/cancel that says when, and nothing else
        var request = Assert.Single(stub.Requests);
        Assert.Equal((HttpMethod.Post, s_subscriptionCancelPath, ""), (request.Method, request.Path, request.Query));
        Assert.Equal("/subscriptions/sub_fake_0001/cancel", request.Path);
        Assert.StartsWith("application/json", request.Headers["Content-Type"]);
        Assert.Equal($"Bearer {PaddleSettings.ApiKey}", request.Headers["Authorization"]);
        Assert.Equal(body, request.Body);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("{\"data\":null}")]
    [InlineData("{\"data\":{\"id\":\"sub_fake_0001\",\"status\":\"active\",\"scheduled_change\":null}}")]
    public async Task GivenA2xxInJson_WhenASubscriptionIsCanceled_ThenItIsDoneWhateverTheAnswerHolds(string answer)
    {
        // Given: the cancellation asks for nothing back; Paddle's 2xx is its word that the subscription is canceled,
        // or will be at the end of its period
        using var stub = PaddleStub.Start();
        stub.Handler.Answer(HttpMethod.Post, s_subscriptionCancelPath, HttpStatusCode.OK, answer);

        // When
        var result = await stub.Client().CancelSubscriptionAsync(SubscriptionId, PaddleClient.Immediately, Token);

        // Then (FR-CL-01)
        Assert.Equal((BillingOutcomes.Ok, true), (result.Outcome, result.Value));
    }

    [Theory]
    [InlineData("")]
    [InlineData("<html>Maintenance</html>")]
    [InlineData("{\"data\":")]
    public async Task GivenA2xxThatIsNotJson_WhenASubscriptionIsCanceled_ThenItIsUnavailable(string answer)
    {
        // Given: an answer that is not Paddle's
        using var stub = PaddleStub.Start();
        stub.Handler.Answer(HttpMethod.Post, s_subscriptionCancelPath, HttpStatusCode.OK, answer);

        // When
        var result = await stub.Client().CancelSubscriptionAsync(SubscriptionId, PaddleClient.Immediately, Token);

        // Then (FR-CL-06)
        Assert.Equal((BillingOutcomes.Unavailable, null, false), (result.Outcome, result.ErrorCode, result.Value));
    }

    [Fact]
    public async Task GivenPaddleRefusesOrFails_WhenASubscriptionIsCanceled_ThenTheOutcomeIsTheClients()
    {
        // Given: every 4xx is a refusal, whatever its code: none is read as a subscription that is canceled already
        using var stub = PaddleStub.Start();
        stub.Handler.Answer(HttpMethod.Post, s_subscriptionCancelPath, HttpStatusCode.BadRequest,
            PaddleStub.Error("subscription_is_canceled_action_invalid"));
        stub.Handler.Answer(HttpMethod.Post, s_subscriptionCancelPath, HttpStatusCode.Conflict,
            PaddleStub.Error("subscription_locked_renewal"));
        stub.Handler.Answer(HttpMethod.Post, s_subscriptionCancelPath, HttpStatusCode.NotFound,
            PaddleStub.Error("not_found"));
        stub.Handler.Answer(HttpMethod.Post, s_subscriptionCancelPath, HttpStatusCode.TooManyRequests,
            PaddleStub.Error("too_many_requests"));
        stub.Handler.Answer(HttpMethod.Post, s_subscriptionCancelPath, HttpStatusCode.BadRequest, "Bad Request",
            "text/plain");
        stub.Handler.Answer(HttpMethod.Post, s_subscriptionCancelPath, HttpStatusCode.InternalServerError);
        stub.Handler.Answer(HttpMethod.Post, s_subscriptionCancelPath, HttpStatusCode.ServiceUnavailable);
        stub.Handler.AnswerTimeout(HttpMethod.Post, s_subscriptionCancelPath);
        stub.Handler.AnswerNetworkFailure(HttpMethod.Post, s_subscriptionCancelPath);
        var client = stub.Client();

        // When
        var canceled = await client.CancelSubscriptionAsync(SubscriptionId, PaddleClient.Immediately, Token);
        var locked = await client.CancelSubscriptionAsync(SubscriptionId, PaddleClient.Immediately, Token);
        var unknown = await client.CancelSubscriptionAsync(SubscriptionId, PaddleClient.NextBillingPeriod, Token);
        var limited = await client.CancelSubscriptionAsync(SubscriptionId, PaddleClient.Immediately, Token);
        var refused = await client.CancelSubscriptionAsync(SubscriptionId, PaddleClient.Immediately, Token);
        var failed = await client.CancelSubscriptionAsync(SubscriptionId, PaddleClient.Immediately, Token);
        var down = await client.CancelSubscriptionAsync(SubscriptionId, PaddleClient.NextBillingPeriod, Token);
        var timedOut = await client.CancelSubscriptionAsync(SubscriptionId, PaddleClient.Immediately, Token);
        var unreachable = await client.CancelSubscriptionAsync(SubscriptionId, PaddleClient.Immediately, Token);

        // Then (FR-SU-06, FR-CL-02 – FR-CL-05)
        Assert.Equal((BillingOutcomes.Rejected, "subscription_is_canceled_action_invalid"),
            (canceled.Outcome, canceled.ErrorCode));
        Assert.Equal((BillingOutcomes.Rejected, "subscription_locked_renewal"), (locked.Outcome, locked.ErrorCode));
        Assert.Equal((BillingOutcomes.Rejected, "not_found"), (unknown.Outcome, unknown.ErrorCode));
        Assert.Equal((BillingOutcomes.Rejected, "too_many_requests"), (limited.Outcome, limited.ErrorCode));
        Assert.Equal((BillingOutcomes.Rejected, null), (refused.Outcome, refused.ErrorCode));
        Assert.Equal((BillingOutcomes.Unavailable, null), (failed.Outcome, failed.ErrorCode));
        Assert.Equal((BillingOutcomes.Unavailable, null), (down.Outcome, down.ErrorCode));
        Assert.Equal(BillingOutcomes.Unavailable, timedOut.Outcome);
        Assert.Equal(BillingOutcomes.Unavailable, unreachable.Outcome);
        Assert.All(new[] { canceled, locked, unknown, limited, refused, failed, down, timedOut, unreachable },
            result => Assert.False(result.Value));
    }

    [Fact]
    public async Task GivenAnIdWithCharactersOfAnAddress_WhenASubscriptionIsCanceled_ThenTheIdIsEscaped()
    {
        // Given
        const string id = "sub fake/0001?status=active&x#y";
        using var stub = PaddleStub.Start();
        stub.Handler.Answer(HttpMethod.Post, PaddleStub.SubscriptionCancelPath(id), HttpStatusCode.OK,
            PaddleStub.CanceledSubscription(id));

        // When
        var result = await stub.Client().CancelSubscriptionAsync(id, PaddleClient.Immediately, Token);

        // Then: one path segment before /cancel, and no query
        Assert.Equal(BillingOutcomes.Ok, result.Outcome);
        var request = Assert.Single(stub.Requests);
        Assert.Equal(("/subscriptions/sub%20fake%2F0001%3Fstatus%3Dactive%26x%23y/cancel", ""),
            (request.Path, request.Query));
    }

    [Theory]
    [InlineData("canceled", SubscriptionCancellationStates.Canceled)]
    [InlineData("active", SubscriptionCancellationStates.NotCanceled)]
    [InlineData("trialing", SubscriptionCancellationStates.NotCanceled)]
    [InlineData("past_due", SubscriptionCancellationStates.NotCanceled)]
    [InlineData("paused", SubscriptionCancellationStates.NotCanceled)]
    public async Task GivenASubscriptionInAStatusPaddleDocuments_WhenItsStateIsRead_ThenOnlyCanceledIsCanceled(
        string status, SubscriptionCancellationStates expected)
    {
        // Given
        using var stub = PaddleStub.Start();
        stub.Handler.Answer(HttpMethod.Get, s_subscriptionPath, HttpStatusCode.OK,
            PaddleStub.Subscription(SubscriptionId, PaddleSettings.StarterMonthly, 3, status));

        // When
        var result = await stub.Client().GetSubscriptionStateAsync(SubscriptionId, Token);

        // Then (FR-SU-07)
        Assert.Equal((BillingOutcomes.Ok, expected, null), (result.Outcome, result.Value, result.ErrorCode));

        // And: one GET /subscriptions/{id}, with the key, no query and no body
        var request = Assert.Single(stub.Requests);
        Assert.Equal((HttpMethod.Get, s_subscriptionPath, "", null),
            (request.Method, request.Path, request.Query, request.Body));
        Assert.Equal("/subscriptions/sub_fake_0001", request.Path);
        Assert.Equal($"Bearer {PaddleSettings.ApiKey}", request.Headers["Authorization"]);
        Assert.Empty(stub.Logs.Lines);
    }

    [Fact]
    public async Task GivenASubscriptionScheduledToCancel_WhenItsStateIsRead_ThenItIsNotCanceledYet()
    {
        // Given: canceled at the end of its period, a subscription keeps its status until Paddle ends it (FR-SU-10)
        using var stub = PaddleStub.Start();
        stub.Handler.Answer(HttpMethod.Get, s_subscriptionPath, HttpStatusCode.OK,
            PaddleStub.CanceledSubscription(SubscriptionId, true));

        // When
        var result = await stub.Client().GetSubscriptionStateAsync(SubscriptionId, Token);

        // Then: only Paddle's status says a subscription is canceled, never what is scheduled for it
        Assert.Equal((BillingOutcomes.Ok, SubscriptionCancellationStates.NotCanceled), (result.Outcome, result.Value));
    }

    [Theory]
    [InlineData("deleted")]
    [InlineData("inactive")]
    [InlineData("Canceled")]
    [InlineData("CANCELED")]
    [InlineData("cancelled")]
    [InlineData("canceled ")]
    [InlineData(" active")]
    [InlineData("")]
    public async Task GivenAStatusTheClientDoesNotKnow_WhenASubscriptionsStateIsRead_ThenItIsUnavailable(string status)
    {
        // Given: a status Paddle does not document, or not as Paddle writes it
        using var stub = PaddleStub.Start();
        stub.Handler.Answer(HttpMethod.Get, s_subscriptionPath, HttpStatusCode.OK,
            PaddleStub.Subscription(SubscriptionId, PaddleSettings.StarterMonthly, 3, status));

        // When
        var result = await stub.Client().GetSubscriptionStateAsync(SubscriptionId, Token);

        // Then: never Canceled nor NotCanceled by a guess; the status is logged with the path template (FR-SU-09)
        Assert.Equal((BillingOutcomes.Unavailable, null), (result.Outcome, result.ErrorCode));
        Assert.Equal($"Paddle answered GET /subscriptions/{{id}} with a status the package does not map: {status}",
            Assert.Single(stub.Logs.Lines).Message);
    }

    [Theory]
    [InlineData("")]
    [InlineData("<html>Maintenance</html>")]
    [InlineData("[]")]
    [InlineData("{}")]
    [InlineData("{\"status\":\"canceled\"}")]
    [InlineData("{\"data\":null}")]
    [InlineData("{\"data\":[]}")]
    [InlineData("{\"data\":[{\"id\":\"sub_fake_0001\",\"status\":\"canceled\"}]}")]
    [InlineData("{\"data\":{\"id\":\"sub_fake_0001\"}}")]
    [InlineData("{\"data\":{\"id\":\"sub_fake_0001\",\"status\":null}}")]
    [InlineData("{\"data\":{\"id\":\"sub_fake_0001\",\"status\":7}}")]
    [InlineData("{\"data\":{\"id\":\"sub_fake_0001\",\"status\":true}}")]
    [InlineData("{\"data\":{\"id\":\"sub_fake_0001\",\"status\":[\"canceled\"]}}")]
    [InlineData("{\"data\":{\"id\":\"sub_fake_0001\",\"status\":{\"value\":\"canceled\"}}}")]
    [InlineData("{\"data\":{\"id\":\"sub_fake_0001\",\"scheduled_change\":{\"action\":\"cancel\"}}}")]
    public async Task GivenA2xxWithoutAStatus_WhenASubscriptionsStateIsRead_ThenItIsUnavailable(string answer)
    {
        // Given: an answer that holds no subscription with a status in text
        using var stub = PaddleStub.Start();
        stub.Handler.Answer(HttpMethod.Get, s_subscriptionPath, HttpStatusCode.OK, answer);

        // When
        var result = await stub.Client().GetSubscriptionStateAsync(SubscriptionId, Token);

        // Then (FR-CL-06, FR-SU-08)
        Assert.Equal((BillingOutcomes.Unavailable, null), (result.Outcome, result.ErrorCode));
        Assert.Equal("Paddle answered GET /subscriptions/{id} with 200, but not what was asked",
            Assert.Single(stub.Logs.Lines).Message);
    }

    [Fact]
    public async Task GivenPaddleRefusesOrFails_WhenASubscriptionsStateIsRead_ThenItIsUnavailableWhateverPaddleSaid()
    {
        // Given: every refusal of Paddle's and every failure, each for a read of its own
        using var stub = PaddleStub.Start();
        stub.Handler.Answer(HttpMethod.Get, s_subscriptionPath, HttpStatusCode.NotFound,
            PaddleStub.Error("not_found"));
        stub.Handler.Answer(HttpMethod.Get, s_subscriptionPath, HttpStatusCode.Unauthorized,
            PaddleStub.Error("authentication_malformed", "authentication"));
        stub.Handler.Answer(HttpMethod.Get, s_subscriptionPath, HttpStatusCode.Forbidden,
            PaddleStub.Error("forbidden", "authentication"));
        stub.Handler.Answer(HttpMethod.Get, s_subscriptionPath, HttpStatusCode.Conflict,
            PaddleStub.Error("subscription_is_canceled_action_invalid"));
        stub.Handler.Answer(HttpMethod.Get, s_subscriptionPath, HttpStatusCode.TooManyRequests,
            PaddleStub.Error("too_many_requests"));
        stub.Handler.Answer(HttpMethod.Get, s_subscriptionPath, HttpStatusCode.BadRequest, "Bad Request",
            "text/plain");
        stub.Handler.Answer(HttpMethod.Get, s_subscriptionPath, HttpStatusCode.InternalServerError);
        stub.Handler.Answer(HttpMethod.Get, s_subscriptionPath, HttpStatusCode.ServiceUnavailable);
        stub.Handler.AnswerTimeout(HttpMethod.Get, s_subscriptionPath);
        stub.Handler.AnswerNetworkFailure(HttpMethod.Get, s_subscriptionPath);
        var client = stub.Client();
        var results = new List<BillingResult<SubscriptionCancellationStates>>();

        // When
        for (var read = 0; read < 10; read++)
        {
            results.Add(await client.GetSubscriptionStateAsync(SubscriptionId, Token));
        }

        // Then (FR-SU-08): a 4xx is no word of Paddle's that the subscription is canceled, not for an id it does not
        // know nor for a code that says canceled, and it is not answered Rejected either: its code is not carried
        Assert.All(results, result =>
            Assert.Equal((BillingOutcomes.Unavailable, null), (result.Outcome, result.ErrorCode)));
        Assert.Equal(10, stub.Requests.Count);
        Assert.Empty(stub.Handler.UnmatchedRequests);

        // And (FR-CL-09): each is logged as what Paddle did, by the path template
        Assert.Equal(
            new[]
            {
                "Paddle refused GET /subscriptions/{id} with 404 not_found",
                "Paddle refused GET /subscriptions/{id} with 401 authentication_malformed",
                "Paddle refused GET /subscriptions/{id} with 403 forbidden",
                "Paddle refused GET /subscriptions/{id} with 409 subscription_is_canceled_action_invalid",
                "Paddle refused GET /subscriptions/{id} with 429 too_many_requests",
                "Paddle refused GET /subscriptions/{id} with 400 and no error code",
                "Paddle failed GET /subscriptions/{id} with 500", "Paddle failed GET /subscriptions/{id} with 503",
                "Paddle timed out on GET /subscriptions/{id}", "Paddle was unreachable on GET /subscriptions/{id}"
            }, stub.Logs.Lines.Select(line => line.Message));
    }

    [Fact]
    public async Task GivenAnIdWithCharactersOfAnAddress_WhenASubscriptionsStateIsRead_ThenTheIdIsEscaped()
    {
        // Given
        const string id = "sub fake/0001?status=canceled&x#y";
        using var stub = PaddleStub.Start();
        stub.Handler.Answer(HttpMethod.Get, PaddleStub.SubscriptionPath(id), HttpStatusCode.OK,
            PaddleStub.Subscription(id, PaddleSettings.StarterMonthly, 1, "paused"));

        // When
        var result = await stub.Client().GetSubscriptionStateAsync(id, Token);

        // Then: one path segment, and no query
        Assert.Equal((BillingOutcomes.Ok, SubscriptionCancellationStates.NotCanceled), (result.Outcome, result.Value));
        var request = Assert.Single(stub.Requests);
        Assert.Equal(("/subscriptions/sub%20fake%2F0001%3Fstatus%3Dcanceled%26x%23y", ""),
            (request.Path, request.Query));
    }

    [Fact]
    public async Task GivenACustomer_WhenAPortalSessionIsCreated_ThenItIsPostedAndItsOverviewAddressIsAnswered()
    {
        // Given: Paddle answers the session it created
        using var stub = PaddleStub.Start();
        stub.Handler.Answer(HttpMethod.Post, s_portalPath, HttpStatusCode.Created,
            PaddleStub.PortalSession(CustomerId));

        // When: for the customer alone
        var result = await stub.Client().CreatePortalSessionAsync(CustomerId, null, Token);

        // Then (FR-PT-02, FR-CL-01): the general overview address, as Paddle wrote it
        Assert.Equal((BillingOutcomes.Ok, null), (result.Outcome, result.ErrorCode));
        Assert.Equal(new Uri(PaddleStub.PortalOverviewUrl), result.Value);
        Assert.Equal(PaddleStub.PortalOverviewUrl, result.Value!.OriginalString);

        // And (FR-PT-01): one POST /customers/{id}/portal-sessions, with the key and an empty object for a body
        var request = Assert.Single(stub.Requests);
        Assert.Equal((HttpMethod.Post, s_portalPath, ""), (request.Method, request.Path, request.Query));
        Assert.Equal("/customers/ctm_fake_0001/portal-sessions", request.Path);
        Assert.StartsWith("application/json", request.Headers["Content-Type"]);
        Assert.Equal($"Bearer {PaddleSettings.ApiKey}", request.Headers["Authorization"]);
        Assert.Equal("{}", request.Body);
        Assert.Empty(stub.Logs.Lines);
    }

    [Fact]
    public async Task GivenASubscription_WhenAPortalSessionIsCreated_ThenItIsTheOneSubscriptionIdSent()
    {
        // Given: Paddle answers the session with that subscription's links beside the general overview address
        using var stub = PaddleStub.Start();
        stub.Handler.Answer(HttpMethod.Post, s_portalPath, HttpStatusCode.Created,
            PaddleStub.PortalSession(CustomerId, [SubscriptionId]));

        // When
        var result = await stub.Client().CreatePortalSessionAsync(CustomerId, SubscriptionId, Token);

        // Then (FR-PT-01): subscription_ids with the one id
        Assert.Equal("{\"subscription_ids\":[\"sub_fake_0001\"]}", Assert.Single(stub.Requests).Body);

        // And (FR-PT-02): the general overview address is still what is answered
        Assert.Equal(BillingOutcomes.Ok, result.Outcome);
        Assert.Equal(PaddleStub.PortalOverviewUrl, result.Value!.OriginalString);
    }

    [Theory]
    [InlineData("https://customer-portal.paddle.com/cpl_fake_0001?action=overview&token=pga_fake_token_0001")]
    [InlineData("https://sandbox-customer-portal.paddle.com/cpl_fake_0001")]
    [InlineData("HTTPS://Portal.Example.com/billing")]
    [InlineData("http://localhost:8080/portal?token=pga_fake_token_0001")]
    public async Task GivenAnOverviewThatIsAWebAddress_WhenAPortalSessionIsCreated_ThenItIsAnswered(string overview)
    {
        // Given: an absolute web address, which is all an overview address is held to, as a checkout's is
        using var stub = PaddleStub.Start();
        stub.Handler.Answer(HttpMethod.Post, s_portalPath, HttpStatusCode.Created,
            PaddleStub.PortalSession(CustomerId, overviewUrl: overview));

        // When
        var result = await stub.Client().CreatePortalSessionAsync(CustomerId, null, Token);

        // Then
        Assert.Equal(BillingOutcomes.Ok, result.Outcome);
        Assert.True(result.Value!.IsAbsoluteUri);
        Assert.Equal(overview, result.Value.OriginalString);
    }

    [Theory]
    [InlineData("")]
    [InlineData("<html>Maintenance</html>")]
    [InlineData("[]")]
    [InlineData("{}")]
    [InlineData("{\"urls\":{\"general\":{\"overview\":\"https://sandbox-customer-portal.paddle.com/cpl_fake\"}}}")]
    [InlineData("{\"data\":null}")]
    [InlineData("{\"data\":[{\"urls\":{\"general\":{\"overview\":\"https://portal.example.com/c\"}}}]}")]
    [InlineData("{\"data\":{\"id\":\"cpls_fake_0001\",\"customer_id\":\"ctm_fake_0001\"}}")]
    [InlineData("{\"data\":{\"urls\":null}}")]
    [InlineData("{\"data\":{\"urls\":\"https://sandbox-customer-portal.paddle.com/cpl_fake\"}}")]
    [InlineData("{\"data\":{\"urls\":{\"general\":null}}}")]
    [InlineData("{\"data\":{\"urls\":{\"general\":\"https://sandbox-customer-portal.paddle.com/cpl_fake\"}}}")]
    [InlineData("{\"data\":{\"urls\":{\"general\":{}}}}")]
    [InlineData("{\"data\":{\"urls\":{\"general\":{\"overview\":null}}}}")]
    [InlineData("{\"data\":{\"urls\":{\"general\":{\"overview\":7}}}}")]
    [InlineData("{\"data\":{\"urls\":{\"general\":{\"overview\":[\"https://portal.example.com/c\"]}}}}")]
    [InlineData("{\"data\":{\"urls\":{\"general\":{\"overview\":{\"url\":\"https://portal.example.com/c\"}}}}}")]
    [InlineData("{\"data\":{\"urls\":{\"general\":{\"overview\":\"\"}}}}")]
    [InlineData("{\"data\":{\"urls\":{\"general\":{\"overview\":\"   \"}}}}")]
    [InlineData("{\"data\":{\"urls\":{\"general\":{\"overview\":\"/cpl_fake?action=overview\"}}}}")]
    [InlineData("{\"data\":{\"urls\":{\"general\":{\"overview\":\"customer-portal.paddle.com/cpl_fake\"}}}}")]
    [InlineData("{\"data\":{\"urls\":{\"general\":{\"overview\":\"//customer-portal.paddle.com/cpl_fake\"}}}}")]
    [InlineData("{\"data\":{\"urls\":{\"general\":{\"overview\":\"ftp://customer-portal.paddle.com/cpl_fake\"}}}}")]
    [InlineData("{\"data\":{\"urls\":{\"general\":{\"overview\":\"file:///cpl_fake\"}}}}")]
    [InlineData("{\"data\":{\"urls\":{\"general\":{\"overview\":\"javascript:alert(1)\"}}}}")]
    [InlineData("{\"data\":{\"urls\":{\"general\":{\"overview\":\"mailto:ada@example.com\"}}}}")]
    [InlineData("{\"data\":{\"urls\":{\"overview\":\"https://sandbox-customer-portal.paddle.com/cpl_fake\"}}}")]
    [InlineData("{\"data\":{\"urls\":{\"general\":{},\"subscriptions\":[{\"id\":\"sub_fake_0001\"," +
                "\"view_subscription\":\"https://sandbox-customer-portal.paddle.com/cpl_fake\"}]}}}")]
    public async Task GivenA2xxWithoutAnOverviewAddress_WhenAPortalSessionIsCreated_ThenItIsUnavailable(string answer)
    {
        // Given: an answer that holds no session with a general overview address that is an absolute web address
        using var stub = PaddleStub.Start();
        stub.Handler.Answer(HttpMethod.Post, s_portalPath, HttpStatusCode.Created, answer);

        // When
        var result = await stub.Client().CreatePortalSessionAsync(CustomerId, SubscriptionId, Token);

        // Then (FR-CL-06): no address is answered that Paddle did not give as the overview's, and none that a
        // browser would not open as a page
        Assert.Equal((BillingOutcomes.Unavailable, null, null), (result.Outcome, result.ErrorCode, result.Value));
        Assert.Equal("Paddle answered POST /customers/{id}/portal-sessions with 201, but not what was asked",
            Assert.Single(stub.Logs.Lines).Message);
    }

    [Fact]
    public async Task GivenPaddleRefusesOrFails_WhenAPortalSessionIsCreated_ThenTheOutcomeIsTheClients()
    {
        // Given: every refusal of Paddle's and every failure, each for a call of its own
        using var stub = PaddleStub.Start();
        stub.Handler.Answer(HttpMethod.Post, s_portalPath, HttpStatusCode.NotFound, PaddleStub.Error("not_found"));
        stub.Handler.Answer(HttpMethod.Post, s_portalPath, HttpStatusCode.Forbidden,
            PaddleStub.Error("forbidden", "authentication"));
        stub.Handler.Answer(HttpMethod.Post, s_portalPath, HttpStatusCode.Unauthorized,
            PaddleStub.Error("authentication_malformed", "authentication"));
        stub.Handler.Answer(HttpMethod.Post, s_portalPath, HttpStatusCode.TooManyRequests,
            PaddleStub.Error("too_many_requests"));
        stub.Handler.Answer(HttpMethod.Post, s_portalPath, HttpStatusCode.BadRequest, "Bad Request", "text/plain");
        stub.Handler.Answer(HttpMethod.Post, s_portalPath, HttpStatusCode.InternalServerError);
        stub.Handler.Answer(HttpMethod.Post, s_portalPath, HttpStatusCode.ServiceUnavailable);
        stub.Handler.AnswerTimeout(HttpMethod.Post, s_portalPath);
        stub.Handler.AnswerNetworkFailure(HttpMethod.Post, s_portalPath);
        var client = stub.Client();
        var results = new List<BillingResult<Uri>>();

        // When
        for (var call = 0; call < 9; call++)
        {
            results.Add(await client.CreatePortalSessionAsync(CustomerId, call % 2 == 0 ? null : SubscriptionId,
                Token));
        }

        // Then (FR-CL-02 – FR-CL-05)
        Assert.Equal(
            new (BillingOutcomes, string?)[]
            {
                (BillingOutcomes.Rejected, "not_found"), (BillingOutcomes.Rejected, "forbidden"),
                (BillingOutcomes.Rejected, "authentication_malformed"),
                (BillingOutcomes.Rejected, "too_many_requests"), (BillingOutcomes.Rejected, null),
                (BillingOutcomes.Unavailable, null), (BillingOutcomes.Unavailable, null),
                (BillingOutcomes.Unavailable, null), (BillingOutcomes.Unavailable, null)
            }, results.Select(result => (result.Outcome, result.ErrorCode)));
        Assert.All(results, result => Assert.Null(result.Value));
        Assert.Equal(9, stub.Requests.Count);
        Assert.Empty(stub.Handler.UnmatchedRequests);

        // And (FR-CL-09): each is logged as what Paddle did, by the path template
        Assert.Equal(
            new[]
            {
                "Paddle refused POST /customers/{id}/portal-sessions with 404 not_found",
                "Paddle refused POST /customers/{id}/portal-sessions with 403 forbidden",
                "Paddle refused POST /customers/{id}/portal-sessions with 401 authentication_malformed",
                "Paddle refused POST /customers/{id}/portal-sessions with 429 too_many_requests",
                "Paddle refused POST /customers/{id}/portal-sessions with 400 and no error code",
                "Paddle failed POST /customers/{id}/portal-sessions with 500",
                "Paddle failed POST /customers/{id}/portal-sessions with 503",
                "Paddle timed out on POST /customers/{id}/portal-sessions",
                "Paddle was unreachable on POST /customers/{id}/portal-sessions"
            }, stub.Logs.Lines.Select(line => line.Message));
    }

    [Fact]
    public async Task GivenAnIdWithCharactersOfAnAddress_WhenAPortalSessionIsCreated_ThenTheIdIsEscaped()
    {
        // Given
        const string id = "ctm fake/0001?status=active&x#y";
        using var stub = PaddleStub.Start();
        stub.Handler.Answer(HttpMethod.Post, PaddleStub.PortalSessionsPath(id), HttpStatusCode.Created,
            PaddleStub.PortalSession(id));

        // When
        var result = await stub.Client().CreatePortalSessionAsync(id, null, Token);

        // Then: one path segment before /portal-sessions, and no query
        Assert.Equal(BillingOutcomes.Ok, result.Outcome);
        var request = Assert.Single(stub.Requests);
        Assert.Equal(("/customers/ctm%20fake%2F0001%3Fstatus%3Dactive%26x%23y/portal-sessions", ""),
            (request.Path, request.Query));
    }

    [Theory]
    [InlineData("trialing", SubscriptionStates.Trialing)]
    [InlineData("active", SubscriptionStates.Active)]
    [InlineData("past_due", SubscriptionStates.PastDue)]
    [InlineData("paused", SubscriptionStates.Paused)]
    [InlineData("canceled", SubscriptionStates.Canceled)]
    [InlineData("deleted", SubscriptionStates.Unknown)]
    [InlineData("Active", SubscriptionStates.Unknown)]
    [InlineData("canceled ", SubscriptionStates.Unknown)]
    [InlineData("", SubscriptionStates.Unknown)]
    public void GivenASubscriptionsStatus_WhenItsStateIsAsked_ThenPaddlesFiveMapOneToOneAndAnyOtherIsUnknown(
        string status, SubscriptionStates expected)
    {
        // Then: the one map of Paddle's subscription statuses, which a webhook's reading and the read of whether a
        // subscription is canceled share (FR-WH-08, FR-SU-07)
        Assert.Equal(expected, PaddleClient.SubscriptionStateOf(status));
    }

    [Theory]
    [InlineData("txn_fake_0001", true)]
    [InlineData("...", true)]
    [InlineData(".txn", true)]
    [InlineData("txn.", true)]
    [InlineData("a/../b", true)]
    [InlineData("%2E%2E", true)]
    [InlineData(" ", true)]
    [InlineData("", false)]
    [InlineData(".", false)]
    [InlineData("..", false)]
    public void GivenAnId_WhenItIsAskedWhetherItIsOneSegment_ThenOnlyTheEmptyAndTheDotSegmentsAreNot(string id,
        bool expected)
    {
        // Then: escaped, every id is one segment of a path, but the empty one, which names the collection, and the
        // two an address resolves away, which name the collection and what is above it
        Assert.Equal(expected, PaddleClient.IsOneSegment(id));
    }

    [Fact]
    public async Task GivenAPriceMap_WhenThePricesAreRead_ThenPaddleIsAskedForItsIdsAndEachPriceIsAnswered()
    {
        // Given: Paddle lists the prices asked for, newest first, each in its one currency
        using var stub = PaddleStub.Start();
        stub.Handler.Answer(HttpMethod.Get, PaddleStub.PricesPath, HttpStatusCode.OK, PaddleStub.PricePage(
        [
            PaddleStub.PriceEntity(PaddleSettings.Ebook, "1900", "EUR", null),
            PaddleStub.PriceEntity(PaddleSettings.ScaleYearly, "990000", "USD", "year"),
            PaddleStub.PriceEntity(PaddleSettings.ScaleMonthly, "99000"),
            PaddleStub.PriceEntity(PaddleSettings.GrowthYearly, "490000", "BRL", "year"),
            PaddleStub.PriceEntity(PaddleSettings.GrowthMonthly, "49000", "BRL"),
            PaddleStub.PriceEntity(PaddleSettings.StarterYearly, "29000", "USD", "year"),
            PaddleStub.PriceEntity(PaddleSettings.StarterMonthly)
        ]));

        // When
        var result = await stub.Client().GetPricesAsync(s_prices, Token);

        // Then (FR-PR-02, FR-PR-04, FR-CL-01): each price under what its id maps to, a product's with no cycle, with
        // the one amount of its unit_price, never an override's, in the order Paddle listed them
        Assert.Equal((BillingOutcomes.Ok, null), (result.Outcome, result.ErrorCode));
        Assert.Equal(
            new[]
            {
                Priced("ebook", null, 1900, "EUR"), Priced("scale", BillingCycles.Yearly, 990000, "USD"),
                Priced("scale", BillingCycles.Monthly, 99000, "USD"),
                Priced("growth", BillingCycles.Yearly, 490000, "BRL"),
                Priced("growth", BillingCycles.Monthly, 49000, "BRL"),
                Priced("starter", BillingCycles.Yearly, 29000, "USD"),
                Priced("starter", BillingCycles.Monthly, 2900, "USD")
            }, result.Value);
        Assert.All(result.Value!, price => Assert.Single(price.Amounts));

        // And (FR-PR-01, FR-CL-12): one GET /prices, filtered by every id of the map in the map's order, fifty to a
        // page, with the key and no body
        var request = Assert.Single(stub.Requests);
        Assert.Equal((HttpMethod.Get, "/prices", null), (request.Method, request.Path, request.Body));
        Assert.Equal(
            "?id=pri_fake_starter_monthly,pri_fake_starter_yearly,pri_fake_growth_monthly,pri_fake_growth_yearly," +
            "pri_fake_scale_monthly,pri_fake_scale_yearly,pri_fake_ebook&per_page=50", request.Query);
        Assert.Equal($"Bearer {PaddleSettings.ApiKey}", request.Headers["Authorization"]);
        Assert.Empty(stub.Logs.Lines);
    }

    [Fact]
    public async Task GivenPricesWithNothingAroundThem_WhenTheyAreRead_ThenTheAmountsAreParsedFromStrings()
    {
        // Given: an answer with the prices alone and nothing about its pages, as the tests of the implementation
        // this package was extracted from wrote one
        using var stub = PaddleStub.Start();
        stub.Handler.Answer(HttpMethod.Get, PaddleStub.PricesPath, HttpStatusCode.OK, Listing(
            Entry(PaddleSettings.StarterMonthly, "{\"amount\":\"2900\",\"currency_code\":\"USD\"}"),
            Entry(PaddleSettings.StarterYearly, "{\"amount\":\"29000\",\"currency_code\":\"USD\"}")));

        // When
        var result = await stub.Client().GetPricesAsync(s_prices, Token);

        // Then: read, and the last page, since nothing says another follows
        Assert.Equal(BillingOutcomes.Ok, result.Outcome);
        Assert.Equal(
            new[]
            {
                Priced("starter", BillingCycles.Monthly, 2900, "USD"),
                Priced("starter", BillingCycles.Yearly, 29000, "USD")
            }, result.Value);
        Assert.Single(stub.Requests);
    }

    [Theory]
    [InlineData("0", "USD", 0, "USD")]
    [InlineData("007", "USD", 7, "USD")]
    [InlineData("9223372036854775807", "JPY", long.MaxValue, "JPY")]
    [InlineData("2900", "usd", 2900, "USD")]
    [InlineData("2900", "Brl", 2900, "BRL")]
    public async Task GivenAnAmountOfDigitsAndACurrencyOfThreeLetters_WhenThePricesAreRead_ThenTheyAreReported(
        string amount, string currency, long minorUnits, string reported)
    {
        // Given
        using var stub = PaddleStub.Start();
        stub.Handler.Answer(HttpMethod.Get, PaddleStub.PricesPath, HttpStatusCode.OK,
            PaddleStub.PricePage([PaddleStub.PriceEntity(PaddleSettings.StarterMonthly, amount, currency)]));

        // When
        var result = await stub.Client().GetPricesAsync(s_prices, Token);

        // Then (FR-PR-04): a whole number of minor units, zero included, and the currency in upper case
        Assert.Equal(BillingOutcomes.Ok, result.Outcome);
        var listed = Assert.Single(Assert.Single(result.Value!).Amounts);
        Assert.Equal((minorUnits, reported), (listed.Amount, listed.CurrencyCode));
    }

    [Theory]
    [InlineData("{\"id\":\"pri_fake_not_mapped\",\"unit_price\":{\"amount\":\"1\",\"currency_code\":\"USD\"}}")]
    [InlineData("{\"id\":\"pri_fake_not_mapped\"}")]
    [InlineData("{\"id\":\"pri_fake_not_mapped\",\"unit_price\":null}")]
    [InlineData("{\"id\":\"pri_fake_not_mapped\",\"unit_price\":{\"amount\":\"-1\",\"currency_code\":\"US dollars\"}}")]
    [InlineData("{\"id\":\"PRI_FAKE_STARTER_MONTHLY\",\"unit_price\":{\"amount\":9,\"currency_code\":7}}")]
    [InlineData("{\"id\":\" pri_fake_starter_monthly\",\"unit_price\":\"free\"}")]
    public async Task GivenAPriceThatIsNotInTheMap_WhenThePricesAreRead_ThenItIsLeftOutUnread(string unmapped)
    {
        // Given: between two mapped prices, one whose id the map does not hold, exactly as written
        using var stub = PaddleStub.Start();
        stub.Handler.Answer(HttpMethod.Get, PaddleStub.PricesPath, HttpStatusCode.OK, Listing(
            Entry(PaddleSettings.GrowthMonthly, "{\"amount\":\"4900\",\"currency_code\":\"USD\"}"), unmapped,
            Entry(PaddleSettings.GrowthYearly, "{\"amount\":\"49000\",\"currency_code\":\"USD\"}")));

        // When
        var result = await stub.Client().GetPricesAsync(s_prices, Token);

        // Then (FR-PR-03): left out, whatever its amount and its currency are, which are not read
        Assert.Equal(BillingOutcomes.Ok, result.Outcome);
        Assert.Equal(
            new[]
            {
                Priced("growth", BillingCycles.Monthly, 4900, "USD"),
                Priced("growth", BillingCycles.Yearly, 49000, "USD")
            }, result.Value);
        Assert.Empty(stub.Logs.Lines);
    }

    [Fact]
    public async Task GivenNoPriceOfTheMapIsListed_WhenThePricesAreRead_ThenTheAnswerIsOkWithNone()
    {
        // Given: Paddle lists nothing, as for prices that are archived
        using var stub = PaddleStub.Start();
        stub.Handler.Answer(HttpMethod.Get, PaddleStub.PricesPath, HttpStatusCode.OK, PaddleStub.PricePage([]));

        // When
        var result = await stub.Client().GetPricesAsync(s_prices, Token);

        // Then: what Paddle listed, which is nothing
        Assert.Equal(BillingOutcomes.Ok, result.Outcome);
        Assert.Empty(result.Value!);
        Assert.Single(stub.Requests);
    }

    [Theory]
    [InlineData("null")]
    [InlineData("{}")]
    [InlineData("\"free\"")]
    [InlineData("[\"2900\",\"USD\"]")]
    [InlineData("{\"currency_code\":\"USD\"}")]
    [InlineData("{\"amount\":null,\"currency_code\":\"USD\"}")]
    [InlineData("{\"amount\":2900,\"currency_code\":\"USD\"}")]
    [InlineData("{\"amount\":\"\",\"currency_code\":\"USD\"}")]
    [InlineData("{\"amount\":\"29.00\",\"currency_code\":\"USD\"}")]
    [InlineData("{\"amount\":\"-2900\",\"currency_code\":\"USD\"}")]
    [InlineData("{\"amount\":\"+2900\",\"currency_code\":\"USD\"}")]
    [InlineData("{\"amount\":\" 2900\",\"currency_code\":\"USD\"}")]
    [InlineData("{\"amount\":\"2900 \",\"currency_code\":\"USD\"}")]
    [InlineData("{\"amount\":\"2,900\",\"currency_code\":\"USD\"}")]
    [InlineData("{\"amount\":\"29e2\",\"currency_code\":\"USD\"}")]
    [InlineData("{\"amount\":\"0x1F\",\"currency_code\":\"USD\"}")]
    [InlineData("{\"amount\":\"9223372036854775808\",\"currency_code\":\"USD\"}")]
    [InlineData("{\"amount\":{\"value\":\"2900\"},\"currency_code\":\"USD\"}")]
    [InlineData("{\"amount\":\"2900\"}")]
    [InlineData("{\"amount\":\"2900\",\"currency_code\":null}")]
    [InlineData("{\"amount\":\"2900\",\"currency_code\":840}")]
    [InlineData("{\"amount\":\"2900\",\"currency_code\":\"\"}")]
    [InlineData("{\"amount\":\"2900\",\"currency_code\":\"US\"}")]
    [InlineData("{\"amount\":\"2900\",\"currency_code\":\"USDX\"}")]
    [InlineData("{\"amount\":\"2900\",\"currency_code\":\"U$D\"}")]
    [InlineData("{\"amount\":\"2900\",\"currency_code\":\"840\"}")]
    [InlineData("{\"amount\":\"2900\",\"currency_code\":\"US \"}")]
    [InlineData("{\"amount\":\"2900\",\"currency_code\":\"ÜSD\"}")]
    [InlineData("{\"amount\":\"2900\",\"currency_code\":[\"USD\"]}")]
    public async Task GivenAMappedPriceWithoutAReadableAmountOrCurrency_WhenThePricesAreRead_ThenItIsUnavailable(
        string unitPrice)
    {
        // Given: a price of the map, after one that reads, whose unit_price holds no amount that is a string of
        // digits within a whole number's range, or no currency of three letters
        using var stub = PaddleStub.Start();
        stub.Handler.Answer(HttpMethod.Get, PaddleStub.PricesPath, HttpStatusCode.OK, Listing(
            Entry(PaddleSettings.StarterMonthly, "{\"amount\":\"2900\",\"currency_code\":\"USD\"}"),
            Entry(PaddleSettings.StarterYearly, unitPrice)));

        // When
        var result = await stub.Client().GetPricesAsync(s_prices, Token);

        // Then (FR-PR-05, FR-CL-06): no list with a price guessed or missing, and nothing thrown
        Assert.Equal((BillingOutcomes.Unavailable, null, null), (result.Outcome, result.ErrorCode, result.Value));
        Assert.Equal("Paddle answered GET /prices with 200, but not what was asked",
            Assert.Single(stub.Logs.Lines).Message);
    }

    [Fact]
    public async Task GivenAMappedPriceWithoutAUnitPrice_WhenThePricesAreRead_ThenItIsUnavailable()
    {
        // Given: a price of the map with its overrides alone
        using var stub = PaddleStub.Start();
        stub.Handler.Answer(HttpMethod.Get, PaddleStub.PricesPath, HttpStatusCode.OK, Listing(
            $"{{\"id\":\"{PaddleSettings.Ebook}\",\"unit_price_overrides\":[{{\"country_codes\":[\"BR\"]," +
            "\"unit_price\":{\"amount\":\"14900\",\"currency_code\":\"BRL\"}}]}"));

        // When
        var result = await stub.Client().GetPricesAsync(s_prices, Token);

        // Then (FR-PR-05): an override's amount never stands in for the price's own
        Assert.Equal(BillingOutcomes.Unavailable, result.Outcome);
        Assert.Single(stub.Logs.Lines);
    }

    [Theory]
    [InlineData("null")]
    [InlineData("\"pri_fake_starter_monthly\"")]
    [InlineData("[]")]
    [InlineData("7")]
    [InlineData("{}")]
    [InlineData("{\"unit_price\":{\"amount\":\"2900\",\"currency_code\":\"USD\"}}")]
    [InlineData("{\"id\":null,\"unit_price\":{\"amount\":\"2900\",\"currency_code\":\"USD\"}}")]
    [InlineData("{\"id\":7,\"unit_price\":{\"amount\":\"2900\",\"currency_code\":\"USD\"}}")]
    [InlineData("{\"id\":\"\",\"unit_price\":{\"amount\":\"2900\",\"currency_code\":\"USD\"}}")]
    [InlineData("{\"id\":[\"pri_fake_starter_monthly\"],\"unit_price\":{\"amount\":\"2900\",\"currency_code\":\"USD\"}}")]
    public async Task GivenAListedPriceWithoutAReadableId_WhenThePricesAreRead_ThenItIsUnavailable(string entry)
    {
        // Given: among prices that read, one that cannot be told from a price of the map
        using var stub = PaddleStub.Start();
        stub.Handler.Answer(HttpMethod.Get, PaddleStub.PricesPath, HttpStatusCode.OK, Listing(
            Entry(PaddleSettings.StarterMonthly, "{\"amount\":\"2900\",\"currency_code\":\"USD\"}"), entry,
            Entry(PaddleSettings.StarterYearly, "{\"amount\":\"29000\",\"currency_code\":\"USD\"}")));

        // When
        var result = await stub.Client().GetPricesAsync(s_prices, Token);

        // Then (FR-PR-05)
        Assert.Equal((BillingOutcomes.Unavailable, null, null), (result.Outcome, result.ErrorCode, result.Value));
        Assert.Equal("Paddle answered GET /prices with 200, but not what was asked",
            Assert.Single(stub.Logs.Lines).Message);
    }

    [Theory]
    [InlineData("")]
    [InlineData("<html>Maintenance</html>")]
    [InlineData("[]")]
    [InlineData("{}")]
    [InlineData("{\"data\":null}")]
    [InlineData("{\"data\":{}}")]
    [InlineData("{\"data\":\"pri_fake_starter_monthly\"}")]
    [InlineData("{\"data\":{\"id\":\"pri_fake_starter_monthly\"," +
                "\"unit_price\":{\"amount\":\"2900\",\"currency_code\":\"USD\"}}}")]
    [InlineData("{\"prices\":[]}")]
    public async Task GivenA2xxThatListsNothing_WhenThePricesAreRead_ThenItIsUnavailable(string answer)
    {
        // Given: an answer that is no list of prices
        using var stub = PaddleStub.Start();
        stub.Handler.Answer(HttpMethod.Get, PaddleStub.PricesPath, HttpStatusCode.OK, answer);

        // When
        var result = await stub.Client().GetPricesAsync(s_prices, Token);

        // Then (FR-CL-06)
        Assert.Equal((BillingOutcomes.Unavailable, null, null), (result.Outcome, result.ErrorCode, result.Value));
        Assert.Equal("Paddle answered GET /prices with 200, but not what was asked",
            Assert.Single(stub.Logs.Lines).Message);
    }

    [Fact]
    public async Task GivenPricesOverSeveralPages_WhenTheyAreRead_ThenEachPageIsAskedAfterTheLastPriceOfTheOneBefore()
    {
        // Given: three pages. Each says another follows but the last, and gives an address for it, as Paddle always
        // does: here one that is not Paddle's, with a cursor that is not the page's
        const string elsewhere = "https://elsewhere.example/prices?after=pri_fake_not_the_cursor";
        using var stub = PaddleStub.Start();
        stub.Handler.Answer(HttpMethod.Get, PaddleStub.PricesPath, HttpStatusCode.OK, PaddleStub.PricePage(
        [
            PaddleStub.PriceEntity(PaddleSettings.Ebook, "1900", interval: null),
            PaddleStub.PriceEntity(PaddleSettings.ScaleYearly, "990000", interval: "year"),
            PaddleStub.PriceEntity(PaddleSettings.ScaleMonthly, "99000")
        ], true, elsewhere));
        stub.Handler.Answer(HttpMethod.Get, PaddleStub.PricesPath, HttpStatusCode.OK, PaddleStub.PricePage(
        [
            PaddleStub.PriceEntity(PaddleSettings.GrowthYearly, "490000", interval: "year"),
            PaddleStub.PriceEntity("pri_fake_not_mapped", "1")
        ], true, elsewhere));
        stub.Handler.Answer(HttpMethod.Get, PaddleStub.PricesPath, HttpStatusCode.OK, PaddleStub.PricePage(
        [
            PaddleStub.PriceEntity(PaddleSettings.StarterMonthly)
        ], false, elsewhere));

        // When
        var result = await stub.Client().GetPricesAsync(s_prices, Token);

        // Then (FR-PR-01): every page's prices, in the order they came
        Assert.Equal(BillingOutcomes.Ok, result.Outcome);
        Assert.Equal(
            new[]
            {
                Priced("ebook", null, 1900, "USD"), Priced("scale", BillingCycles.Yearly, 990000, "USD"),
                Priced("scale", BillingCycles.Monthly, 99000, "USD"),
                Priced("growth", BillingCycles.Yearly, 490000, "USD"),
                Priced("starter", BillingCycles.Monthly, 2900, "USD")
            }, result.Value);

        // And: the same listing each time, after the id of the last price of the page before, in the map or not;
        // the address a page gives for the next is never asked for
        const string listing =
            "?id=pri_fake_starter_monthly,pri_fake_starter_yearly,pri_fake_growth_monthly,pri_fake_growth_yearly," +
            "pri_fake_scale_monthly,pri_fake_scale_yearly,pri_fake_ebook&per_page=50";
        Assert.Equal(
            new[]
            {
                listing, $"{listing}&after=pri_fake_scale_monthly", $"{listing}&after=pri_fake_not_mapped"
            }, stub.Requests.Select(request => request.Query));
        Assert.All(stub.Requests, request =>
        {
            Assert.Equal((HttpMethod.Get, "/prices"), (request.Method, request.Path));
            Assert.Equal($"Bearer {PaddleSettings.ApiKey}", request.Headers["Authorization"]);
            Assert.DoesNotContain("pri_fake_not_the_cursor", request.Query);
        });
        Assert.Empty(stub.Handler.UnmatchedRequests);
        Assert.Empty(stub.Logs.Lines);
    }

    [Fact]
    public async Task GivenAPageEndingInAnIdWithCharactersOfAnAddress_WhenTheNextIsAsked_ThenTheCursorIsEscaped()
    {
        // Given
        using var stub = PaddleStub.Start();
        stub.Handler.Answer(HttpMethod.Get, PaddleStub.PricesPath, HttpStatusCode.OK, PaddleStub.PricePage(
            [PaddleStub.PriceEntity(PaddleSettings.Ebook), PaddleStub.PriceEntity("pri fake/1&id=x#y")], true));
        stub.Handler.Answer(HttpMethod.Get, PaddleStub.PricesPath, HttpStatusCode.OK, PaddleStub.PricePage([]));

        // When
        var result = await stub.Client().GetPricesAsync(PlanMap.Parse($"ebook:{PaddleSettings.Ebook}", "prices"),
            Token);

        // Then: one value of the query, which adds no filter and ends none
        Assert.Equal(BillingOutcomes.Ok, result.Outcome);
        Assert.Equal(
            new[]
            {
                "?id=pri_fake_ebook&per_page=50",
                "?id=pri_fake_ebook&per_page=50&after=pri%20fake%2F1%26id%3Dx%23y"
            }, stub.Requests.Select(request => request.Query));
    }

    [Theory]
    [InlineData("{\"request_id\":\"req_fake\",\"pagination\":{\"per_page\":50,\"has_more\":false}}")]
    [InlineData("{\"pagination\":{\"has_more\":\"true\"}}")]
    [InlineData("{\"pagination\":{\"has_more\":1}}")]
    [InlineData("{\"pagination\":{\"has_more\":null}}")]
    [InlineData("{\"pagination\":{\"next\":\"https://sandbox-api.paddle.com/prices?after=pri_fake_ebook\"}}")]
    [InlineData("{\"pagination\":null}")]
    [InlineData("{\"pagination\":true}")]
    [InlineData("{\"has_more\":true}")]
    [InlineData("null")]
    [InlineData("true")]
    public async Task GivenAPageThatDoesNotSayAnotherFollows_WhenThePricesAreRead_ThenItIsTheLast(string meta)
    {
        // Given: only has_more, true, in meta.pagination asks for another page
        using var stub = PaddleStub.Start();
        stub.Handler.Answer(HttpMethod.Get, PaddleStub.PricesPath, HttpStatusCode.OK,
            $"{{\"data\":[{Entry(PaddleSettings.Ebook, "{\"amount\":\"1900\",\"currency_code\":\"USD\"}")}]," +
            $"\"meta\":{meta}}}");

        // When
        var result = await stub.Client().GetPricesAsync(s_prices, Token);

        // Then
        Assert.Equal(BillingOutcomes.Ok, result.Outcome);
        Assert.Equal(new[] { Priced("ebook", null, 1900, "USD") }, result.Value);
        Assert.Single(stub.Requests);
    }

    [Fact]
    public async Task GivenAnEmptyPageThatSaysAnotherFollows_WhenThePricesAreRead_ThenItIsUnavailable()
    {
        // Given: a page with no price to ask the next one after
        using var stub = PaddleStub.Start();
        stub.Handler.Answer(HttpMethod.Get, PaddleStub.PricesPath, HttpStatusCode.OK,
            PaddleStub.PricePage([PaddleStub.PriceEntity(PaddleSettings.Ebook)], true));
        stub.Handler.Answer(HttpMethod.Get, PaddleStub.PricesPath, HttpStatusCode.OK,
            PaddleStub.PricePage([], true));

        // When
        var result = await stub.Client().GetPricesAsync(s_prices, Token);

        // Then (FR-CL-06): the first listing is not asked for again, and no price is answered from a read cut short
        Assert.Equal((BillingOutcomes.Unavailable, null), (result.Outcome, result.Value));
        Assert.Equal(2, stub.Requests.Count);
        Assert.Equal("Paddle answered GET /prices with 200, but not what was asked",
            Assert.Single(stub.Logs.Lines).Message);
    }

    [Fact]
    public async Task GivenAsManyPagesAsIdsAndAnEmptyLast_WhenThePricesAreRead_ThenEveryPageIsRead()
    {
        // Given: two ids asked for, a price to a page, and Paddle saying another page follows each: the third is
        // empty and the last
        using var stub = PaddleStub.Start();
        stub.Handler.Answer(HttpMethod.Get, PaddleStub.PricesPath, HttpStatusCode.OK,
            PaddleStub.PricePage([PaddleStub.PriceEntity(PaddleSettings.StarterYearly, interval: "year")], true));
        stub.Handler.Answer(HttpMethod.Get, PaddleStub.PricesPath, HttpStatusCode.OK,
            PaddleStub.PricePage([PaddleStub.PriceEntity(PaddleSettings.StarterMonthly)], true));
        stub.Handler.Answer(HttpMethod.Get, PaddleStub.PricesPath, HttpStatusCode.OK, PaddleStub.PricePage([]));

        // When
        var result = await stub.Client().GetPricesAsync(s_starter, Token);

        // Then: a listing of two ids ends within three pages
        Assert.Equal(BillingOutcomes.Ok, result.Outcome);
        Assert.Equal(2, result.Value!.Count);
        Assert.Equal(3, stub.Requests.Count);
        Assert.Empty(stub.Logs.Lines);
    }

    [Fact]
    public async Task GivenAListingThatNeverEnds_WhenThePricesAreRead_ThenItIsUnavailableAfterOnePageMoreThanItsIds()
    {
        // Given: two ids asked for, and every page saying another follows, each with a price of its own
        using var stub = PaddleStub.Start();

        for (var page = 1; page <= 5; page++)
        {
            stub.Handler.Answer(HttpMethod.Get, PaddleStub.PricesPath, HttpStatusCode.OK,
                PaddleStub.PricePage([PaddleStub.PriceEntity($"pri_fake_endless_{page:D4}")], true));
        }

        // When
        var result = await stub.Client().GetPricesAsync(s_starter, Token);

        // Then: a listing filtered by two ids holds two prices at most, so it ends within two pages and an empty
        // third. A third that says a fourth follows is not what was asked, and the fourth is never asked for
        Assert.Equal((BillingOutcomes.Unavailable, null, null), (result.Outcome, result.ErrorCode, result.Value));
        Assert.Equal(3, stub.Requests.Count);
        Assert.Equal("Paddle answered GET /prices with 200, but not what was asked",
            Assert.Single(stub.Logs.Lines).Message);
    }

    [Fact]
    public async Task GivenPaddleRefusesOrFails_WhenThePricesAreRead_ThenTheOutcomeIsTheClients()
    {
        // Given: every refusal of Paddle's and every failure, each for a read of its own
        using var stub = PaddleStub.Start();
        stub.Handler.Answer(HttpMethod.Get, PaddleStub.PricesPath, HttpStatusCode.Unauthorized,
            PaddleStub.Error("authentication_malformed", "authentication"));
        stub.Handler.Answer(HttpMethod.Get, PaddleStub.PricesPath, HttpStatusCode.Forbidden,
            PaddleStub.Error("forbidden", "authentication"));
        stub.Handler.Answer(HttpMethod.Get, PaddleStub.PricesPath, HttpStatusCode.BadRequest,
            PaddleStub.Error("invalid_field"));
        stub.Handler.Answer(HttpMethod.Get, PaddleStub.PricesPath, HttpStatusCode.TooManyRequests,
            PaddleStub.Error("too_many_requests"));
        stub.Handler.Answer(HttpMethod.Get, PaddleStub.PricesPath, HttpStatusCode.BadRequest, "Bad Request",
            "text/plain");
        stub.Handler.Answer(HttpMethod.Get, PaddleStub.PricesPath, HttpStatusCode.InternalServerError);
        stub.Handler.Answer(HttpMethod.Get, PaddleStub.PricesPath, HttpStatusCode.ServiceUnavailable);
        stub.Handler.AnswerTimeout(HttpMethod.Get, PaddleStub.PricesPath);
        stub.Handler.AnswerNetworkFailure(HttpMethod.Get, PaddleStub.PricesPath);
        var client = stub.Client();
        var results = new List<BillingResult<IReadOnlyList<Price>>>();

        // When
        for (var call = 0; call < 9; call++)
        {
            results.Add(await client.GetPricesAsync(s_prices, Token));
        }

        // Then (FR-CL-02 – FR-CL-05)
        Assert.Equal(
            new (BillingOutcomes, string?)[]
            {
                (BillingOutcomes.Rejected, "authentication_malformed"), (BillingOutcomes.Rejected, "forbidden"),
                (BillingOutcomes.Rejected, "invalid_field"), (BillingOutcomes.Rejected, "too_many_requests"),
                (BillingOutcomes.Rejected, null), (BillingOutcomes.Unavailable, null),
                (BillingOutcomes.Unavailable, null), (BillingOutcomes.Unavailable, null),
                (BillingOutcomes.Unavailable, null)
            }, results.Select(result => (result.Outcome, result.ErrorCode)));
        Assert.All(results, result => Assert.Null(result.Value));
        Assert.Equal(9, stub.Requests.Count);
        Assert.Empty(stub.Handler.UnmatchedRequests);

        // And (FR-CL-09): each is logged as what Paddle did, by the path alone, without the ids it asked for
        Assert.Equal(
            new[]
            {
                "Paddle refused GET /prices with 401 authentication_malformed",
                "Paddle refused GET /prices with 403 forbidden", "Paddle refused GET /prices with 400 invalid_field",
                "Paddle refused GET /prices with 429 too_many_requests",
                "Paddle refused GET /prices with 400 and no error code", "Paddle failed GET /prices with 500",
                "Paddle failed GET /prices with 503", "Paddle timed out on GET /prices",
                "Paddle was unreachable on GET /prices"
            }, stub.Logs.Lines.Select(line => line.Message));
    }

    [Fact]
    public async Task GivenALaterPageThatIsRefusedOrFails_WhenThePricesAreRead_ThenThatIsTheWholeReadsOutcome()
    {
        // Given: a first page that reads and says another follows, and a second that Paddle refuses, fails, lets
        // time out or cannot be reached for, each for a read of its own
        using var stub = PaddleStub.Start();
        var first = PaddleStub.PricePage([PaddleStub.PriceEntity(PaddleSettings.Ebook, interval: null)], true);
        stub.Handler.Answer(HttpMethod.Get, PaddleStub.PricesPath, HttpStatusCode.OK, first);
        stub.Handler.Answer(HttpMethod.Get, PaddleStub.PricesPath, HttpStatusCode.Forbidden,
            PaddleStub.Error("forbidden", "authentication"));
        stub.Handler.Answer(HttpMethod.Get, PaddleStub.PricesPath, HttpStatusCode.OK, first);
        stub.Handler.Answer(HttpMethod.Get, PaddleStub.PricesPath, HttpStatusCode.BadGateway);
        stub.Handler.Answer(HttpMethod.Get, PaddleStub.PricesPath, HttpStatusCode.OK, first);
        stub.Handler.AnswerTimeout(HttpMethod.Get, PaddleStub.PricesPath);
        stub.Handler.Answer(HttpMethod.Get, PaddleStub.PricesPath, HttpStatusCode.OK, first);
        stub.Handler.AnswerNetworkFailure(HttpMethod.Get, PaddleStub.PricesPath);
        stub.Handler.Answer(HttpMethod.Get, PaddleStub.PricesPath, HttpStatusCode.OK, first);
        stub.Handler.Answer(HttpMethod.Get, PaddleStub.PricesPath, HttpStatusCode.OK, "{\"data\":null}");
        var client = stub.Client();
        var results = new List<BillingResult<IReadOnlyList<Price>>>();

        // When
        for (var call = 0; call < 5; call++)
        {
            results.Add(await client.GetPricesAsync(s_prices, Token));
        }

        // Then (UC-10 AF-03, AF-04): no list of the first page's prices alone
        Assert.Equal(
            new (BillingOutcomes, string?)[]
            {
                (BillingOutcomes.Rejected, "forbidden"), (BillingOutcomes.Unavailable, null),
                (BillingOutcomes.Unavailable, null), (BillingOutcomes.Unavailable, null),
                (BillingOutcomes.Unavailable, null)
            }, results.Select(result => (result.Outcome, result.ErrorCode)));
        Assert.All(results, result => Assert.Null(result.Value));
        Assert.Equal(10, stub.Requests.Count);
        Assert.Equal(5, stub.Logs.Lines.Count);
    }

    [Theory]
    [InlineData(25, new[] { 50 })]
    [InlineData(26, new[] { 50, 2 })]
    [InlineData(60, new[] { 50, 50, 20 })]
    public async Task GivenAMapOfManyIds_WhenThePricesAreRead_ThenTheyAreAskedForFiftyToARequest(int plans,
        int[] asked)
    {
        // Given: a map of two ids to a plan, and Paddle listing every price a request asks for
        var map = Plans(plans);
        using var stub = PaddleStub.Start();

        foreach (var ids in map.ProviderIds.Chunk(50))
        {
            stub.Handler.Answer(HttpMethod.Get, PaddleStub.PricesPath, HttpStatusCode.OK,
                PaddleStub.PricePage(ids.Reverse().Select(id => PaddleStub.PriceEntity(id))));
        }

        // When
        var result = await stub.Client().GetPricesAsync(map, Token);

        // Then: every price of the map, once
        Assert.Equal(BillingOutcomes.Ok, result.Outcome);
        Assert.Equal(plans * 2, result.Value!.Count);
        Assert.Equal(plans * 2, result.Value.Select(price => (price.Code, price.Cycle)).Distinct().Count());

        // And: no request asks for more than fifty ids, each id is asked for once, in the map's order, and each
        // request is a listing of its own, from its first page
        Assert.Equal(asked, stub.Requests.Select(request => IdsAsked(request).Length));
        Assert.Equal(map.ProviderIds, stub.Requests.SelectMany(IdsAsked));
        Assert.All(stub.Requests, request =>
        {
            Assert.EndsWith("&per_page=50", request.Query);
            Assert.DoesNotContain("after=", request.Query);
        });
        Assert.Empty(stub.Handler.UnmatchedRequests);
    }

    [Fact]
    public async Task GivenAMapOfManyIdsAndARequestThatFails_WhenThePricesAreRead_ThenNoOtherRequestFollows()
    {
        // Given: three requests' worth of ids, the second refused
        var map = Plans(60);
        using var stub = PaddleStub.Start();
        stub.Handler.Answer(HttpMethod.Get, PaddleStub.PricesPath, HttpStatusCode.OK,
            PaddleStub.PricePage(map.ProviderIds.Take(50).Select(id => PaddleStub.PriceEntity(id))));
        stub.Handler.Answer(HttpMethod.Get, PaddleStub.PricesPath, HttpStatusCode.TooManyRequests,
            PaddleStub.Error("too_many_requests"));

        // When
        var result = await stub.Client().GetPricesAsync(map, Token);

        // Then: the refusal is the read's answer, with none of the prices read before it
        Assert.Equal((BillingOutcomes.Rejected, "too_many_requests", null),
            (result.Outcome, result.ErrorCode, result.Value));
        Assert.Equal(2, stub.Requests.Count);
    }

    [Fact]
    public async Task GivenAnEmptyMap_WhenThePricesAreRead_ThenTheAnswerIsOkWithNoneAndPaddleIsNotAsked()
    {
        // Given: a map with no price, which leaves no id to ask for
        using var stub = PaddleStub.Start();

        // When
        var result = await stub.Client().GetPricesAsync(PlanMap.Parse(null, "prices"), Token);

        // Then: never a listing without its filter, which would be of every price of the account
        Assert.Equal(BillingOutcomes.Ok, result.Outcome);
        Assert.Empty(result.Value!);
        Assert.Empty(stub.Requests);
        Assert.Empty(stub.Logs.Lines);
    }

    [Fact]
    public async Task GivenIdsWithCharactersOfAnAddress_WhenThePricesAreRead_ThenEachIsEscapedInTheFilter()
    {
        // Given: ids no Paddle price has, which a map may still hold
        var map = PlanMap.Parse("plan:pri fake/1&per_page=1:pri_fake#2?x=y,product:pri_fake+3%2C", "prices");
        using var stub = PaddleStub.Start();
        stub.Handler.Answer(HttpMethod.Get, PaddleStub.PricesPath, HttpStatusCode.OK,
            PaddleStub.PricePage([PaddleStub.PriceEntity("pri_fake#2?x=y", interval: "year")]));

        // When
        var result = await stub.Client().GetPricesAsync(map, Token);

        // Then: three values of one filter, which add no other and end none
        Assert.Equal(new[] { Priced("plan", BillingCycles.Yearly, 2900, "USD") }, result.Value);
        Assert.Equal("?id=pri%20fake%2F1%26per_page%3D1,pri_fake%232%3Fx%3Dy,pri_fake%2B3%252C&per_page=50",
            Assert.Single(stub.Requests).Query);
    }

    [Fact]
    public async Task GivenTheCallersTokenIsCanceled_WhenThePricesAreRead_ThenTheCancellationIsTheCallers()
    {
        // Given: the one way a read throws
        using var stub = PaddleStub.Start();
        stub.Handler.Answer(HttpMethod.Get, PaddleStub.PricesPath, HttpStatusCode.OK, PaddleStub.PricePage([]));
        using var canceled = new CancellationTokenSource();
        await canceled.CancelAsync();

        // Then
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            stub.Client().GetPricesAsync(s_prices, canceled.Token));
    }
}
