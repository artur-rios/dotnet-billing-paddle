using ArturRios.Billing.Paddle.Tests.Support;
using ArturRios.Billing.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace ArturRios.Billing.Paddle.Tests;

/// <summary>
///     UC-01: the app registers Paddle as its <see cref="IBillingProvider" />, from settings read under its prefix or
///     from a ready options object, and registering reaches nothing (FR-RG-01, FR-RG-02, FR-RG-13 – FR-RG-16, FR-CL-08,
///     FR-CL-12).
/// </summary>
[Trait("Category", "Unit")]
public sealed class PaddleRegistrationTests
{
    private static (ServiceProvider Services, ProgrammableHttpHandler Handler) Register(
        Dictionary<string, string?> settings, PaddleRegistrationOptions? options = null) =>
        Build(services => services.AddPaddleBilling(PaddleSettings.Reader(settings), PaddleSettings.Prefix, options));

    private static (ServiceProvider Services, ProgrammableHttpHandler Handler) Register(PaddleOptions options,
        PaddleRegistrationOptions? registration = null) =>
        Build(services => services.AddPaddleBilling(options, registration));

    private static (ServiceProvider Services, ProgrammableHttpHandler Handler) Build(
        Action<IServiceCollection> register)
    {
        var handler = new ProgrammableHttpHandler();
        var services = new ServiceCollection();
        register(services);
        services.AddHttpClient(PaddleBillingRegistration.HttpClientName)
            .ConfigurePrimaryHttpMessageHandler(() => handler);

        return (services.BuildServiceProvider(), handler);
    }

