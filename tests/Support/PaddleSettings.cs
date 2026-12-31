namespace ArturRios.Billing.Paddle.Tests.Support;

/// <summary>
///     The settings the package's own tests register Paddle from, under the prefix <c>APP</c>. Every key, secret and id
///     is made up for the tests and is none of Paddle's.
/// </summary>
internal static class PaddleSettings
{
    public const string Prefix = "APP";

    public const string Environment = "APP_PADDLE_ENVIRONMENT";
    public const string ApiKeyName = "APP_PADDLE_API_KEY";
    public const string WebhookSecretName = "APP_PADDLE_WEBHOOK_SECRET";
    public const string PriceIdsName = "APP_PADDLE_PRICE_IDS";
    public const string CheckoutUrlName = "APP_PADDLE_CHECKOUT_URL";
    public const string CouponIdsName = "APP_PADDLE_COUPON_IDS";

    public const string ApiKey = "pdl_sdbx_apikey_fake_for_the_tests";
    public const string WebhookSecret = "pdl_ntfset_fake_for_the_tests";
    public const string CheckoutUrl = "https://checkout.example.com/checkout";

    public const string StarterMonthly = "pri_fake_starter_monthly";
    public const string StarterYearly = "pri_fake_starter_yearly";
    public const string GrowthMonthly = "pri_fake_growth_monthly";
    public const string GrowthYearly = "pri_fake_growth_yearly";
    public const string ScaleMonthly = "pri_fake_scale_monthly";
    public const string ScaleYearly = "pri_fake_scale_yearly";
    public const string Ebook = "pri_fake_ebook";
    public const string LaunchDiscount = "dsc_fake_launch";

    public const string PriceIds =
        $"starter:{StarterMonthly}:{StarterYearly},growth:{GrowthMonthly}:{GrowthYearly},"
        + $"scale:{ScaleMonthly}:{ScaleYearly},ebook:{Ebook}";

    /// <summary>Every setting, valid, for the sandbox.</summary>
    public static Dictionary<string, string?> Valid() => new()
    {
        [Environment] = "sandbox",
        [ApiKeyName] = ApiKey,
        [WebhookSecretName] = WebhookSecret,
        [PriceIdsName] = PriceIds,
        [CheckoutUrlName] = CheckoutUrl,
        [CouponIdsName] = $"launch:{LaunchDiscount}"
    };

    /// <summary>The read function an app would pass, over <paramref name="settings" />.</summary>
    public static Func<string, string?> Reader(Dictionary<string, string?> settings) =>
        settings.GetValueOrDefault;

    /// <summary>Valid options, as an app that builds them itself would.</summary>
    public static PaddleOptions Options(
        PaddleEnvironments environment = PaddleEnvironments.Sandbox,
        string apiKey = ApiKey,
        string webhookSecret = WebhookSecret,
        string checkoutUrl = CheckoutUrl,
        string priceIds = PriceIds) => new()
        {
            Environment = environment,
            ApiKey = apiKey,
            WebhookSecret = webhookSecret,
            CheckoutUrl = checkoutUrl,
            Prices = PlanMap.Parse(priceIds, "prices")
        };
}
