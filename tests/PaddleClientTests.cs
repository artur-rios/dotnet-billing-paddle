using System.Net;
using System.Text.Json;
using ArturRios.Billing.Paddle.Tests.Support;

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

    // The item a plan change replaces a subscription's with.
    private static readonly PaddleSubscriptionItem s_item = new(PaddleSettings.GrowthYearly, 3);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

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
}
