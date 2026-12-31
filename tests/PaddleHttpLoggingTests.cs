using System.Net;
using ArturRios.Billing.Paddle.Tests.Support;
using ArturRios.Billing.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace ArturRios.Billing.Paddle.Tests;

/// <summary>
///     What Paddle's client logs, and what it never logs. <see cref="IHttpClientFactory" /> logs every request's full
///     address by default, and Paddle's addresses carry customer and subscription ids, which identify a paying person:
///     the client the registration builds keeps none of the factory's loggers (FR-CL-11). The registration is built as
///     an app builds it, logging everything, with a stub handler in place of the network. A call that is not Ok is
///     logged once, as a warning, with its method, its path template, the HTTP status and Paddle's error code, and
///     nothing else (FR-CL-09, FR-CL-10).
/// </summary>
[Trait("Category", "Unit")]
public sealed class PaddleHttpLoggingTests
{
    private const string Path = "/customers/ctm_fake_customer_not_to_be_logged/portal-sessions";
    private const string Key = "idempotency-key-not-to-be-logged";
    private const string Reference = "reference-not-to-be-logged";
    private const string Email = "not-to-be-logged@example.com";
    private const string CustomerId = "ctm_fake_customer_not_to_be_logged";
    private const string TransactionId = "txn_fake_transaction_not_to_be_logged";
    private const string SubscriptionId = "sub_fake_subscription_not_to_be_logged";
    private const string PortalToken = "pga_fake_token_not_to_be_logged";

    // A portal's general overview address: with its token, the customer's way into their billing.
    private const string PortalOverview =
        "https://sandbox-customer-portal.paddle.com/cpl_fake_portal_not_to_be_logged?action=overview" +
        $"&token={PortalToken}";

    // The id of a price Paddle lists last on a page, which the next page is asked for after.
    private const string PriceCursor = "pri_fake_cursor_not_to_be_logged";

    private static readonly CheckoutRequest s_checkout = CheckoutRequest.ForSubscription("starter",
        BillingCycles.Monthly, Reference, CheckoutStyles.Embedded, customerId: CustomerId, couponCode: "launch");

    private static readonly CheckoutRequest s_firstCheckout = CheckoutRequest.ForSubscription("starter",
        BillingCycles.Monthly, Reference, CheckoutStyles.Embedded, customerEmail: Email);

    private static readonly string s_transactionPath = PaddleStub.TransactionPath(TransactionId);

    private static readonly string s_subscriptionPath = PaddleStub.SubscriptionPath(SubscriptionId);

    private static readonly string s_subscriptionCancelPath = PaddleStub.SubscriptionCancelPath(SubscriptionId);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    // A stub whose transaction, with its customer, is read open: what a cancel finds before it cancels.
    private static PaddleStub Open()
    {
        var stub = PaddleStub.Start();
        stub.Handler.Answer(HttpMethod.Get, s_transactionPath, HttpStatusCode.OK,
            PaddleStub.Transaction(TransactionId, "ready", CustomerId));

        return stub;
    }

    // A stub whose subscription, with its customer, is read: what a plan change, or a quantity change, finds before it
    // changes it.
    private static PaddleStub Subscribed()
    {
        var stub = PaddleStub.Start();
        stub.Handler.Answer(HttpMethod.Get, s_subscriptionPath, HttpStatusCode.OK,
            PaddleStub.Subscription(SubscriptionId, PaddleSettings.StarterMonthly, 3));

        return stub;
    }

    private static Task<BillingResult<bool>> ChangePlanAsync(PaddleStub stub) =>
        stub.Provider().ChangePlanAsync(SubscriptionId, "growth", BillingCycles.Yearly, Key, Token);

    private static Task<BillingResult<bool>> ChangeQuantityAsync(PaddleStub stub) =>
        stub.Provider().ChangeQuantityAsync(SubscriptionId, 5, Key, Token);

    private static Task<BillingResult<bool>> CancelSubscriptionAsync(PaddleStub stub,
        SubscriptionCancellationTimings timing = SubscriptionCancellationTimings.Immediately) =>
        stub.Provider().CancelSubscriptionAsync(SubscriptionId, timing, Key, Token);

    private static Task<BillingResult<Uri>> OpenPortalAsync(PaddleStub stub, string? subscriptionId = SubscriptionId) =>
        stub.Provider().CreatePortalSessionAsync(CustomerId, subscriptionId, Token);

    private static Task<BillingResult<IReadOnlyList<Price>>> ReadPricesAsync(PaddleStub stub) =>
        stub.Provider().GetPricesAsync(Token);

    // The one line a failed call logs: a warning of the client's, with nothing but what its message shows.
    private static CapturedLog TheLine(PaddleStub stub, params string[] arguments)
    {
        var line = Assert.Single(stub.Logs.Lines);
        Assert.Equal((LogLevel.Warning, typeof(PaddleClient).FullName), (line.Level, line.Category));
        Assert.Null(line.Exception);
        Assert.Empty(line.Scopes);
        Assert.Equal(arguments.Append("{OriginalFormat}"), line.Arguments.Select(argument => argument.Key));
        NothingSensitive(stub);

        return line;
    }

    // Read whole, as the conformance kit reads a line: its message, its arguments, its scopes and its exception.
    private static void NothingSensitive(PaddleStub stub)
    {
        var logged = string.Join("\n", stub.Logs.Lines.Select(line =>
            $"{line.Message} {string.Join(" ", line.Arguments.Select(argument => argument.Value))} " +
            $"{string.Join(" ", line.Scopes)} {line.Exception}"));
        var proof = ReferenceProof.Sign(Reference, PaddleSettings.WebhookSecret);

        foreach (var sensitive in new[]
                 {
                     PaddleSettings.ApiKey, PaddleSettings.WebhookSecret, Key, Reference, proof, Email,
                     Uri.EscapeDataString(Email), CustomerId, TransactionId, SubscriptionId,
                     PaddleEvents.CustomerId, PaddleSettings.StarterMonthly, PaddleSettings.GrowthYearly,
                     PaddleSettings.LaunchDiscount, PaddleSettings.CheckoutUrl, "sandbox-api.paddle.com", "custom_data",
                     "price_id", PortalToken, "customer-portal.paddle.com", "cpl_fake_portal_not_to_be_logged",
                     PaddleStub.PortalToken, "subscription_ids", PaddleSettings.Ebook, PriceCursor, "per_page",
                     "after=", "?id"
                 })
        {
            Assert.DoesNotContain(sensitive, logged);
        }
    }

    [Fact]
    public async Task GivenPaddlesRegistration_WhenARequestGoesThroughItsClient_ThenTheClientFactoryLogsNothing()
    {
        // Given: Paddle's registration, logging everything, over a stub instead of the network
        var logs = new LogCapture();
        var handler = new ProgrammableHttpHandler();
        var services = new ServiceCollection();
        services.AddLogging(logging => logging.SetMinimumLevel(LogLevel.Trace).AddProvider(logs));
        services.AddPaddleBilling(PaddleSettings.Reader(PaddleSettings.Valid()), PaddleSettings.Prefix);
        services.AddHttpClient(PaddleBillingRegistration.HttpClientName)
            .ConfigurePrimaryHttpMessageHandler(() => handler);
        await using var provider = services.BuildServiceProvider();
        using var client = provider.GetRequiredService<IHttpClientFactory>()
            .CreateClient(PaddleBillingRegistration.HttpClientName);

        handler.Answer(HttpMethod.Get, Path, HttpStatusCode.OK, "{}");

        // When: a call whose address carries a customer's id
        using var response = await client.GetAsync(Path.TrimStart('/'), TestContext.Current.CancellationToken);

        // Then: the call went through the stub with the key, and nothing logged its address or its id
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var request = Assert.Single(handler.Requests);
        Assert.Equal(Path, request.Path);
        Assert.Equal($"Bearer {PaddleSettings.ApiKey}", request.Headers["Authorization"]);
        Assert.Empty(logs.Lines);
    }

