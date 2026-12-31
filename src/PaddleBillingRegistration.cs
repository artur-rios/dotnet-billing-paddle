using System.Net.Http.Headers;
using Microsoft.Extensions.DependencyInjection;

namespace ArturRios.Billing.Paddle;

/// <summary>Registers Paddle as the app's <see cref="IBillingProvider" />.</summary>
public static class PaddleBillingRegistration
{
    /// <summary>
    ///     The provider's name, <c>paddle</c>: what <see cref="IBillingProvider.Name" /> answers, usable as a webhook
    ///     route's segment.
    /// </summary>
    public const string ProviderName = "paddle";

    /// <summary>
    ///     The name of the <see cref="IHttpClientFactory" /> client every Paddle call goes through; a test configures its
    ///     primary handler by this name.
    /// </summary>
    public const string HttpClientName = "ArturRios.Billing.Paddle";

    private const string SandboxAddress = "https://sandbox-api.paddle.com";
    private const string ProductionAddress = "https://api.paddle.com";

    /// <summary>
    ///     Reads the <c>{prefix}_PADDLE_*</c> settings, checks them, and registers
    ///     <see cref="PaddleBillingProvider" /> as <see cref="IBillingProvider" />. Nothing is sent to Paddle.
    /// </summary>
    /// <param name="services">The app's services.</param>
    /// <param name="read">
    ///     Reads a setting by its full name, such as <see cref="Environment.GetEnvironmentVariable(string)" />.
    /// </param>
    /// <param name="prefix">The app's own setting prefix, such as <c>MYAPP</c>.</param>
    /// <param name="options">The app's required plan codes and reference proof options, if any.</param>
    /// <returns>The services, for chaining.</returns>
    /// <exception cref="InvalidOperationException">
    ///     A setting is missing or wrong: the message names every missing setting, or the wrong one, and never a value.
    /// </exception>
    public static IServiceCollection AddPaddleBilling(this IServiceCollection services, Func<string, string?> read,
        string prefix, PaddleRegistrationOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        var registration = options ?? new PaddleRegistrationOptions();

        return services.AddPaddle(PaddleOptions.From(read, prefix, registration.RequiredPlanCodes), registration);
    }

    /// <summary>
    ///     Checks ready options by the rules the settings follow, and registers <see cref="PaddleBillingProvider" /> as
    ///     <see cref="IBillingProvider" />. Nothing is sent to Paddle.
    /// </summary>
    /// <param name="services">The app's services.</param>
    /// <param name="options">The options to register.</param>
    /// <param name="registration">The app's required plan codes and reference proof options, if any.</param>
    /// <returns>The services, for chaining.</returns>
    /// <exception cref="InvalidOperationException">An option breaks a rule: the message names it and never a value.</exception>
    public static IServiceCollection AddPaddleBilling(this IServiceCollection services, PaddleOptions options,
        PaddleRegistrationOptions? registration = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(options);
        registration ??= new PaddleRegistrationOptions();
        options.Check(registration.RequiredPlanCodes);

        return services.AddPaddle(options, registration);
    }

    private static IServiceCollection AddPaddle(this IServiceCollection services, PaddleOptions options,
        PaddleRegistrationOptions registration)
    {
        var proofOptions = registration.ReferenceProof ?? ReferenceProofOptions.Default;

        services.AddSingleton(options);
        services.AddSingleton(proofOptions);
        services.AddHttpClient<PaddleClient>(HttpClientName, client =>
            {
                client.BaseAddress = new Uri(options.Environment == PaddleEnvironments.Production
                    ? ProductionAddress
                    : SandboxAddress);
                client.Timeout = PaddleClient.Timeout;
                client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", options.ApiKey);
            })
            // The factory's own loggers write each request's full address, customer and subscription ids included;
            // the package logs a path template instead (FR-CL-09, FR-CL-11).
            .RemoveAllLoggers();

        // Transient: the client it holds is the factory's, whose handlers are recycled.
        services.AddTransient<IBillingProvider>(provider =>
            new PaddleBillingProvider(provider.GetRequiredService<PaddleClient>(), options, proofOptions));

        return services;
    }
}
