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
///     an app builds it, logging everything, with a stub handler in place of the network.
/// </summary>
[Trait("Category", "Unit")]
public sealed class PaddleHttpLoggingTests
{
    private const string Path = "/customers/ctm_fake_customer_not_to_be_logged/portal-sessions";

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
}
