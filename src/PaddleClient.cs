namespace ArturRios.Billing.Paddle;

/// <summary>
///     Paddle's REST API: the calls billing makes, through the <see cref="HttpClient" /> the registration configures
///     with the environment's address, the timeout and the API key as a bearer token. Each use case adds its calls.
/// </summary>
/// <param name="http">The registration's client.</param>
internal sealed class PaddleClient(HttpClient http)
{
    /// <summary>How long a call may take.</summary>
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(15);

    /// <summary>The address the calls go to.</summary>
    public Uri? BaseAddress => http.BaseAddress;
}
