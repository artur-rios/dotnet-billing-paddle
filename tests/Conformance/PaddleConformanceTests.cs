using ArturRios.Billing.Testing;

namespace ArturRios.Billing.Paddle.Tests.Conformance;

/// <summary>
///     The conformance kit's suites for Paddle. Each suite is derived here once, over <see cref="PaddleFixture" />, with
///     nothing overridden and no check left out, in the use case after which everything the suite calls exists; xUnit
///     runs every check a derived class inherits.
/// </summary>
public static class PaddleConformanceTests
{
    /// <summary>
    ///     UC-01: the settings are read under the app's prefix, a missing one fails registration by name, no failure
    ///     shows a value, registering calls nothing, and the provider's name is a path segment.
    /// </summary>
    public sealed class Settings : SettingsConformance<PaddleFixture>;
}