    [Fact]
    public void GivenPaddleSettings_WhenTheAppRegisters_ThenThePaddleProviderIsRegistered()
    {
        // Given
        var (services, handler) = Register(PaddleSettings.Valid());
        using var _ = services;

        // When
        var provider = services.GetRequiredService<IBillingProvider>();

        // Then: Paddle, named paddle, calling the sandbox, and nothing was called (FR-RG-13 – FR-RG-15)
        Assert.IsType<PaddleBillingProvider>(provider);
        Assert.Equal("paddle", provider.Name);
        Assert.Equal("https://sandbox-api.paddle.com/",
            services.GetRequiredService<PaddleClient>().BaseAddress?.ToString());
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public void GivenTheProductionEnvironment_WhenTheAppRegisters_ThenTheClientCallsTheLiveApi()
    {
        // Given (FR-RG-14)
        var settings = PaddleSettings.Valid();
        settings[PaddleSettings.Environment] = "production";
        settings[PaddleSettings.ApiKeyName] = "pdl_live_apikey_fake_for_the_tests";

        // When
        var (services, _) = Register(settings);
        using var __ = services;

        // Then
        Assert.Equal("https://api.paddle.com/",
            services.GetRequiredService<PaddleClient>().BaseAddress?.ToString());
        Assert.Equal("https://api.paddle.com/",
            ((PaddleBillingProvider)services.GetRequiredService<IBillingProvider>()).Client.BaseAddress?.ToString());
    }

    [Fact]
    public void GivenTheRegisteredClient_WhenItIsBuilt_ThenItCarriesTheKeyAsABearerTokenAndA15SecondTimeout()
    {
        // Given
        var (services, _) = Register(PaddleSettings.Valid());
        using var __ = services;

        // When
        using var client = services.GetRequiredService<IHttpClientFactory>()
            .CreateClient(PaddleBillingRegistration.HttpClientName);

        // Then (FR-CL-08, FR-CL-12)
        Assert.Equal(TimeSpan.FromSeconds(15), client.Timeout);
        Assert.Equal(TimeSpan.FromSeconds(15), PaddleClient.Timeout);
        Assert.Equal($"Bearer {PaddleSettings.ApiKey}", client.DefaultRequestHeaders.Authorization?.ToString());
    }

    [Fact]
    public void GivenPaddleSettings_WhenTheAppRegisters_ThenTheOptionsItReadAreRegistered()
    {
        // When
        var (services, _) = Register(PaddleSettings.Valid());
        using var __ = services;

        // Then
        var options = services.GetRequiredService<PaddleOptions>();
        Assert.Same(options, services.GetRequiredService<PaddleOptions>());
        Assert.Same(options, ((PaddleBillingProvider)services.GetRequiredService<IBillingProvider>()).Options);
        Assert.Equal(PaddleSettings.WebhookSecret, options.WebhookSecret);
        Assert.Equal(PaddleSettings.Ebook, options.Prices.IdFor("ebook", null));
    }

    [Fact]
    public void GivenAMissingSetting_WhenTheAppRegisters_ThenStartUpFailsNamingItAndNothingIsRegistered()
    {
        // Given (AF-01)
        var settings = PaddleSettings.Valid();
        settings.Remove(PaddleSettings.WebhookSecretName);
        var services = new ServiceCollection();

        // When
        var exception = Assert.Throws<InvalidOperationException>(() =>
            services.AddPaddleBilling(PaddleSettings.Reader(settings), PaddleSettings.Prefix));

        // Then
        Assert.Contains(PaddleSettings.WebhookSecretName, exception.Message);
        Assert.Empty(services);
    }

    [Fact]
    public void GivenRequiredPlanCodesThePriceMapLacks_WhenTheAppRegisters_ThenStartUpFailsNamingThem()
    {
        // Given (AF-06)
        var options = new PaddleRegistrationOptions { RequiredPlanCodes = ["starter", "team"] };

        // When
        var exception = Assert.Throws<InvalidOperationException>(() => Register(PaddleSettings.Valid(), options));

        // Then
        Assert.Contains(PaddleSettings.PriceIdsName, exception.Message);
        Assert.Contains("'team'", exception.Message);
    }

    [Fact]
    public void GivenRequiredPlanCodesThePriceMapCovers_WhenTheAppRegisters_ThenItSucceeds()
    {
        // Given
        var options = new PaddleRegistrationOptions { RequiredPlanCodes = ["starter", "growth", "scale"] };

        // When
        var (services, _) = Register(PaddleSettings.Valid(), options);
        using var __ = services;

        // Then
        Assert.Equal("paddle", services.GetRequiredService<IBillingProvider>().Name);
    }

    [Fact]
    public void GivenTheAppsProofOptions_WhenTheAppRegisters_ThenTheProviderIsGivenThem()
    {
        // Given (FR-RG-16)
        var proof = new ReferenceProofOptions { ReferenceField = "app_ref", ProofField = "app_ref_proof" };

        // When
        var (services, _) = Register(PaddleSettings.Valid(), new PaddleRegistrationOptions { ReferenceProof = proof });
        using var __ = services;

        // Then
        Assert.Same(proof, ((PaddleBillingProvider)services.GetRequiredService<IBillingProvider>()).ProofOptions);
        Assert.Same(proof, services.GetRequiredService<ReferenceProofOptions>());
    }

    [Fact]
    public void GivenNoProofOptions_WhenTheAppRegisters_ThenTheLibrarysDefaultsAreUsed()
    {
        // When (FR-RG-16)
        var (services, _) = Register(PaddleSettings.Valid());
        using var __ = services;

        // Then
        Assert.Same(ReferenceProofOptions.Default,
            ((PaddleBillingProvider)services.GetRequiredService<IBillingProvider>()).ProofOptions);
        Assert.Same(ReferenceProofOptions.Default, services.GetRequiredService<ReferenceProofOptions>());
    }

    [Fact]
    public void GivenAReadyOptionsObject_WhenTheAppRegistersIt_ThenThePaddleProviderIsRegistered()
    {
        // Given (AF-08, FR-RG-02)
        var options = PaddleSettings.Options(PaddleEnvironments.Production, "pdl_live_apikey_fake_for_the_tests");
        var proof = new ReferenceProofOptions { Label = "app/reference-proof/v1" };

        // When
        var (services, handler) = Register(options, new PaddleRegistrationOptions
        {
            RequiredPlanCodes = ["starter"],
            ReferenceProof = proof
        });
        using var _ = services;

        // Then
        var provider = Assert.IsType<PaddleBillingProvider>(services.GetRequiredService<IBillingProvider>());
        Assert.Equal("paddle", provider.Name);
        Assert.Same(options, provider.Options);
        Assert.Same(options, services.GetRequiredService<PaddleOptions>());
        Assert.Same(proof, provider.ProofOptions);
        Assert.Equal("https://api.paddle.com/", provider.Client.BaseAddress?.ToString());
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public void GivenAReadyOptionsObjectWithNoRegistrationOptions_WhenTheAppRegistersIt_ThenTheDefaultsAreUsed()
    {
        // When (AF-08)
        var (services, _) = Register(PaddleSettings.Options());
        using var __ = services;

        // Then
        Assert.Same(ReferenceProofOptions.Default,
            ((PaddleBillingProvider)services.GetRequiredService<IBillingProvider>()).ProofOptions);
    }

    [Fact]
    public void GivenAReadyOptionsObjectThatBreaksARule_WhenTheAppRegistersIt_ThenStartUpFailsAndNothingIsRegistered()
    {
        // Given (AF-08)
        var options = PaddleSettings.Options(checkoutUrl: "http://checkout.example.com/checkout");
        var services = new ServiceCollection();

        // When
        var exception = Assert.Throws<InvalidOperationException>(() => services.AddPaddleBilling(options));

        // Then
        Assert.Contains(nameof(PaddleOptions.CheckoutUrl), exception.Message);
        Assert.Empty(services);
    }

    [Fact]
    public void GivenAReadyOptionsObjectLackingARequiredPlan_WhenTheAppRegistersIt_ThenStartUpFailsNamingIt()
    {
        // Given (AF-08, AF-06)
        var registration = new PaddleRegistrationOptions { RequiredPlanCodes = ["team"] };

        // When
        var exception = Assert.Throws<InvalidOperationException>(() =>
            new ServiceCollection().AddPaddleBilling(PaddleSettings.Options(), registration));

        // Then
        Assert.Contains("'team'", exception.Message);
    }

    [Fact]
    public void GivenNoServicesReaderOrOptions_WhenTheAppRegisters_ThenTheArgumentIsRefused()
    {
        // Given
        var read = PaddleSettings.Reader(PaddleSettings.Valid());

        // Then
        Assert.Throws<ArgumentNullException>(() =>
            PaddleBillingRegistration.AddPaddleBilling(null!, read, PaddleSettings.Prefix));
        Assert.Throws<ArgumentNullException>(() =>
            new ServiceCollection().AddPaddleBilling(null!, PaddleSettings.Prefix));
        Assert.Throws<ArgumentNullException>(() =>
            PaddleBillingRegistration.AddPaddleBilling(null!, PaddleSettings.Options()));
        Assert.Throws<ArgumentNullException>(() =>
            new ServiceCollection().AddPaddleBilling((PaddleOptions)null!));
    }

    [Fact]
    public void GivenEachProviderResolved_WhenTheAppAsksAgain_ThenItGetsAProviderOverAFreshClient()
    {
        // Given: the client is the factory's, whose handlers are recycled, so the provider is not kept
        var (services, _) = Register(PaddleSettings.Valid());
        using var __ = services;

        // When
        var first = services.GetRequiredService<IBillingProvider>();
        var second = services.GetRequiredService<IBillingProvider>();

        // Then
        Assert.NotSame(first, second);
        Assert.NotSame(((PaddleBillingProvider)first).Client, ((PaddleBillingProvider)second).Client);
    }
}