    [Fact]
    public async Task GivenACallPaddleRefuses_WhenItIsLogged_ThenTheMethodPathTemplateStatusAndCodeAreAll()
    {
        // Given
        using var stub = PaddleStub.Start();
        stub.Handler.Answer(HttpMethod.Post, PaddleStub.TransactionsPath, HttpStatusCode.BadRequest,
            PaddleStub.Error("discount_expired"));

        // When
        await stub.Provider().CreateCheckoutAsync(s_checkout, Key, Token);

        // Then (FR-CL-09)
        var line = TheLine(stub, "Method", "Path", "Status", "ErrorCode");
        Assert.Equal("Paddle refused POST /transactions with 400 discount_expired", line.Message);
    }

    [Fact]
    public async Task GivenARefusalWithoutAnErrorCode_WhenItIsLogged_ThenTheLineSaysSo()
    {
        // Given: a refusal that is not Paddle's JSON, such as a proxy's, echoing what was sent
        using var stub = PaddleStub.Start();
        stub.Handler.Answer(HttpMethod.Post, PaddleStub.TransactionsPath, HttpStatusCode.Forbidden,
            $"<html>{PaddleSettings.ApiKey} {Reference}</html>", "text/html");

        // When
        await stub.Provider().CreateCheckoutAsync(s_checkout, Key, Token);

        // Then: never the body
        var line = TheLine(stub, "Method", "Path", "Status");
        Assert.Equal("Paddle refused POST /transactions with 403 and no error code", line.Message);
    }

    [Fact]
    public async Task GivenAFailureWhoseBodyEchoesTheRequest_WhenItIsLogged_ThenTheBodyIsNot()
    {
        // Given
        using var stub = PaddleStub.Start();
        stub.Handler.Answer(HttpMethod.Post, PaddleStub.TransactionsPath, HttpStatusCode.InternalServerError,
            $"{{\"echo\":\"{PaddleSettings.ApiKey} {Reference} {CustomerId}\"}}");

        // When
        await stub.Provider().CreateCheckoutAsync(s_checkout, Key, Token);

        // Then (FR-CL-10)
        var line = TheLine(stub, "Method", "Path", "Status");
        Assert.Equal("Paddle failed POST /transactions with 500", line.Message);
    }

    [Fact]
    public async Task GivenATimeout_WhenItIsLogged_ThenOnlyTheMethodAndThePathTemplateAre()
    {
        // Given
        using var stub = PaddleStub.Start();
        stub.Handler.AnswerTimeout(HttpMethod.Post, PaddleStub.TransactionsPath);

        // When
        await stub.Provider().CreateCheckoutAsync(s_checkout, Key, Token);

        // Then: not even the exception, whose message could carry more
        var line = TheLine(stub, "Method", "Path");
        Assert.Equal("Paddle timed out on POST /transactions", line.Message);
    }

    [Fact]
    public async Task GivenANetworkFailure_WhenItIsLogged_ThenOnlyTheMethodAndThePathTemplateAre()
    {
        // Given
        using var stub = PaddleStub.Start();
        stub.Handler.AnswerNetworkFailure(HttpMethod.Post, PaddleStub.TransactionsPath);

        // When
        await stub.Provider().CreateCheckoutAsync(s_checkout, Key, Token);

        // Then
        var line = TheLine(stub, "Method", "Path");
        Assert.Equal("Paddle was unreachable on POST /transactions", line.Message);
    }

    [Fact]
    public async Task GivenA2xxThatIsNotWhatWasAsked_WhenItIsLogged_ThenWhatItHeldIsNot()
    {
        // Given: a transaction with an id and no checkout address
        using var stub = PaddleStub.Start();
        stub.Handler.Answer(HttpMethod.Post, PaddleStub.TransactionsPath, HttpStatusCode.Created,
            $"{{\"data\":{{\"id\":\"{TransactionId}\",\"customer_id\":\"{CustomerId}\"}}}}");

        // When
        await stub.Provider().CreateCheckoutAsync(s_checkout, Key, Token);

        // Then
        var line = TheLine(stub, "Method", "Path", "Status");
        Assert.Equal("Paddle answered POST /transactions with 201, but not what was asked", line.Message);
    }

    [Fact]
    public async Task GivenTheSearchForACustomerFails_WhenItIsLogged_ThenTheEmailInItsQueryIsNot()
    {
        // Given: the email travels in the address, which is logged as its template, without the query
        using var stub = PaddleStub.Start();
        stub.Handler.Answer(HttpMethod.Get, PaddleStub.CustomersPath, HttpStatusCode.ServiceUnavailable);

        // When
        await stub.Provider().CreateCheckoutAsync(s_firstCheckout, Key, Token);

        // Then
        Assert.Contains(Uri.EscapeDataString(Email), Assert.Single(stub.Requests).Query);
        var line = TheLine(stub, "Method", "Path", "Status");
        Assert.Equal("Paddle failed GET /customers with 503", line.Message);
    }

    [Fact]
    public async Task GivenTheCustomerAppearsWhileItIsCreated_WhenTheRefusedCreateIsLogged_ThenTheEmailIsNot()
    {
        // Given: Paddle's refusal names the other customer's id in its detail, which is never read
        using var stub = PaddleStub.Start();
        stub.Handler.Answer(HttpMethod.Get, PaddleStub.CustomersPath, HttpStatusCode.OK, PaddleStub.Customers());
        stub.Handler.Answer(HttpMethod.Post, PaddleStub.CustomersPath, HttpStatusCode.Conflict,
            $"{{\"error\":{{\"code\":\"customer_already_exists\",\"detail\":\"It is {CustomerId}.\"}}}}");
        stub.Handler.Answer(HttpMethod.Get, PaddleStub.CustomersPath, HttpStatusCode.OK,
            PaddleStub.Customers((CustomerId, Email)));
        stub.Handler.Answer(HttpMethod.Post, PaddleStub.TransactionsPath, HttpStatusCode.Created,
            PaddleStub.Transaction(TransactionId, "ready", CustomerId));

        // When
        var result = await stub.Provider().CreateCheckoutAsync(s_firstCheckout, Key, Token);

        // Then: the checkout started, and the one refused call is the one line
        Assert.Equal(BillingOutcomes.Ok, result.Outcome);
        var line = TheLine(stub, "Method", "Path", "Status", "ErrorCode");
        Assert.Equal("Paddle refused POST /customers with 409 customer_already_exists", line.Message);
    }

    [Fact]
    public async Task GivenACheckoutThatStarts_WhenItsCallsAreMade_ThenNothingIsLogged()
    {
        // Given: the search for the customer, its creation and the transaction, all accepted
        using var stub = PaddleStub.Start();
        stub.Handler.Answer(HttpMethod.Get, PaddleStub.CustomersPath, HttpStatusCode.OK, PaddleStub.Customers());
        stub.Handler.Answer(HttpMethod.Post, PaddleStub.CustomersPath, HttpStatusCode.Created,
            PaddleStub.Customer(CustomerId, Email));
        stub.Handler.Answer(HttpMethod.Post, PaddleStub.TransactionsPath, HttpStatusCode.Created,
            PaddleStub.Transaction(TransactionId, "ready", CustomerId));

        // When
        var result = await stub.Provider().CreateCheckoutAsync(s_firstCheckout, Key, Token);

        // Then: the package logs only failures, and the client factory logs nothing (FR-CL-11)
        Assert.Equal(BillingOutcomes.Ok, result.Outcome);
        Assert.Equal(3, stub.Requests.Count);
        Assert.Empty(stub.Logs.Lines);
    }

    [Fact]
    public async Task GivenARequestTheLibraryRefuses_WhenItIsAnswered_ThenNothingIsLogged()
    {
        // Given
        using var stub = PaddleStub.Start();

        // When
        await stub.Provider().CreateCheckoutAsync(s_checkout with { Reference = new string('r', 201) }, Key, Token);
        await stub.Provider().CreateCheckoutAsync(s_checkout, "", Token);

        // Then
        Assert.Empty(stub.Logs.Lines);
    }

