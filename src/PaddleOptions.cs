namespace ArturRios.Billing.Paddle;

/// <summary>Which Paddle account the API talks to.</summary>
public enum PaddleEnvironments
{
    /// <summary>Paddle's sandbox, with its own keys and prices.</summary>
    Sandbox,

    /// <summary>Paddle's live account.</summary>
    Production
}

/// <summary>
///     Paddle's settings: the account, the credentials, the app's checkout page, and the price of every plan and cycle
///     and of every one-off product. A wrong one stops the app at start-up.
/// </summary>
/// <remarks>
///     <see cref="PaddleBillingRegistration.AddPaddleBilling(Microsoft.Extensions.DependencyInjection.IServiceCollection, Func{string, string?}, string, PaddleRegistrationOptions?)" />
///     builds it from the app's <c>{PREFIX}_PADDLE_*</c> settings; an app may also build it and pass it to the other
///     overload, which checks it by the same rules. The API key and the webhook secret are never logged nor put in a
///     message.
/// </remarks>
public sealed class PaddleOptions
{
    private const string EnvironmentSetting = "PADDLE_ENVIRONMENT";
    private const string ApiKeySetting = "PADDLE_API_KEY";
    private const string WebhookSecretSetting = "PADDLE_WEBHOOK_SECRET";
    private const string PriceIdsSetting = "PADDLE_PRICE_IDS";
    private const string CheckoutUrlSetting = "PADDLE_CHECKOUT_URL";
    private const string CouponIdsSetting = "PADDLE_COUPON_IDS";

    private const string SandboxKeyPrefix = "pdl_sdbx_";
    private const string LiveKeyPrefix = "pdl_live_";

    private const string Sandbox = "sandbox";
    private const string Production = "production";
    private const string AddressForm = "an absolute https address, or http on localhost";

    /// <summary>Which Paddle account is called. Setting <c>{PREFIX}_PADDLE_ENVIRONMENT</c>.</summary>
    public required PaddleEnvironments Environment { get; init; }

    /// <summary>
    ///     The API key, sent as <c>Authorization: Bearer</c> on every call. A <c>pdl_sdbx_</c> key is refused in
    ///     production, and a <c>pdl_live_</c> key in the sandbox. Setting <c>{PREFIX}_PADDLE_API_KEY</c>.
    /// </summary>
    public required string ApiKey { get; init; }

    /// <summary>
    ///     The notification destination's secret, which verifies <c>Paddle-Signature</c> and also keys the proof of the
    ///     app's reference. Setting <c>{PREFIX}_PADDLE_WEBHOOK_SECRET</c>.
    /// </summary>
    public required string WebhookSecret { get; init; }

    /// <summary>
    ///     The app's checkout page, which opens Paddle.js, sent as each transaction's <c>checkout.url</c>: an absolute
    ///     <c>https</c> address, or <c>http</c> on localhost. Setting <c>{PREFIX}_PADDLE_CHECKOUT_URL</c>.
    /// </summary>
    public required string CheckoutUrl { get; init; }

    /// <summary>
    ///     Each plan code and cycle, and each one-off product code, to its Paddle price id. Setting
    ///     <c>{PREFIX}_PADDLE_PRICE_IDS</c>: <c>plan:monthlyPriceId:yearlyPriceId</c> and <c>product:priceId</c>
    ///     entries, comma-separated.
    /// </summary>
    public required PlanMap Prices { get; init; }

    /// <summary>
    ///     The app's coupon codes to Paddle discount ids; empty when the app sells with none. Setting
    ///     <c>{PREFIX}_PADDLE_COUPON_IDS</c>: <c>code:discountId</c> entries, comma-separated.
    /// </summary>
    public CouponMap Coupons { get; init; } = CouponMap.Empty;

    /// <summary>
    ///     Reads the settings under the app's prefix. Throws, naming the settings in full and never their values, when a
    ///     required one is missing, when the environment is neither sandbox nor production, when the key's prefix
    ///     contradicts the environment, when the checkout address is not https (or http on localhost), when a map is
    ///     malformed or repeats a code or an id, or when the price map lacks a plan code the app requires.
    /// </summary>
    internal static PaddleOptions From(Func<string, string?> read, string prefix,
        IReadOnlyCollection<string>? requiredPlanCodes)
    {
        var settings = new PrefixedSettings(read, prefix);

        var missing = new[]
            {
                EnvironmentSetting, ApiKeySetting, WebhookSecretSetting, PriceIdsSetting, CheckoutUrlSetting
            }
            .Where(name => settings.Optional(name) is null)
            .Select(settings.FullName)
            .ToList();

        if (missing.Count > 0)
        {
            throw new InvalidOperationException(
                $"The settings {string.Join(", ", missing)} are required and are not set.");
        }

        var environment = settings.Required(EnvironmentSetting).ToLowerInvariant() switch
        {
            Sandbox => PaddleEnvironments.Sandbox,
            Production => PaddleEnvironments.Production,
            _ => throw settings.Invalid(EnvironmentSetting, $"{Sandbox} or {Production}")
        };

        var apiKey = settings.Required(ApiKeySetting);

        if (KeyOfTheOtherAccount(environment, apiKey) is { } other)
        {
            throw new InvalidOperationException(
                $"The setting {settings.FullName(ApiKeySetting)} holds a {other} key, but " +
                $"{settings.FullName(EnvironmentSetting)} is {Name(environment)}.");
        }

        var checkoutUrl = settings.Required(CheckoutUrlSetting);

        if (!IsCheckoutAddress(checkoutUrl))
        {
            throw settings.Invalid(CheckoutUrlSetting, AddressForm);
        }

        var prices = PlanMap.Parse(settings.Required(PriceIdsSetting), settings.FullName(PriceIdsSetting));
        var coupons = CouponMap.Parse(settings.Optional(CouponIdsSetting), settings.FullName(CouponIdsSetting));

        var lacking = LackingPlans(prices, requiredPlanCodes);

        if (lacking.Count > 0)
        {
            throw new InvalidOperationException(
                $"The setting {settings.FullName(PriceIdsSetting)} does not cover the app's plan codes: it lacks " +
                $"{Quoted(lacking)}.");
        }

        return new PaddleOptions
        {
            Environment = environment,
            ApiKey = apiKey,
            WebhookSecret = settings.Required(WebhookSecretSetting),
            CheckoutUrl = checkoutUrl,
            Prices = prices,
            Coupons = coupons
        };
    }

