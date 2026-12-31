using ArturRios.Billing.Testing;

namespace ArturRios.Billing.Paddle.Tests.Conformance;

/// <summary>
///     The conformance kit's suites for Paddle: all seven a provider package derives. Each is derived here once, over
///     <see cref="PaddleFixture" />, with nothing overridden and no check left out; xUnit runs every check a derived
///     class inherits.
/// </summary>
/// <remarks>
///     For each check the kit builds the provider from the fixture's settings: every request must reach the stub, and
///     no log line may carry an id, a reference, a key, a secret or a webhook body. The kit's eighth suite,
///     <c>BillingOffConformance</c>, checks the core's own null provider, and is not a provider package's to derive.
/// </remarks>
public static class PaddleConformanceTests
{
    /// <summary>
    ///     UC-01: the settings are read under the app's prefix, a missing one fails registration by name, no failure
    ///     shows a value, registering calls nothing, and the provider's name is a path segment.
    /// </summary>
    public sealed class Settings : SettingsConformance<PaddleFixture>;

    /// <summary>
    ///     UC-02 to UC-04: a checkout opens in the embedded style, the declared one, and the hosted style is refused;
    ///     the library's refusals are answered before any call; a customer's email reaches Paddle; every transaction
    ///     status maps to its declared state and no other is guessed; and a cancel ends Canceled for an open
    ///     checkout and AlreadyPaid for a paid one. The checks for a provider that cannot cancel a checkout, and for
    ///     an expired checkout, are moot by the declaration: Paddle cancels a transaction, and expires none.
    /// </summary>
    public sealed class Checkout : CheckoutConformance<PaddleFixture>;

    /// <summary>
    ///     UC-11: a webhook is read only when its <c>Paddle-Signature</c> verifies under the provider's own secret,
    ///     against the <c>now</c> the caller passes and within the declared five minutes, at their edges; a signed
    ///     body that is no event of Paddle's is Unreadable; the header is found under a name in any case; and reading
    ///     never throws, whatever the body and the headers.
    /// </summary>
    public sealed class Webhook : WebhookConformance<PaddleFixture>;

    /// <summary>
    ///     UC-02 and UC-11: a checkout, for a subscription and for a one-off purchase, reaches Paddle with its
    ///     reference and a proof the library verifies; a signed event reports its reference only with a valid proof,
    ///     and none for a missing, malformed or wrong one; and a provider registered with other reference proof
    ///     options signs and verifies with them, under their field names.
    /// </summary>
    public sealed class ReferenceProof : ReferenceProofConformance<PaddleFixture>;

    /// <summary>
    ///     UC-05 to UC-08 and UC-11: every subscription status Paddle documents, read from a signed event, maps to its
    ///     declared state and keeps the raw status, and any other is Unknown; a price outside the price map names no
    ///     plan; a scheduled cancellation is reported with its time; only Paddle's <c>canceled</c> answers Canceled
    ///     when the app asks, and a status Paddle does not document is Unavailable; the library's own refusal of a
    ///     plan change, and of a quantity change, is answered before any call; and a cancellation reaches Paddle
    ///     with the timing asked.
    /// </summary>
    public sealed class Subscription : SubscriptionConformance<PaddleFixture>;

    /// <summary>
    ///     UC-09 and UC-10: a portal session is an absolute address; every entry of the kit's catalog, the plan in
    ///     each cycle and the one-off product, has one price, with an amount in the one currency declared; and every
    ///     price comes back in the contract's shape: at least one amount, no currency twice, each a whole number of
    ///     minor units with a three-letter currency code, the product's with no cycle.
    /// </summary>
    public sealed class PortalAndPrice : PortalAndPriceConformance<PaddleFixture>;

    /// <summary>
    ///     UC-02 to UC-10: each of the nine operations answers Ok with its value, Rejected with Paddle's error code
    ///     for a client error, and Unavailable for a server error, a timeout, a network failure and an answer that is
    ///     not what was asked, and never throws; the read of whether a subscription is canceled answers Unavailable
    ///     for a client error too; and a creating or changing operation refuses a missing or over-long idempotency
    ///     key before any call. The check that a key reaches the stub unchanged is moot by the declaration: Paddle
    ///     takes none.
    /// </summary>
    public sealed class BillingResult : BillingResultConformance<PaddleFixture>;
}
