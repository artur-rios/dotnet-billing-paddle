namespace ArturRios.Billing.Paddle;

/// <summary>What the app adds to its settings when it registers Paddle.</summary>
public sealed class PaddleRegistrationOptions
{
    /// <summary>
    ///     The app's plan codes. When given, start-up fails unless the price map holds a monthly and a yearly price for
    ///     each of them; the map may hold other plans too. The package itself knows no plan.
    /// </summary>
    public IReadOnlyCollection<string>? RequiredPlanCodes { get; init; }

    /// <summary>
    ///     How references are signed and verified, and the <c>custom_data</c> fields that carry them;
    ///     <see cref="ReferenceProofOptions.Default" /> when not set.
    /// </summary>
    public ReferenceProofOptions? ReferenceProof { get; init; }
}
