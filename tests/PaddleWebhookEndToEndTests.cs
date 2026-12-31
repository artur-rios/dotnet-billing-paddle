using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using ArturRios.Billing.Paddle.Tests.Support;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace ArturRios.Billing.Paddle.Tests;

/// <summary>
///     UC-11 end to end: a real HTTP <c>POST</c>, with Paddle's header and raw body, reaches a minimal ASP.NET Core
///     endpoint on an in-process test host, which hands the request's headers, its body and a fixed <c>now</c> to the
///     provider the host registered from its settings, and answers what it read. Paddle is only its signed sample
///     payloads: nothing on this path calls it.
/// </summary>
[Trait("Category", "Functional")]
public sealed class PaddleWebhookEndToEndTests
{
    private const string Route = "/billing/paddle/webhook";
    private const string Reference = "order-1";

    private static readonly DateTimeOffset s_now = new(2026, 12, 5, 12, 0, 0, TimeSpan.Zero);

    private static readonly JsonSerializerOptions s_json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() }
    };

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task GivenASignedSubscriptionEvent_WhenPosted_ThenTheEndpointReadsItsSubscription()
    {
        // Given (main flow)
        await using var host = await WebhookHost.StartAsync();
        var body = PaddleEvents.Subscription("subscription.activated", quantity: 3,
            customData: PaddleEvents.CustomData(Reference));

        // When
        var (status, read) = await host.PostAsync(body, PaddleEvents.Sign(body, PaddleSettings.WebhookSecret, s_now));

        // Then
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal("Event", Text(read, "reading"));
        Assert.Equal(PaddleEvents.EventId, Text(read, "eventId"));
        Assert.Equal("subscription.activated", Text(read, "eventType"));
        Assert.Equal(new DateTimeOffset(2026, 12, 5, 10, 0, 0, TimeSpan.Zero),
            read.GetProperty("occurredAt").GetDateTimeOffset());
        Assert.Equal(JsonValueKind.Null, read.GetProperty("purchase").ValueKind);
        var subscription = read.GetProperty("subscription");
        Assert.Equal(PaddleEvents.SubscriptionId, Text(subscription, "id"));
        Assert.Equal(PaddleEvents.CustomerId, Text(subscription, "customerId"));
        Assert.Equal("Active", Text(subscription, "state"));
        Assert.Equal("active", Text(subscription, "rawStatus"));
        Assert.Equal("growth", Text(subscription, "planCode"));
        Assert.Equal("Yearly", Text(subscription, "cycle"));
        Assert.Equal(3, subscription.GetProperty("quantity").GetInt32());
        Assert.Equal(new DateTimeOffset(2027, 1, 5, 10, 0, 0, TimeSpan.Zero),
            subscription.GetProperty("periodEndsAt").GetDateTimeOffset());
        Assert.False(subscription.GetProperty("cancelsAtPeriodEnd").GetBoolean());
        Assert.Equal(Reference, Text(subscription, "reference"));
        host.CalledAndLoggedNothing();
    }

    [Fact]
    public async Task GivenASignedOneOffPurchase_WhenPosted_ThenTheEndpointReadsItsPurchase()
    {
        // Given (AF-07)
        await using var host = await WebhookHost.StartAsync();
        var body = PaddleEvents.Transaction(quantity: 2, grandTotal: "3800",
            customData: PaddleEvents.CustomData(Reference));

        // When
        var (status, read) = await host.PostAsync(body, PaddleEvents.Sign(body, PaddleSettings.WebhookSecret, s_now));

        // Then
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal("Event", Text(read, "reading"));
        Assert.Equal("transaction.completed", Text(read, "eventType"));
        Assert.Equal(JsonValueKind.Null, read.GetProperty("subscription").ValueKind);
        var purchase = read.GetProperty("purchase");
        Assert.Equal(PaddleEvents.TransactionId, Text(purchase, "id"));
        Assert.Equal(PaddleEvents.CustomerId, Text(purchase, "customerId"));
        Assert.Equal("ebook", Text(purchase, "productCode"));
        Assert.Equal(2, purchase.GetProperty("quantity").GetInt32());
        Assert.Equal(3800, purchase.GetProperty("amount").GetInt64());
        Assert.Equal("USD", Text(purchase, "currencyCode"));
        Assert.Equal(Reference, Text(purchase, "reference"));
        host.CalledAndLoggedNothing();
    }

    [Fact]
    public async Task GivenASignedEventUnderALowerCaseHeaderName_WhenPosted_ThenTheEndpointReadsIt()
    {
        // Given: a proxy or HTTP/2 lower-cases header names
        await using var host = await WebhookHost.StartAsync();
        var body = PaddleEvents.Subscription();

        // When
        var (status, read) = await host.PostAsync(body, PaddleEvents.Sign(body, PaddleSettings.WebhookSecret, s_now),
            "paddle-signature");

        // Then
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal(PaddleEvents.SubscriptionId, Text(read.GetProperty("subscription"), "id"));
    }

    [Fact]
    public async Task GivenATamperedBody_WhenPosted_ThenTheEndpointReadsItInvalid()
    {
        // Given (AF-01): the signature of one body, sent with another
        await using var host = await WebhookHost.StartAsync();
        var signed = PaddleEvents.Subscription(priceId: PaddleSettings.StarterMonthly);
        var tampered = PaddleEvents.Subscription(priceId: PaddleSettings.ScaleYearly);

        // When
        var (status, read) = await host.PostAsync(tampered,
            PaddleEvents.Sign(signed, PaddleSettings.WebhookSecret, s_now));

        // Then
        Assert.Equal(HttpStatusCode.Unauthorized, status);
        Assert.Equal("Invalid", Text(read, "reading"));
        host.CalledAndLoggedNothing();
    }

    [Fact]
    public async Task GivenNoSignatureHeaderOrAnotherSecrets_WhenPosted_ThenTheEndpointReadsItInvalid()
    {
        // Given (AF-01)
        await using var host = await WebhookHost.StartAsync();
        var body = PaddleEvents.Subscription();

        // When
        var (unsigned, _) = await host.PostAsync(body, null);
        var (forged, _) = await host.PostAsync(body,
            PaddleEvents.Sign(body, "pdl_ntfset_fake_of_another_destination", s_now));
        var (garbled, _) = await host.PostAsync(body, "kit-not-a-signature");

        // Then
        Assert.Equal(HttpStatusCode.Unauthorized, unsigned);
        Assert.Equal(HttpStatusCode.Unauthorized, forged);
        Assert.Equal(HttpStatusCode.Unauthorized, garbled);
        host.CalledAndLoggedNothing();
    }

    [Theory]
    [InlineData(-301)]
    [InlineData(301)]
    public async Task GivenAStaleTimestamp_WhenPosted_ThenTheEndpointReadsItInvalid(int seconds)
    {
        // Given (AF-02): a captured request replayed later, or one dated ahead
        await using var host = await WebhookHost.StartAsync();
        var body = PaddleEvents.Subscription();

        // When
        var (status, read) = await host.PostAsync(body,
            PaddleEvents.Sign(body, PaddleSettings.WebhookSecret, s_now.AddSeconds(seconds)));

        // Then
        Assert.Equal(HttpStatusCode.Unauthorized, status);
        Assert.Equal("Invalid", Text(read, "reading"));
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("")]
    [InlineData("{\"event_type\":\"subscription.updated\",\"occurred_at\":\"2026-12-05T10:00:00Z\"}")]
    public async Task GivenASignedBodyThatIsNoEvent_WhenPosted_ThenTheEndpointReadsItUnreadable(string body)
    {
        // Given (AF-03)
        await using var host = await WebhookHost.StartAsync();

        // When
        var (status, read) = await host.PostAsync(body, PaddleEvents.Sign(body, PaddleSettings.WebhookSecret, s_now));

        // Then
        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.Equal("Unreadable", Text(read, "reading"));
        host.CalledAndLoggedNothing();
    }

    [Fact]
    public async Task GivenAStatusPaddleDoesNotDocument_WhenPosted_ThenTheEndpointReadsTheSubscriptionUnknown()
    {
        // Given (AF-04)
        await using var host = await WebhookHost.StartAsync();
        var body = PaddleEvents.Subscription(status: "unheard_of");

        // When
        var (status, read) = await host.PostAsync(body, PaddleEvents.Sign(body, PaddleSettings.WebhookSecret, s_now));

        // Then
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal("Unknown", Text(read.GetProperty("subscription"), "state"));
        Assert.Equal("unheard_of", Text(read.GetProperty("subscription"), "rawStatus"));
    }

    [Fact]
    public async Task GivenAReferenceWithoutItsProof_WhenPosted_ThenTheEndpointReadsNoReference()
    {
        // Given (AF-05): a stranger's own checkout, its custom data naming a reference without the proof
        await using var host = await WebhookHost.StartAsync();
        var subscription = PaddleEvents.Subscription(customData: PaddleEvents.CustomData(Reference, withProof: false));
        var purchase = PaddleEvents.Transaction(customData: PaddleEvents.CustomData(Reference, proof: "0123abcd"));

        // When
        var (_, subscribed) = await host.PostAsync(subscription,
            PaddleEvents.Sign(subscription, PaddleSettings.WebhookSecret, s_now));
        var (_, bought) = await host.PostAsync(purchase,
            PaddleEvents.Sign(purchase, PaddleSettings.WebhookSecret, s_now));

        // Then: read, about no reference
        Assert.Equal(PaddleEvents.SubscriptionId, Text(subscribed.GetProperty("subscription"), "id"));
        Assert.Null(Text(subscribed.GetProperty("subscription"), "reference"));
        Assert.Equal(PaddleEvents.TransactionId, Text(bought.GetProperty("purchase"), "id"));
        Assert.Null(Text(bought.GetProperty("purchase"), "reference"));
        host.CalledAndLoggedNothing();
    }

    [Fact]
    public async Task GivenAPriceThatIsNotInThePriceMap_WhenPosted_ThenTheEndpointReadsNoPlanCode()
    {
        // Given (AF-06)
        await using var host = await WebhookHost.StartAsync();
        var body = PaddleEvents.Subscription(priceId: PaddleEvents.UnmappedPriceId);

        // When
        var (status, read) = await host.PostAsync(body, PaddleEvents.Sign(body, PaddleSettings.WebhookSecret, s_now));

        // Then
        Assert.Equal(HttpStatusCode.OK, status);
        var subscription = read.GetProperty("subscription");
        Assert.Equal(PaddleEvents.SubscriptionId, Text(subscription, "id"));
        Assert.Null(Text(subscription, "planCode"));
        Assert.Null(Text(subscription, "cycle"));
    }

    [Fact]
    public async Task GivenAnEventAboutNeither_WhenPosted_ThenTheEndpointReadsAnEventWithNoSubscriptionOrPurchase()
    {
        // Given (AF-08): a subscription's own completed transaction
        await using var host = await WebhookHost.StartAsync();
        var body = PaddleEvents.Transaction(priceId: PaddleSettings.GrowthYearly,
            subscriptionId: PaddleEvents.SubscriptionId);

        // When
        var (status, read) = await host.PostAsync(body, PaddleEvents.Sign(body, PaddleSettings.WebhookSecret, s_now));

        // Then
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal("Event", Text(read, "reading"));
        Assert.Equal("transaction.completed", Text(read, "eventType"));
        Assert.Equal(JsonValueKind.Null, read.GetProperty("subscription").ValueKind);
        Assert.Equal(JsonValueKind.Null, read.GetProperty("purchase").ValueKind);
        host.CalledAndLoggedNothing();
    }

    private static string? Text(JsonElement element, string name) => element.GetProperty(name).GetString();

    // What an app's webhook route does, and no more: the request's headers, its raw body and the time go to the
    // provider, and the reading decides the answer. The time is fixed here; an app passes its clock's.
    private static async Task ReadAsync(HttpContext context)
    {
        using var reader = new StreamReader(context.Request.Body, Encoding.UTF8);
        var body = await reader.ReadToEndAsync(context.RequestAborted);
        var provider = context.RequestServices.GetRequiredService<IBillingProvider>();

        var reading = provider.ReadWebhook(WebhookHeaders.From(context.Request.Headers), body, s_now);

        context.Response.StatusCode = reading switch
        {
            WebhookReading.Event => StatusCodes.Status200OK,
            WebhookReading.Unreadable => StatusCodes.Status400BadRequest,
            _ => StatusCodes.Status401Unauthorized
        };
        context.Response.ContentType = "application/json";

        var billingEvent = (reading as WebhookReading.Event)?.BillingEvent;

        await context.Response.WriteAsync(JsonSerializer.Serialize(new
        {
            Reading = reading.GetType().Name,
            billingEvent?.EventId,
            billingEvent?.EventType,
            billingEvent?.OccurredAt,
            billingEvent?.Subscription,
            billingEvent?.Purchase
        }, s_json), context.RequestAborted);
    }

    // The minimal host: Paddle registered from settings as an app registers it, and the one route.
    private sealed class WebhookHost(WebApplication app, PaddleStub paddle) : IAsyncDisposable
    {
        private readonly HttpClient _client = app.GetTestClient();

        public static async Task<WebhookHost> StartAsync()
        {
            var paddle = PaddleStub.Start();
            var builder = WebApplication.CreateEmptyBuilder(new WebApplicationOptions());
            builder.WebHost.UseTestServer();
            builder.Services.AddRoutingCore();
            builder.Services.AddLogging(logging => logging.SetMinimumLevel(LogLevel.Trace).AddProvider(paddle.Logs));
            builder.Services.AddPaddleBilling(PaddleSettings.Reader(PaddleSettings.Valid()), PaddleSettings.Prefix);
            builder.Services.AddHttpClient(PaddleBillingRegistration.HttpClientName)
                .ConfigurePrimaryHttpMessageHandler(() => paddle.Transport);

            var app = builder.Build();
            app.MapPost(Route, ReadAsync);
            await app.StartAsync(Token);

            return new WebhookHost(app, paddle);
        }

        public async Task<(HttpStatusCode Status, JsonElement Read)> PostAsync(string body, string? signature,
            string header = PaddleEvents.SignatureHeader)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, Route);
            request.Content = new StringContent(body, Encoding.UTF8, "application/json");

            if (signature is not null)
            {
                request.Headers.TryAddWithoutValidation(header, signature);
            }

            using var response = await _client.SendAsync(request, Token);
            using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Token));

            return (response.StatusCode, document.RootElement.Clone());
        }

        // Reading a webhook is the package's alone: nothing is asked of Paddle, and the package logs nothing (the
        // host logs its own lines, about its requests).
        public void CalledAndLoggedNothing()
        {
            Assert.Empty(paddle.Requests);
            Assert.DoesNotContain(paddle.Logs.Lines, line =>
                line.Category.StartsWith(typeof(PaddleBillingProvider).Namespace!, StringComparison.Ordinal));
        }

        public async ValueTask DisposeAsync()
        {
            _client.Dispose();
            await app.DisposeAsync();
            paddle.Dispose();
        }
    }
}