    [Fact]
    public async Task GivenAStatusThePackageDoesNotMap_WhenItIsLogged_ThenThePathTemplateAndTheStatusAreAll()
    {
        // Given: a transaction, with its customer, in a status Paddle does not document
        using var stub = PaddleStub.Start();
        stub.Handler.Answer(HttpMethod.Get, s_transactionPath, HttpStatusCode.OK,
            PaddleStub.Transaction(TransactionId, "pending", CustomerId));

        // When
        await stub.Provider().GetCheckoutStateAsync(TransactionId, Token);

        // Then (FR-CK-16): the status is Paddle's word, not the customer's, and the transaction's id is not logged
        var line = TheLine(stub, "Method", "Path", "RawStatus");
        Assert.Equal("Paddle answered GET /transactions/{id} with a status the package does not map: pending",
            line.Message);
    }

    [Fact]
    public async Task GivenAReadPaddleRefuses_WhenItIsLogged_ThenTheTransactionsIdInItsAddressIsNot()
    {
        // Given: Paddle's refusal names the transaction in its detail, which is never read
        using var stub = PaddleStub.Start();
        stub.Handler.Answer(HttpMethod.Get, s_transactionPath, HttpStatusCode.NotFound,
            $"{{\"error\":{{\"code\":\"not_found\",\"detail\":\"No {TransactionId}.\"}}}}");

        // When
        await stub.Provider().GetCheckoutStateAsync(TransactionId, Token);

        // Then (FR-CL-09, FR-CL-10)
        Assert.Equal(s_transactionPath, Assert.Single(stub.Requests).Path);
        var line = TheLine(stub, "Method", "Path", "Status", "ErrorCode");
        Assert.Equal("Paddle refused GET /transactions/{id} with 404 not_found", line.Message);
    }

    [Fact]
    public async Task GivenAReadThatFails_WhenItIsLogged_ThenOnlyTheMethodThePathTemplateAndTheStatusAre()
    {
        // Given: a failure, a timeout and an unreachable Paddle, each on a read of its own
        using var failing = PaddleStub.Start();
        failing.Handler.Answer(HttpMethod.Get, s_transactionPath, HttpStatusCode.BadGateway,
            $"{{\"echo\":\"{TransactionId} {PaddleSettings.ApiKey}\"}}");
        using var timingOut = PaddleStub.Start();
        timingOut.Handler.AnswerTimeout(HttpMethod.Get, s_transactionPath);
        using var unreachable = PaddleStub.Start();
        unreachable.Handler.AnswerNetworkFailure(HttpMethod.Get, s_transactionPath);

        // When
        await failing.Provider().GetCheckoutStateAsync(TransactionId, Token);
        await timingOut.Provider().GetCheckoutStateAsync(TransactionId, Token);
        await unreachable.Provider().GetCheckoutStateAsync(TransactionId, Token);

        // Then
        Assert.Equal("Paddle failed GET /transactions/{id} with 502",
            TheLine(failing, "Method", "Path", "Status").Message);
        Assert.Equal("Paddle timed out on GET /transactions/{id}", TheLine(timingOut, "Method", "Path").Message);
        Assert.Equal("Paddle was unreachable on GET /transactions/{id}",
            TheLine(unreachable, "Method", "Path").Message);
    }

    [Fact]
    public async Task GivenATransactionWithoutAStatus_WhenTheReadIsLogged_ThenWhatItHeldIsNot()
    {
        // Given
        using var stub = PaddleStub.Start();
        stub.Handler.Answer(HttpMethod.Get, s_transactionPath, HttpStatusCode.OK,
            $"{{\"data\":{{\"id\":\"{TransactionId}\",\"customer_id\":\"{CustomerId}\"}}}}");

        // When
        await stub.Provider().GetCheckoutStateAsync(TransactionId, Token);

        // Then
        var line = TheLine(stub, "Method", "Path", "Status");
        Assert.Equal("Paddle answered GET /transactions/{id} with 200, but not what was asked", line.Message);
    }

    [Fact]
    public async Task GivenACheckoutsStateThatIsRead_WhenPaddleAnswersIt_ThenNothingIsLogged()
    {
        // Given
        using var stub = PaddleStub.Start();
        stub.Handler.Answer(HttpMethod.Get, s_transactionPath, HttpStatusCode.OK,
            PaddleStub.Transaction(TransactionId, "paid", CustomerId));

        // When
        var result = await stub.Provider().GetCheckoutStateAsync(TransactionId, Token);

        // Then
        Assert.Equal(BillingOutcomes.Ok, result.Outcome);
        Assert.Empty(stub.Logs.Lines);
    }

    [Fact]
    public async Task GivenACancelPaddleRefuses_WhenItIsLogged_ThenTheTransactionsIdAndTheAppsKeyAreNot()
    {
        // Given: Paddle's refusal names the transaction in its detail, which is never read
        using var stub = Open();
        stub.Handler.Answer(HttpMethod.Patch, s_transactionPath, HttpStatusCode.BadRequest,
            $"{{\"error\":{{\"code\":\"transaction_immutable\",\"detail\":\"{TransactionId} is immutable.\"}}}}");

        // When
        await stub.Provider().CancelCheckoutAsync(TransactionId, Key, Token);

        // Then (FR-CL-09, FR-CL-10)
        Assert.Equal(new[] { s_transactionPath, s_transactionPath }, stub.Requests.Select(request => request.Path));
        var line = TheLine(stub, "Method", "Path", "Status", "ErrorCode");
        Assert.Equal("Paddle refused PATCH /transactions/{id} with 400 transaction_immutable", line.Message);
    }

    [Fact]
    public async Task GivenACancelThatFails_WhenItIsLogged_ThenOnlyTheMethodThePathTemplateAndTheStatusAre()
    {
        // Given: a failure, a timeout and an unreachable Paddle, each on the request that cancels
        using var failing = Open();
        failing.Handler.Answer(HttpMethod.Patch, s_transactionPath, HttpStatusCode.BadGateway,
            $"{{\"echo\":\"{TransactionId} {PaddleSettings.ApiKey} {Key}\"}}");
        using var timingOut = Open();
        timingOut.Handler.AnswerTimeout(HttpMethod.Patch, s_transactionPath);
        using var unreachable = Open();
        unreachable.Handler.AnswerNetworkFailure(HttpMethod.Patch, s_transactionPath);

        // When
        await failing.Provider().CancelCheckoutAsync(TransactionId, Key, Token);
        await timingOut.Provider().CancelCheckoutAsync(TransactionId, Key, Token);
        await unreachable.Provider().CancelCheckoutAsync(TransactionId, Key, Token);

        // Then
        Assert.Equal("Paddle failed PATCH /transactions/{id} with 502",
            TheLine(failing, "Method", "Path", "Status").Message);
        Assert.Equal("Paddle timed out on PATCH /transactions/{id}", TheLine(timingOut, "Method", "Path").Message);
        Assert.Equal("Paddle was unreachable on PATCH /transactions/{id}",
            TheLine(unreachable, "Method", "Path").Message);
    }

    [Fact]
    public async Task GivenACancelAnsweredWithWhatIsNotJson_WhenItIsLogged_ThenWhatItHeldIsNot()
    {
        // Given
        using var stub = Open();
        stub.Handler.Answer(HttpMethod.Patch, s_transactionPath, HttpStatusCode.OK,
            $"<html>{TransactionId} {CustomerId}</html>", "text/html");

        // When
        await stub.Provider().CancelCheckoutAsync(TransactionId, Key, Token);

        // Then
        var line = TheLine(stub, "Method", "Path", "Status");
        Assert.Equal("Paddle answered PATCH /transactions/{id} with 200, but not what was asked", line.Message);
    }

