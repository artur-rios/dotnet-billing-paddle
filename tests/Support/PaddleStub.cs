using ArturRios.Billing.Testing;

namespace ArturRios.Billing.Paddle.Tests.Support;

/// <summary>
///     Paddle's REST API, stubbed for the conformance kit: every request the provider under test makes reaches
///     <see cref="Handler" />, which knows nothing of Paddle; this class turns the kit's neutral answers into Paddle's
///     routes and JSON bodies. Each use case adds the routes of its operations, ported from Heimdall's stub, and UC-11
///     the bodies of Paddle's events.
/// </summary>
public sealed class PaddleStub : IBillingProviderStub
{
    private readonly List<StubCall> _calls = [];

    /// <summary>The handler the provider's typed client sends through; it never opens a connection.</summary>
    public ProgrammableHttpHandler Handler { get; } = new();

    /// <summary>
    ///     The reference proof options the fixture was registered with: the names a checkout's reference and proof are
    ///     read under in <c>custom_data</c> (UC-02), and written under in an event (UC-11).
    /// </summary>
    public ReferenceProofOptions ProofOptions { get; set; } = ReferenceProofOptions.Default;

    /// <inheritdoc />
    public IReadOnlyList<StubCall> Calls => _calls;

    /// <inheritdoc />
    public void Answer(ProviderOperations operation, StubAnswer answer) =>
        throw new NotSupportedException(
            $"{UseCaseOf(operation)} adds the stub's route for {operation}; the stub has none yet.");

    /// <inheritdoc />
    public string SubscriptionEventBody(StubSubscriptionEvent subscriptionEvent) =>
        throw new NotSupportedException("UC-11 writes the body of Paddle's subscription events.");

    /// <inheritdoc />
    public string PurchaseEventBody(StubPurchaseEvent purchaseEvent) =>
        throw new NotSupportedException("UC-11 writes the body of Paddle's transaction.completed event.");

    /// <inheritdoc />
    public string MalformedEventBody() =>
        throw new NotSupportedException("UC-11 writes a body that is no event of Paddle's.");

    private static string UseCaseOf(ProviderOperations operation) => operation switch
    {
        ProviderOperations.CreateCheckout => "UC-02",
        ProviderOperations.GetCheckoutState => "UC-03",
        ProviderOperations.CancelCheckout => "UC-04",
        ProviderOperations.ChangePlan => "UC-05",
        ProviderOperations.ChangeQuantity => "UC-06",
        ProviderOperations.CancelSubscription => "UC-07",
        ProviderOperations.GetSubscriptionState => "UC-08",
        ProviderOperations.CreatePortalSession => "UC-09",
        ProviderOperations.GetPrices => "UC-10",
        _ => "A later use case"
    };
}
