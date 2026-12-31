using ArturRios.Billing.Paddle.Tests.Support;
using ArturRios.Billing.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace ArturRios.Billing.Paddle.Tests.Conformance;

/// <summary>
///     What the conformance kit checks the provider with: Paddle registered from settings that map the kit's catalog to
///     made-up Paddle ids, every request routed to <see cref="PaddleStub" />, webhooks signed the way Paddle signs
///     them, and what Paddle's API documents (NFR-07).
/// </summary>
public sealed class PaddleFixture : IBillingProviderFixture
{
    /// <summary>The made-up price id the kit plan's monthly cycle maps to.</summary>
    public const string PlanMonthlyPriceId = "pri_kit_fake_plan_monthly";

    /// <summary>The made-up price id the kit plan's yearly cycle maps to.</summary>
    public const string PlanYearlyPriceId = "pri_kit_fake_plan_yearly";

    /// <summary>The made-up price id the kit product maps to.</summary>
    public const string ProductPriceId = "pri_kit_fake_product";

    /// <summary>The made-up discount id the kit coupon maps to.</summary>
    public const string DiscountId = "dsc_kit_fake_coupon";

    private const string Environment = "PADDLE_ENVIRONMENT";
    private const string ApiKey = "PADDLE_API_KEY";
    private const string WebhookSecretSetting = "PADDLE_WEBHOOK_SECRET";
    private const string PriceIds = "PADDLE_PRICE_IDS";
    private const string CheckoutUrl = "PADDLE_CHECKOUT_URL";
    private const string CouponIds = "PADDLE_COUPON_IDS";

    // A secret in the form of Paddle's, of another notification destination: not the one the settings carry.
    private const string AnotherWebhookSecret =
        "pdl_ntfset_conformance_sentinel_of_another_destination_not_a_real_secret";

    // The stub writes an event about the catalog's plan or product with the price id the settings map it to.
    private readonly PaddleStub _stub = new()
    {
        Prices = PlanMap.Parse(PriceMap(ConformanceCatalog.Default), PriceIds)
    };

    /// <summary>A sentinel notification secret, never a real one.</summary>
    public string WebhookSecret => "pdl_ntfset_conformance_sentinel_not_a_real_secret";

    /// <inheritdoc />
    public IBillingProviderStub Stub => _stub;

    /// <summary>
    ///     Signs a body the way Paddle does, in <c>Paddle-Signature</c>, with <see cref="WebhookSecret" />.
    /// </summary>
    public IWebhookSigner Signer => PaddleEvents.Signer(WebhookSecret);

    /// <summary>
    ///     Signs as <see cref="Signer" /> does, with the secret of another notification destination: a webhook the
    ///     provider under test must read Invalid.
    /// </summary>
    public IWebhookSigner SignerWithAnotherSecret => PaddleEvents.Signer(AnotherWebhookSecret);

    /// <inheritdoc />
    public ProviderCapabilities Capabilities { get; } = new()
    {
        Styles = new HashSet<CheckoutStyles> { CheckoutStyles.Embedded },
        CanCancelCheckout = true,
        SubscriptionStatuses =
        [
            new DocumentedStatus<SubscriptionStates>("trialing", SubscriptionStates.Trialing),
            new DocumentedStatus<SubscriptionStates>("active", SubscriptionStates.Active),
            new DocumentedStatus<SubscriptionStates>("past_due", SubscriptionStates.PastDue),
            new DocumentedStatus<SubscriptionStates>("paused", SubscriptionStates.Paused),
            new DocumentedStatus<SubscriptionStates>("canceled", SubscriptionStates.Canceled)
        ],
        CheckoutStatuses =
        [
            new DocumentedStatus<CheckoutStates>("draft", CheckoutStates.Open),
            new DocumentedStatus<CheckoutStates>("ready", CheckoutStates.Open),
            new DocumentedStatus<CheckoutStates>("billed", CheckoutStates.Paid),
            new DocumentedStatus<CheckoutStates>("paid", CheckoutStates.Paid),
            new DocumentedStatus<CheckoutStates>("completed", CheckoutStates.Paid),
            new DocumentedStatus<CheckoutStates>("past_due", CheckoutStates.Paid),
            new DocumentedStatus<CheckoutStates>("canceled", CheckoutStates.Canceled)
        ],
        WebhookTolerance = TimeSpan.FromMinutes(5),

        // A Paddle price has one unit_price, in one currency, and the package reports that one amount (FR-PR-04):
        // the stub lists every price in this currency.
        Currencies = [PaddleStub.PriceCurrency],
        TakesIdempotencyKeys = false
    };

    /// <inheritdoc />
    public void Register(IServiceCollection services, Func<string, string?> read, string prefix,
        ReferenceProofOptions proofOptions)
    {
        _stub.ProofOptions = proofOptions;
        services.AddPaddleBilling(read, prefix, new PaddleRegistrationOptions { ReferenceProof = proofOptions });
        services.AddHttpClient(PaddleBillingRegistration.HttpClientName)
            .ConfigurePrimaryHttpMessageHandler(() => _stub.Transport);
    }

    /// <inheritdoc />
    public IReadOnlyDictionary<string, string> Settings(string prefix, ConformanceCatalog catalog) =>
        new Dictionary<string, string>
        {
            [$"{prefix}_{Environment}"] = "sandbox",
            [$"{prefix}_{ApiKey}"] = "pdl_sdbx_apikey_conformance_sentinel_not_a_real_key",
            [$"{prefix}_{WebhookSecretSetting}"] = WebhookSecret,
            [$"{prefix}_{PriceIds}"] = PriceMap(catalog),
            [$"{prefix}_{CheckoutUrl}"] = "https://app.kit.example/checkout",
            [$"{prefix}_{CouponIds}"] = $"{catalog.CouponCode}:{DiscountId}"
        };

    // The price map setting: the catalog's plan, monthly and yearly, and its product, each to a made-up price id.
    private static string PriceMap(ConformanceCatalog catalog) =>
        $"{catalog.PlanCode}:{PlanMonthlyPriceId}:{PlanYearlyPriceId},{catalog.ProductCode}:{ProductPriceId}";

    /// <inheritdoc />
    public IReadOnlyCollection<string> RequiredSettings(string prefix) =>
    [
        $"{prefix}_{Environment}", $"{prefix}_{ApiKey}", $"{prefix}_{WebhookSecretSetting}", $"{prefix}_{PriceIds}",
        $"{prefix}_{CheckoutUrl}"
    ];
}