    [Fact]
    public async Task GivenACancelOfATransactionInAStatusThePackageDoesNotMap_WhenItIsLogged_ThenTheReadsLineIsAll()
    {
        // Given: the cancel's read finds a status Paddle does not document
        using var stub = PaddleStub.Start();
        stub.Handler.Answer(HttpMethod.Get, s_transactionPath, HttpStatusCode.OK,
            PaddleStub.Transaction(TransactionId, "pending", CustomerId));

        // When
        await stub.Provider().CancelCheckoutAsync(TransactionId, Key, Token);

        // Then (FR-CK-16): the status with the read's path template, and never the id or the app's key
        var line = TheLine(stub, "Method", "Path", "RawStatus");
        Assert.Equal("Paddle answered GET /transactions/{id} with a status the package does not map: pending",
            line.Message);
    }

    [Fact]
    public async Task GivenACancelWhoseReadPaddleRefuses_WhenItIsLogged_ThenTheLineIsTheReads()
    {
        // Given
        using var stub = PaddleStub.Start();
        stub.Handler.Answer(HttpMethod.Get, s_transactionPath, HttpStatusCode.NotFound,
            $"{{\"error\":{{\"code\":\"not_found\",\"detail\":\"No {TransactionId}.\"}}}}");

        // When
        await stub.Provider().CancelCheckoutAsync(TransactionId, Key, Token);

        // Then
        var line = TheLine(stub, "Method", "Path", "Status", "ErrorCode");
        Assert.Equal("Paddle refused GET /transactions/{id} with 404 not_found", line.Message);
    }

    [Fact]
    public async Task GivenACheckoutThatIsCanceled_WhenPaddleAnswersItsCalls_ThenNothingIsLogged()
    {
        // Given: the read and the cancel, both accepted; and a cancel of a transaction already paid
        using var open = Open();
        open.Handler.Answer(HttpMethod.Patch, s_transactionPath, HttpStatusCode.OK,
            PaddleStub.Transaction(TransactionId, "canceled", CustomerId));
        using var paid = PaddleStub.Start();
        paid.Handler.Answer(HttpMethod.Get, s_transactionPath, HttpStatusCode.OK,
            PaddleStub.Transaction(TransactionId, "paid", CustomerId));

        // When
        var canceled = await open.Provider().CancelCheckoutAsync(TransactionId, Key, Token);
        var alreadyPaid = await paid.Provider().CancelCheckoutAsync(TransactionId, Key, Token);

        // Then: the package logs only failures, and the client factory logs nothing (FR-CL-11)
        Assert.Equal((BillingOutcomes.Ok, BillingOutcomes.Ok), (canceled.Outcome, alreadyPaid.Outcome));
        Assert.Equal(2, open.Requests.Count);
        Assert.Empty(open.Logs.Lines);
        Assert.Empty(paid.Logs.Lines);
    }

    [Fact]
    public async Task GivenACancelTheLibraryRefuses_WhenItIsAnswered_ThenNothingIsLogged()
    {
        // Given
        using var stub = PaddleStub.Start();

        // When: no key, a key too long, and an id that names no transaction
        await stub.Provider().CancelCheckoutAsync(TransactionId, "", Token);
        await stub.Provider().CancelCheckoutAsync(TransactionId, Key.PadRight(256, 'k'), Token);
        await stub.Provider().CancelCheckoutAsync("..", Key, Token);

        // Then
        Assert.Empty(stub.Requests);
        Assert.Empty(stub.Logs.Lines);
    }

    [Fact]
    public async Task GivenAPlanChangePaddleRefuses_WhenItIsLogged_ThenTheSubscriptionsIdAndTheAppsKeyAreNot()
    {
        // Given: Paddle's refusal names the subscription in its detail, which is never read
        using var stub = Subscribed();
        stub.Handler.Answer(HttpMethod.Patch, s_subscriptionPath, HttpStatusCode.BadRequest,
            "{\"error\":{\"code\":\"subscription_update_when_canceled\"," +
            $"\"detail\":\"{SubscriptionId} is canceled.\"}}}}");

        // When
        await ChangePlanAsync(stub);

        // Then (FR-CL-09, FR-CL-10)
        Assert.Equal(new[] { s_subscriptionPath, s_subscriptionPath }, stub.Requests.Select(request => request.Path));
        var line = TheLine(stub, "Method", "Path", "Status", "ErrorCode");
        Assert.Equal("Paddle refused PATCH /subscriptions/{id} with 400 subscription_update_when_canceled",
            line.Message);
    }

    [Fact]
    public async Task GivenAPlanChangeThatFails_WhenItIsLogged_ThenOnlyTheMethodThePathTemplateAndTheStatusAre()
    {
        // Given: a failure, a timeout and an unreachable Paddle, each on the request that changes
        using var failing = Subscribed();
        failing.Handler.Answer(HttpMethod.Patch, s_subscriptionPath, HttpStatusCode.BadGateway,
            $"{{\"echo\":\"{SubscriptionId} {PaddleSettings.ApiKey} {Key} {PaddleSettings.GrowthYearly}\"}}");
        using var timingOut = Subscribed();
        timingOut.Handler.AnswerTimeout(HttpMethod.Patch, s_subscriptionPath);
        using var unreachable = Subscribed();
        unreachable.Handler.AnswerNetworkFailure(HttpMethod.Patch, s_subscriptionPath);

        // When
        await ChangePlanAsync(failing);
        await ChangePlanAsync(timingOut);
        await ChangePlanAsync(unreachable);

        // Then
        Assert.Equal("Paddle failed PATCH /subscriptions/{id} with 502",
            TheLine(failing, "Method", "Path", "Status").Message);
        Assert.Equal("Paddle timed out on PATCH /subscriptions/{id}", TheLine(timingOut, "Method", "Path").Message);
        Assert.Equal("Paddle was unreachable on PATCH /subscriptions/{id}",
            TheLine(unreachable, "Method", "Path").Message);
    }

    [Fact]
    public async Task GivenAPlanChangeAnsweredWithWhatIsNotJson_WhenItIsLogged_ThenWhatItHeldIsNot()
    {
        // Given
        using var stub = Subscribed();
        stub.Handler.Answer(HttpMethod.Patch, s_subscriptionPath, HttpStatusCode.OK,
            $"<html>{SubscriptionId} {PaddleSettings.GrowthYearly}</html>", "text/html");

        // When
        await ChangePlanAsync(stub);

        // Then
        var line = TheLine(stub, "Method", "Path", "Status");
        Assert.Equal("Paddle answered PATCH /subscriptions/{id} with 200, but not what was asked", line.Message);
    }

    [Fact]
    public async Task GivenAPlanChangeWhoseReadPaddleRefuses_WhenItIsLogged_ThenTheLineIsTheReads()
    {
        // Given
        using var stub = PaddleStub.Start();
        stub.Handler.Answer(HttpMethod.Get, s_subscriptionPath, HttpStatusCode.NotFound,
            $"{{\"error\":{{\"code\":\"not_found\",\"detail\":\"No {SubscriptionId}.\"}}}}");

        // When
        await ChangePlanAsync(stub);

        // Then
        var line = TheLine(stub, "Method", "Path", "Status", "ErrorCode");
        Assert.Equal("Paddle refused GET /subscriptions/{id} with 404 not_found", line.Message);
    }

    [Fact]
    public async Task GivenAPlanChangeWhoseReadFails_WhenItIsLogged_ThenOnlyTheMethodThePathTemplateAndTheStatusAre()
    {
        // Given: a failure, a timeout and an unreachable Paddle, each on the read a plan change starts with
        using var failing = PaddleStub.Start();
        failing.Handler.Answer(HttpMethod.Get, s_subscriptionPath, HttpStatusCode.ServiceUnavailable,
            $"{{\"echo\":\"{SubscriptionId} {PaddleSettings.ApiKey} {Key}\"}}");
        using var timingOut = PaddleStub.Start();
        timingOut.Handler.AnswerTimeout(HttpMethod.Get, s_subscriptionPath);
        using var unreachable = PaddleStub.Start();
        unreachable.Handler.AnswerNetworkFailure(HttpMethod.Get, s_subscriptionPath);

        // When
        await ChangePlanAsync(failing);
        await ChangePlanAsync(timingOut);
        await ChangePlanAsync(unreachable);

        // Then
        Assert.Equal("Paddle failed GET /subscriptions/{id} with 503",
            TheLine(failing, "Method", "Path", "Status").Message);
        Assert.Equal("Paddle timed out on GET /subscriptions/{id}", TheLine(timingOut, "Method", "Path").Message);
        Assert.Equal("Paddle was unreachable on GET /subscriptions/{id}",
            TheLine(unreachable, "Method", "Path").Message);
    }

