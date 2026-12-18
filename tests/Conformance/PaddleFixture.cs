using ArturRios.Billing.Paddle.Tests.Support;
using ArturRios.Billing.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace ArturRios.Billing.Paddle.Tests.Conformance;

/// <summary>
///     What the conformance kit checks the provider with. The capability declaration is empty until the use cases fill
///     it in from Paddle's API: UC-01 registers the provider here, and the conformance suites are derived for this
///     fixture once there is a provider to check.
/// </summary>
public sealed class PaddleFixture : IBillingProviderFixture
{
    /// <summary>A sentinel notification secret, never a real one.</summary>
    public string WebhookSecret => "pdl_ntfset_conformance_sentinel_not_a_real_secret";

    /// <inheritdoc />
    public IBillingProviderStub Stub { get; } = new PaddleStub();

    /// <inheritdoc />
    public IWebhookSigner Signer =>
        throw new NotSupportedException("UC-11 signs webhooks the way Paddle does (Paddle-Signature).");

    /// <inheritdoc />
    public ProviderCapabilities Capabilities { get; } = new()
    {
        Styles = new HashSet<CheckoutStyles>(),
        CanCancelCheckout = false,
        SubscriptionStatuses = [],
        CheckoutStatuses = [],
        WebhookTolerance = TimeSpan.Zero,
        Currencies = [],
        TakesIdempotencyKeys = false
    };

    /// <inheritdoc />
    public void Register(IServiceCollection services, Func<string, string?> read, string prefix,
        ReferenceProofOptions proofOptions) =>
        throw new NotSupportedException("UC-01 registers the provider.");

    /// <inheritdoc />
    public IReadOnlyDictionary<string, string> Settings(string prefix, ConformanceCatalog catalog) =>
        throw new NotSupportedException("UC-01 maps the catalog to Paddle's ids.");
}