    /// <summary>
    ///     Checks ready options by the rules the settings follow. Throws, naming each option that breaks a rule and
    ///     never a value.
    /// </summary>
    internal void Check(IReadOnlyCollection<string>? requiredPlanCodes)
    {
        var faults = new List<string>();

        if (!Enum.IsDefined(Environment))
        {
            faults.Add($"{nameof(Environment)} must be {nameof(PaddleEnvironments.Sandbox)} or " +
                       $"{nameof(PaddleEnvironments.Production)}");
        }

        if (string.IsNullOrWhiteSpace(ApiKey))
        {
            faults.Add($"{nameof(ApiKey)} is required");
        }
        else if (KeyOfTheOtherAccount(Environment, ApiKey) is { } other)
        {
            faults.Add($"{nameof(ApiKey)} holds a {other} key, but {nameof(Environment)} is {Name(Environment)}");
        }

        if (string.IsNullOrWhiteSpace(WebhookSecret))
        {
            faults.Add($"{nameof(WebhookSecret)} is required");
        }

        if (string.IsNullOrWhiteSpace(CheckoutUrl))
        {
            faults.Add($"{nameof(CheckoutUrl)} is required");
        }
        else if (!IsCheckoutAddress(CheckoutUrl))
        {
            faults.Add($"{nameof(CheckoutUrl)} must be {AddressForm}");
        }

        if (Prices is null)
        {
            faults.Add($"{nameof(Prices)} is required");
        }
        else
        {
            var lacking = LackingPlans(Prices, requiredPlanCodes);

            if (lacking.Count > 0)
            {
                faults.Add($"{nameof(Prices)} does not cover the app's plan codes: it lacks {Quoted(lacking)}");
            }
        }

        if (Coupons is null)
        {
            faults.Add($"{nameof(Coupons)} must be set, empty when the app has no coupons");
        }

        if (faults.Count > 0)
        {
            throw new InvalidOperationException($"The Paddle options are invalid: {string.Join("; ", faults)}.");
        }
    }

    // The account a key says it belongs to, when that is not the environment's; null when the key fits or says nothing.
    private static string? KeyOfTheOtherAccount(PaddleEnvironments environment, string apiKey) => environment switch
    {
        PaddleEnvironments.Production when apiKey.StartsWith(SandboxKeyPrefix, StringComparison.Ordinal) => Sandbox,
        PaddleEnvironments.Sandbox when apiKey.StartsWith(LiveKeyPrefix, StringComparison.Ordinal) => "live",
        _ => null
    };

    private static string Name(PaddleEnvironments environment) =>
        environment == PaddleEnvironments.Production ? Production : Sandbox;

    // A payment page is never served in clear text outside a developer's machine.
    private static bool IsCheckoutAddress(string value) =>
        Uri.TryCreate(value, UriKind.Absolute, out var address) &&
        (address.Scheme == Uri.UriSchemeHttps || (address.Scheme == Uri.UriSchemeHttp && address.IsLoopback));

    // The plan codes the app requires that the map has no monthly or no yearly price for. The package knows no plan:
    // the map has only to cover the app's list, and may hold more.
    private static List<string> LackingPlans(PlanMap prices, IReadOnlyCollection<string>? requiredPlanCodes) =>
        (requiredPlanCodes ?? [])
        .Distinct(StringComparer.OrdinalIgnoreCase)
        .Where(code => prices.IdFor(code, BillingCycles.Monthly) is null ||
                       prices.IdFor(code, BillingCycles.Yearly) is null)
        .ToList();

    // A plan code is the app's own word, not a secret: naming it helps the operator find what is missing.
    private static string Quoted(IEnumerable<string> codes) =>
        $"the plan codes {string.Join(", ", codes.Select(code => $"'{code}'"))}";
}