    [Fact]
    public async Task GivenASubscriptionWithoutAnItem_WhenThePlanChangesReadIsLogged_ThenWhatItHeldIsNot()
    {
        // Given: a subscription the read finds no item in, which names its customer
        using var stub = PaddleStub.Start();
        stub.Handler.Answer(HttpMethod.Get, s_subscriptionPath, HttpStatusCode.OK,
            PaddleStub.SubscriptionOf(SubscriptionId, "active"));

        // When
        await ChangePlanAsync(stub);

        // Then
        var line = TheLine(stub, "Method", "Path", "Status");
        Assert.Equal("Paddle answered GET /subscriptions/{id} with 200, but not what was asked", line.Message);
    }

    [Fact]
    public async Task GivenAPlanThatChanges_WhenPaddleAnswersItsCalls_ThenNothingIsLogged()
    {
        // Given: the read and the change, both accepted
        using var stub = Subscribed();
        stub.Handler.Answer(HttpMethod.Patch, s_subscriptionPath, HttpStatusCode.OK,
            PaddleStub.Subscription(SubscriptionId, PaddleSettings.GrowthYearly, 3));

        // When
        var result = await ChangePlanAsync(stub);

        // Then: the package logs only failures, and the client factory logs nothing (FR-CL-11)
        Assert.Equal((BillingOutcomes.Ok, true), (result.Outcome, result.Value));
        Assert.Equal(2, stub.Requests.Count);
        Assert.Empty(stub.Logs.Lines);
    }

    [Fact]
    public async Task GivenAPlanChangeTheLibraryRefuses_WhenItIsAnswered_ThenNothingIsLogged()
    {
        // Given
        using var stub = PaddleStub.Start();
        var provider = stub.Provider();

        // When: no key, a key too long, a plan the price map lacks, and an id that names no subscription
        await provider.ChangePlanAsync(SubscriptionId, "growth", BillingCycles.Yearly, "", Token);
        await provider.ChangePlanAsync(SubscriptionId, "growth", BillingCycles.Yearly, Key.PadRight(256, 'k'), Token);
        await provider.ChangePlanAsync(SubscriptionId, "plan-not-to-be-logged", BillingCycles.Yearly, Key, Token);
        await provider.ChangePlanAsync("..", "growth", BillingCycles.Yearly, Key, Token);

        // Then
        Assert.Empty(stub.Requests);
        Assert.Empty(stub.Logs.Lines);
    }

    [Fact]
    public async Task GivenAQuantityChangePaddleRefuses_WhenItIsLogged_ThenTheSubscriptionsIdAndTheAppsKeyAreNot()
    {
        // Given: Paddle's refusal names the subscription and the range its price allows in its detail, which is
        // never read
        using var stub = Subscribed();
        stub.Handler.Answer(HttpMethod.Patch, s_subscriptionPath, HttpStatusCode.BadRequest,
            "{\"error\":{\"code\":\"subscription_quantity_not_valid\"," +
            $"\"detail\":\"{SubscriptionId}: {PaddleSettings.StarterMonthly} must be between 10 and 20.\"}}}}");

        // When
        await ChangeQuantityAsync(stub);

        // Then (FR-CL-09, FR-CL-10)
        Assert.Equal(new[] { s_subscriptionPath, s_subscriptionPath }, stub.Requests.Select(request => request.Path));
        var line = TheLine(stub, "Method", "Path", "Status", "ErrorCode");
        Assert.Equal("Paddle refused PATCH /subscriptions/{id} with 400 subscription_quantity_not_valid",
            line.Message);
    }

    [Fact]
    public async Task GivenAQuantityChangeThatFails_WhenItIsLogged_ThenOnlyTheMethodThePathTemplateAndTheStatusAre()
    {
        // Given: a failure, a timeout and an unreachable Paddle, each on the request that changes
        using var failing = Subscribed();
        failing.Handler.Answer(HttpMethod.Patch, s_subscriptionPath, HttpStatusCode.BadGateway,
            $"{{\"echo\":\"{SubscriptionId} {PaddleSettings.ApiKey} {Key} {PaddleSettings.StarterMonthly}\"}}");
        using var timingOut = Subscribed();
        timingOut.Handler.AnswerTimeout(HttpMethod.Patch, s_subscriptionPath);
        using var unreachable = Subscribed();
        unreachable.Handler.AnswerNetworkFailure(HttpMethod.Patch, s_subscriptionPath);

        // When
        await ChangeQuantityAsync(failing);
        await ChangeQuantityAsync(timingOut);
        await ChangeQuantityAsync(unreachable);

        // Then
        Assert.Equal("Paddle failed PATCH /subscriptions/{id} with 502",
            TheLine(failing, "Method", "Path", "Status").Message);
        Assert.Equal("Paddle timed out on PATCH /subscriptions/{id}", TheLine(timingOut, "Method", "Path").Message);
        Assert.Equal("Paddle was unreachable on PATCH /subscriptions/{id}",
            TheLine(unreachable, "Method", "Path").Message);
    }

    [Fact]
    public async Task GivenAQuantityChangeAnsweredWithWhatIsNotJson_WhenItIsLogged_ThenWhatItHeldIsNot()
    {
        // Given
        using var stub = Subscribed();
        stub.Handler.Answer(HttpMethod.Patch, s_subscriptionPath, HttpStatusCode.OK,
            $"<html>{SubscriptionId} {PaddleSettings.StarterMonthly}</html>", "text/html");

        // When
        await ChangeQuantityAsync(stub);

        // Then
        var line = TheLine(stub, "Method", "Path", "Status");
        Assert.Equal("Paddle answered PATCH /subscriptions/{id} with 200, but not what was asked", line.Message);
    }

    [Fact]
    public async Task GivenAQuantityChangeWhoseReadPaddleRefuses_WhenItIsLogged_ThenTheLineIsTheReads()
    {
        // Given
        using var stub = PaddleStub.Start();
        stub.Handler.Answer(HttpMethod.Get, s_subscriptionPath, HttpStatusCode.NotFound,
            $"{{\"error\":{{\"code\":\"not_found\",\"detail\":\"No {SubscriptionId}.\"}}}}");

        // When
        await ChangeQuantityAsync(stub);

        // Then
        var line = TheLine(stub, "Method", "Path", "Status", "ErrorCode");
        Assert.Equal("Paddle refused GET /subscriptions/{id} with 404 not_found", line.Message);
    }

    [Fact]
    public async Task GivenAQuantityChangeWhoseReadFails_WhenItIsLogged_ThenOnlyMethodPathTemplateAndStatusAre()
    {
        // Given: a failure, a timeout and an unreachable Paddle, each on the read a quantity change starts with
        using var failing = PaddleStub.Start();
        failing.Handler.Answer(HttpMethod.Get, s_subscriptionPath, HttpStatusCode.ServiceUnavailable,
            $"{{\"echo\":\"{SubscriptionId} {PaddleSettings.ApiKey} {Key}\"}}");
        using var timingOut = PaddleStub.Start();
        timingOut.Handler.AnswerTimeout(HttpMethod.Get, s_subscriptionPath);
        using var unreachable = PaddleStub.Start();
        unreachable.Handler.AnswerNetworkFailure(HttpMethod.Get, s_subscriptionPath);

        // When
        await ChangeQuantityAsync(failing);
        await ChangeQuantityAsync(timingOut);
        await ChangeQuantityAsync(unreachable);

        // Then
        Assert.Equal("Paddle failed GET /subscriptions/{id} with 503",
            TheLine(failing, "Method", "Path", "Status").Message);
        Assert.Equal("Paddle timed out on GET /subscriptions/{id}", TheLine(timingOut, "Method", "Path").Message);
        Assert.Equal("Paddle was unreachable on GET /subscriptions/{id}",
            TheLine(unreachable, "Method", "Path").Message);
    }

    [Fact]
    public async Task GivenASubscriptionWithoutAnItem_WhenTheQuantityChangesReadIsLogged_ThenWhatItHeldIsNot()
    {
        // Given: a subscription the read finds no item in, which names its customer
        using var stub = PaddleStub.Start();
        stub.Handler.Answer(HttpMethod.Get, s_subscriptionPath, HttpStatusCode.OK,
            PaddleStub.SubscriptionOf(SubscriptionId, "active"));

        // When
        await ChangeQuantityAsync(stub);

        // Then
        var line = TheLine(stub, "Method", "Path", "Status");
        Assert.Equal("Paddle answered GET /subscriptions/{id} with 200, but not what was asked", line.Message);
    }

    [Fact]
    public async Task GivenAQuantityThatChanges_WhenPaddleAnswersItsCalls_ThenNothingIsLogged()
    {
        // Given: the read and the change, both accepted
        using var stub = Subscribed();
        stub.Handler.Answer(HttpMethod.Patch, s_subscriptionPath, HttpStatusCode.OK,
            PaddleStub.Subscription(SubscriptionId, PaddleSettings.StarterMonthly, 5));

        // When
        var result = await ChangeQuantityAsync(stub);

        // Then: the package logs only failures, and the client factory logs nothing (FR-CL-11)
        Assert.Equal((BillingOutcomes.Ok, true), (result.Outcome, result.Value));
        Assert.Equal(2, stub.Requests.Count);
        Assert.Empty(stub.Logs.Lines);
    }

    [Fact]
    public async Task GivenAQuantityChangeTheLibraryRefuses_WhenItIsAnswered_ThenNothingIsLogged()
    {
        // Given
        using var stub = PaddleStub.Start();
        var provider = stub.Provider();

        // When: no key, a key too long, a quantity below one, and an id that names no subscription
        await provider.ChangeQuantityAsync(SubscriptionId, 5, "", Token);
        await provider.ChangeQuantityAsync(SubscriptionId, 5, Key.PadRight(256, 'k'), Token);
        await provider.ChangeQuantityAsync(SubscriptionId, 0, Key, Token);
        await provider.ChangeQuantityAsync("..", 5, Key, Token);

        // Then
        Assert.Empty(stub.Requests);
        Assert.Empty(stub.Logs.Lines);
    }

    [Theory]
    [InlineData(SubscriptionCancellationTimings.Immediately)]
    [InlineData(SubscriptionCancellationTimings.AtPeriodEnd)]
    public async Task GivenACancellationPaddleRefuses_WhenItIsLogged_ThenTheSubscriptionsIdAndTheAppsKeyAreNot(
        SubscriptionCancellationTimings timing)
    {
        // Given: Paddle's refusal names the subscription in its detail, which is never read
        using var stub = PaddleStub.Start();
        stub.Handler.Answer(HttpMethod.Post, s_subscriptionCancelPath, HttpStatusCode.BadRequest,
            "{\"error\":{\"code\":\"subscription_is_canceled_action_invalid\"," +
            $"\"detail\":\"{SubscriptionId} of {CustomerId} is canceled.\"}}}}");

        // When
        await CancelSubscriptionAsync(stub, timing);

        // Then (FR-CL-09, FR-CL-10): the path template, never the address the request went to
        Assert.Equal(s_subscriptionCancelPath, Assert.Single(stub.Requests).Path);
        var line = TheLine(stub, "Method", "Path", "Status", "ErrorCode");
        Assert.Equal(
            "Paddle refused POST /subscriptions/{id}/cancel with 400 subscription_is_canceled_action_invalid",
            line.Message);
    }

    [Fact]
    public async Task GivenACancellationThatFails_WhenItIsLogged_ThenOnlyTheMethodThePathTemplateAndTheStatusAre()
    {
        // Given: a failure, a timeout and an unreachable Paddle, each on the one request a cancellation makes
        using var failing = PaddleStub.Start();
        failing.Handler.Answer(HttpMethod.Post, s_subscriptionCancelPath, HttpStatusCode.BadGateway,
            $"{{\"echo\":\"{SubscriptionId} {PaddleSettings.ApiKey} {Key} {CustomerId}\"}}");
        using var timingOut = PaddleStub.Start();
        timingOut.Handler.AnswerTimeout(HttpMethod.Post, s_subscriptionCancelPath);
        using var unreachable = PaddleStub.Start();
        unreachable.Handler.AnswerNetworkFailure(HttpMethod.Post, s_subscriptionCancelPath);

        // When
        await CancelSubscriptionAsync(failing);
        await CancelSubscriptionAsync(timingOut);
        await CancelSubscriptionAsync(unreachable);

        // Then
        Assert.Equal("Paddle failed POST /subscriptions/{id}/cancel with 502",
            TheLine(failing, "Method", "Path", "Status").Message);
        Assert.Equal("Paddle timed out on POST /subscriptions/{id}/cancel",
            TheLine(timingOut, "Method", "Path").Message);
        Assert.Equal("Paddle was unreachable on POST /subscriptions/{id}/cancel",
            TheLine(unreachable, "Method", "Path").Message);
    }

    [Fact]
    public async Task GivenACancellationAnsweredWithWhatIsNotJson_WhenItIsLogged_ThenWhatItHeldIsNot()
    {
        // Given
        using var stub = PaddleStub.Start();
        stub.Handler.Answer(HttpMethod.Post, s_subscriptionCancelPath, HttpStatusCode.OK,
            $"<html>{SubscriptionId} {CustomerId}</html>", "text/html");

        // When
        await CancelSubscriptionAsync(stub);

        // Then
        var line = TheLine(stub, "Method", "Path", "Status");
        Assert.Equal("Paddle answered POST /subscriptions/{id}/cancel with 200, but not what was asked",
            line.Message);
    }

    [Theory]
    [InlineData(SubscriptionCancellationTimings.Immediately)]
    [InlineData(SubscriptionCancellationTimings.AtPeriodEnd)]
    public async Task GivenASubscriptionThatIsCanceled_WhenPaddleAnswersItsCall_ThenNothingIsLogged(
        SubscriptionCancellationTimings timing)
    {
        // Given: the cancellation, accepted, answered with the subscription, which names its customer
        using var stub = PaddleStub.Start();
        stub.Handler.Answer(HttpMethod.Post, s_subscriptionCancelPath, HttpStatusCode.OK,
            PaddleStub.CanceledSubscription(SubscriptionId, timing == SubscriptionCancellationTimings.AtPeriodEnd));

        // When
        var result = await CancelSubscriptionAsync(stub, timing);

        // Then: the package logs only failures, and the client factory logs nothing (FR-CL-11)
        Assert.Equal((BillingOutcomes.Ok, true), (result.Outcome, result.Value));
        Assert.Single(stub.Requests);
        Assert.Empty(stub.Logs.Lines);
    }

    [Fact]
    public async Task GivenACancellationTheLibraryRefuses_WhenItIsAnswered_ThenNothingIsLogged()
    {
        // Given
        using var stub = PaddleStub.Start();
        var provider = stub.Provider();

        // When: no key, a key too long, a timing the contract does not define, and an id that names no subscription
        await provider.CancelSubscriptionAsync(SubscriptionId, SubscriptionCancellationTimings.Immediately, "",
            Token);
        await provider.CancelSubscriptionAsync(SubscriptionId, SubscriptionCancellationTimings.AtPeriodEnd,
            Key.PadRight(256, 'k'), Token);
        await provider.CancelSubscriptionAsync(SubscriptionId, (SubscriptionCancellationTimings)42, Key, Token);
        await provider.CancelSubscriptionAsync("..", SubscriptionCancellationTimings.Immediately, Key, Token);

        // Then
        Assert.Empty(stub.Requests);
        Assert.Empty(stub.Logs.Lines);
    }

    [Fact]
    public async Task GivenAStateReadPaddleRefuses_WhenItIsLogged_ThenTheSubscriptionsIdInItsAddressIsNot()
    {
        // Given: Paddle's refusal names the subscription in its detail, which is never read
        using var stub = PaddleStub.Start();
        stub.Handler.Answer(HttpMethod.Get, s_subscriptionPath, HttpStatusCode.NotFound,
            $"{{\"error\":{{\"code\":\"not_found\",\"detail\":\"No {SubscriptionId}.\"}}}}");

        // When
        var result = await stub.Provider().GetSubscriptionStateAsync(SubscriptionId, Token);

        // Then (FR-CL-09, FR-CL-10): the refusal is answered Unavailable (FR-SU-08) and logged as the refusal it was
        Assert.Equal(BillingOutcomes.Unavailable, result.Outcome);
        Assert.Equal(s_subscriptionPath, Assert.Single(stub.Requests).Path);
        var line = TheLine(stub, "Method", "Path", "Status", "ErrorCode");
        Assert.Equal("Paddle refused GET /subscriptions/{id} with 404 not_found", line.Message);
    }

    [Fact]
    public async Task GivenASubscriptionStatusThePackageDoesNotKnow_WhenItIsLogged_ThenThePathTemplateAndItAreAll()
    {
        // Given: a subscription, with its customer and its price, in a status Paddle does not document
        using var stub = PaddleStub.Start();
        stub.Handler.Answer(HttpMethod.Get, s_subscriptionPath, HttpStatusCode.OK,
            PaddleStub.Subscription(SubscriptionId, PaddleSettings.StarterMonthly, 3, "deleted"));

        // When
        await stub.Provider().GetSubscriptionStateAsync(SubscriptionId, Token);

        // Then (FR-SU-09): the status is Paddle's word, not the customer's, and the subscription's id is not logged
        var line = TheLine(stub, "Method", "Path", "RawStatus");
        Assert.Equal("Paddle answered GET /subscriptions/{id} with a status the package does not map: deleted",
            line.Message);
    }

    [Fact]
    public async Task GivenAStateReadThatFails_WhenItIsLogged_ThenOnlyTheMethodThePathTemplateAndTheStatusAre()
    {
        // Given: a failure, a timeout and an unreachable Paddle, each on a read of its own
        using var failing = PaddleStub.Start();
        failing.Handler.Answer(HttpMethod.Get, s_subscriptionPath, HttpStatusCode.BadGateway,
            $"{{\"echo\":\"{SubscriptionId} {PaddleSettings.ApiKey}\"}}");
        using var timingOut = PaddleStub.Start();
        timingOut.Handler.AnswerTimeout(HttpMethod.Get, s_subscriptionPath);
        using var unreachable = PaddleStub.Start();
        unreachable.Handler.AnswerNetworkFailure(HttpMethod.Get, s_subscriptionPath);

        // When
        await failing.Provider().GetSubscriptionStateAsync(SubscriptionId, Token);
        await timingOut.Provider().GetSubscriptionStateAsync(SubscriptionId, Token);
        await unreachable.Provider().GetSubscriptionStateAsync(SubscriptionId, Token);

        // Then
        Assert.Equal("Paddle failed GET /subscriptions/{id} with 502",
            TheLine(failing, "Method", "Path", "Status").Message);
        Assert.Equal("Paddle timed out on GET /subscriptions/{id}", TheLine(timingOut, "Method", "Path").Message);
        Assert.Equal("Paddle was unreachable on GET /subscriptions/{id}",
            TheLine(unreachable, "Method", "Path").Message);
    }

    [Fact]
    public async Task GivenASubscriptionWithoutAStatus_WhenTheStateReadIsLogged_ThenWhatItHeldIsNot()
    {
        // Given
        using var stub = PaddleStub.Start();
        stub.Handler.Answer(HttpMethod.Get, s_subscriptionPath, HttpStatusCode.OK,
            $"{{\"data\":{{\"id\":\"{SubscriptionId}\",\"customer_id\":\"{CustomerId}\"}}}}");

        // When
        await stub.Provider().GetSubscriptionStateAsync(SubscriptionId, Token);

        // Then
        var line = TheLine(stub, "Method", "Path", "Status");
        Assert.Equal("Paddle answered GET /subscriptions/{id} with 200, but not what was asked", line.Message);
    }

    [Theory]
    [InlineData("canceled")]
    [InlineData("active")]
    public async Task GivenASubscriptionsStateThatIsRead_WhenPaddleAnswersIt_ThenNothingIsLogged(string status)
    {
        // Given
        using var stub = PaddleStub.Start();
        stub.Handler.Answer(HttpMethod.Get, s_subscriptionPath, HttpStatusCode.OK,
            PaddleStub.Subscription(SubscriptionId, PaddleSettings.StarterMonthly, 3, status));

        // When
        var result = await stub.Provider().GetSubscriptionStateAsync(SubscriptionId, Token);

        // Then: the package logs only failures, and the client factory logs nothing (FR-CL-11)
        Assert.Equal(BillingOutcomes.Ok, result.Outcome);
        Assert.Single(stub.Requests);
        Assert.Empty(stub.Logs.Lines);
    }

    [Fact]
    public async Task GivenAPortalSessionPaddleRefuses_WhenItIsLogged_ThenTheCustomersAndTheSubscriptionsIdsAreNot()
    {
        // Given: Paddle's refusal names the customer and the subscription in its detail, which is never read
        using var stub = PaddleStub.Start();
        stub.Handler.Answer(HttpMethod.Post, Path, HttpStatusCode.NotFound,
            $"{{\"error\":{{\"code\":\"not_found\",\"detail\":\"No {SubscriptionId} of {CustomerId}.\"}}}}");

        // When
        var result = await OpenPortalAsync(stub);

        // Then (FR-CL-09, FR-CL-10): the path template, never the address the request went to, nor what it sent
        Assert.Equal(BillingOutcomes.Rejected, result.Outcome);
        var request = Assert.Single(stub.Requests);
        Assert.Equal(Path, request.Path);
        Assert.Contains(SubscriptionId, request.Body);
        var line = TheLine(stub, "Method", "Path", "Status", "ErrorCode");
        Assert.Equal("Paddle refused POST /customers/{id}/portal-sessions with 404 not_found", line.Message);
    }

    [Fact]
    public async Task GivenAPortalSessionThatFails_WhenItIsLogged_ThenOnlyTheMethodThePathTemplateAndTheStatusAre()
    {
        // Given: a failure, a timeout and an unreachable Paddle, each on the one request a portal session makes
        using var failing = PaddleStub.Start();
        failing.Handler.Answer(HttpMethod.Post, Path, HttpStatusCode.BadGateway,
            $"{{\"echo\":\"{CustomerId} {SubscriptionId} {PaddleSettings.ApiKey} {PortalOverview}\"}}");
        using var timingOut = PaddleStub.Start();
        timingOut.Handler.AnswerTimeout(HttpMethod.Post, Path);
        using var unreachable = PaddleStub.Start();
        unreachable.Handler.AnswerNetworkFailure(HttpMethod.Post, Path);

        // When
        await OpenPortalAsync(failing);
        await OpenPortalAsync(timingOut);
        await OpenPortalAsync(unreachable);

        // Then
        Assert.Equal("Paddle failed POST /customers/{id}/portal-sessions with 502",
            TheLine(failing, "Method", "Path", "Status").Message);
        Assert.Equal("Paddle timed out on POST /customers/{id}/portal-sessions",
            TheLine(timingOut, "Method", "Path").Message);
        Assert.Equal("Paddle was unreachable on POST /customers/{id}/portal-sessions",
            TheLine(unreachable, "Method", "Path").Message);
    }

    [Fact]
    public async Task GivenAPortalSessionWithoutAnOverviewAddress_WhenItIsLogged_ThenWhatItHeldIsNot()
    {
        // Given: a session that holds the customer, the subscription and that subscription's links, each with the
        // session's token, and no general overview address
        using var stub = PaddleStub.Start();
        stub.Handler.Answer(HttpMethod.Post, Path, HttpStatusCode.Created,
            $"{{\"data\":{{\"id\":\"cpls_fake_0001\",\"customer_id\":\"{CustomerId}\",\"urls\":{{\"general\":{{}}," +
            $"\"subscriptions\":[{{\"id\":\"{SubscriptionId}\",\"view_subscription\":\"{PortalOverview}\"}}]}}}}}}");

        // When
        var result = await OpenPortalAsync(stub);

        // Then
        Assert.Equal(BillingOutcomes.Unavailable, result.Outcome);
        var line = TheLine(stub, "Method", "Path", "Status");
        Assert.Equal("Paddle answered POST /customers/{id}/portal-sessions with 201, but not what was asked",
            line.Message);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(SubscriptionId)]
    public async Task GivenAPortalThatIsOpened_WhenPaddleAnswersItsCall_ThenNothingIsLogged(string? subscriptionId)
    {
        // Given: the session, created, answered with its addresses: each, with its token, lets its holder into the
        // customer's billing
        using var stub = PaddleStub.Start();
        stub.Handler.Answer(HttpMethod.Post, Path, HttpStatusCode.Created, PaddleStub.PortalSession(CustomerId,
            subscriptionId is null ? null : new[] { subscriptionId }, PortalOverview));

        // When
        var result = await OpenPortalAsync(stub, subscriptionId);

        // Then: the address is answered to the app and written nowhere: the package logs only failures, and the
        // client factory logs nothing (FR-CL-10, FR-CL-11)
        Assert.Equal(BillingOutcomes.Ok, result.Outcome);
        Assert.Equal(PortalOverview, result.Value!.OriginalString);
        Assert.Single(stub.Requests);
        Assert.Empty(stub.Logs.Lines);
    }

    [Theory]
    [InlineData("")]
    [InlineData(".")]
    [InlineData("..")]
    public async Task GivenAPortalSessionTheLibraryRefuses_WhenItIsAnswered_ThenNothingIsLogged(string customerId)
    {
        // Given
        using var stub = PaddleStub.Start();

        // When: an id that names no customer
        var result = await stub.Provider().CreatePortalSessionAsync(customerId, SubscriptionId, Token);

        // Then
        Assert.Equal(BillingOutcomes.Rejected, result.Outcome);
        Assert.Empty(stub.Requests);
        Assert.Empty(stub.Logs.Lines);
    }

    [Fact]
    public async Task GivenAReadOfThePricesPaddleRefuses_WhenItIsLogged_ThenThePriceIdsItAskedForAreNot()
    {
        // Given: Paddle's refusal names the key's fault in its detail, which is never read
        using var stub = PaddleStub.Start();
        stub.Handler.Answer(HttpMethod.Get, PaddleStub.PricesPath, HttpStatusCode.Forbidden,
            $"{{\"error\":{{\"code\":\"forbidden\",\"detail\":\"{PaddleSettings.ApiKey} may not read " +
            $"{PaddleSettings.StarterMonthly}.\"}}}}");

        // When
        var result = await ReadPricesAsync(stub);

        // Then (FR-CL-09, FR-CL-10): the path alone, never the address the request went to, whose query names every
        // price id of the map
        Assert.Equal(BillingOutcomes.Rejected, result.Outcome);
        var request = Assert.Single(stub.Requests);
        Assert.Contains(PaddleSettings.StarterMonthly, request.Query);
        Assert.Contains("per_page", request.Query);
        var line = TheLine(stub, "Method", "Path", "Status", "ErrorCode");
        Assert.Equal("Paddle refused GET /prices with 403 forbidden", line.Message);
    }

    [Fact]
    public async Task GivenAReadOfThePricesThatFails_WhenItIsLogged_ThenOnlyTheMethodThePathAndTheStatusAre()
    {
        // Given: a failure, a timeout and an unreachable Paddle, each on the second page of a listing, which is
        // asked for after the last price of the first
        var first = PaddleStub.PricePage([PaddleStub.PriceEntity(PriceCursor)], true);
        using var failing = PaddleStub.Start();
        failing.Handler.Answer(HttpMethod.Get, PaddleStub.PricesPath, HttpStatusCode.OK, first);
        failing.Handler.Answer(HttpMethod.Get, PaddleStub.PricesPath, HttpStatusCode.BadGateway,
            $"{{\"echo\":\"{PaddleSettings.ApiKey} {PaddleSettings.StarterMonthly} {PriceCursor}\"}}");
        using var timingOut = PaddleStub.Start();
        timingOut.Handler.Answer(HttpMethod.Get, PaddleStub.PricesPath, HttpStatusCode.OK, first);
        timingOut.Handler.AnswerTimeout(HttpMethod.Get, PaddleStub.PricesPath);
        using var unreachable = PaddleStub.Start();
        unreachable.Handler.Answer(HttpMethod.Get, PaddleStub.PricesPath, HttpStatusCode.OK, first);
        unreachable.Handler.AnswerNetworkFailure(HttpMethod.Get, PaddleStub.PricesPath);

        // When
        await ReadPricesAsync(failing);
        await ReadPricesAsync(timingOut);
        await ReadPricesAsync(unreachable);

        // Then: the page that read logs nothing, and the one that did not, neither its filter nor its cursor
        Assert.Contains($"after={PriceCursor}", failing.Requests[1].Query);
        Assert.Equal("Paddle failed GET /prices with 502", TheLine(failing, "Method", "Path", "Status").Message);
        Assert.Equal("Paddle timed out on GET /prices", TheLine(timingOut, "Method", "Path").Message);
        Assert.Equal("Paddle was unreachable on GET /prices", TheLine(unreachable, "Method", "Path").Message);
    }

    [Fact]
    public async Task GivenAListingWithAPriceThatCannotBeRead_WhenItIsLogged_ThenWhatItHeldIsNot()
    {
        // Given: a price of the map with an amount that is no whole number of minor units
        using var stub = PaddleStub.Start();
        stub.Handler.Answer(HttpMethod.Get, PaddleStub.PricesPath, HttpStatusCode.OK, PaddleStub.PricePage(
        [
            PaddleStub.PriceEntity(PaddleSettings.Ebook, "19.00", interval: null), PaddleStub.PriceEntity(PriceCursor)
        ]));

        // When
        var result = await ReadPricesAsync(stub);

        // Then: that the answer was not what was asked, and neither the price's id nor what its amount was
        Assert.Equal(BillingOutcomes.Unavailable, result.Outcome);
        var line = TheLine(stub, "Method", "Path", "Status");
        Assert.Equal("Paddle answered GET /prices with 200, but not what was asked", line.Message);
        Assert.DoesNotContain("19.00", line.Message);
    }

    [Fact]
    public async Task GivenPricesThatAreRead_WhenPaddleAnswersEveryPage_ThenNothingIsLogged()
    {
        // Given: two pages, both read
        using var stub = PaddleStub.Start();
        stub.Handler.Answer(HttpMethod.Get, PaddleStub.PricesPath, HttpStatusCode.OK, PaddleStub.PricePage(
            [PaddleStub.PriceEntity(PaddleSettings.Ebook, interval: null), PaddleStub.PriceEntity(PriceCursor)], true));
        stub.Handler.Answer(HttpMethod.Get, PaddleStub.PricesPath, HttpStatusCode.OK,
            PaddleStub.PricePage([PaddleStub.PriceEntity(PaddleSettings.StarterMonthly)]));

        // When
        var result = await ReadPricesAsync(stub);

        // Then: the package logs only failures, and the client factory logs nothing (FR-CL-10, FR-CL-11)
        Assert.Equal(BillingOutcomes.Ok, result.Outcome);
        Assert.Equal(2, result.Value!.Count);
        Assert.Equal(2, stub.Requests.Count);
        Assert.Empty(stub.Logs.Lines);
    }
}
