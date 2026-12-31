using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace ArturRios.Billing.Paddle;

/// <summary>
///     Checks the <c>Paddle-Signature</c> header of a webhook request (FR-WH-01 – FR-WH-05): it tells a request Paddle
///     sent, and sent now, from a forged or a replayed one.
/// </summary>
internal static class PaddleSignature
{
    /// <summary>The header's name, as Paddle writes it; a request may carry it in any case.</summary>
    public const string HeaderName = "Paddle-Signature";

    private const string TimestampKey = "ts";
    private const string SignatureKey = "h1";

    /// <summary>
    ///     How far a signature's time may be from the caller's <c>now</c>, either way; the bound itself is within.
    ///     Heimdall's five minutes, kept, though Paddle's own SDKs default to five seconds (BR-25).
    /// </summary>
    public static readonly TimeSpan Tolerance = TimeSpan.FromMinutes(5);

    /// <summary>
    ///     The signature header among a request's headers, found whatever the case of its name and whether or not
    ///     the dictionary matches names in any case.
    /// </summary>
    /// <param name="headers">The request's headers.</param>
    /// <returns>The header's value; null when the request carries none.</returns>
    public static string? HeaderIn(IReadOnlyDictionary<string, string>? headers)
    {
        if (headers is null)
        {
            return null;
        }

        if (headers.TryGetValue(HeaderName, out var exact))
        {
            return exact;
        }

        foreach (var (name, value) in headers)
        {
            if (string.Equals(name, HeaderName, StringComparison.OrdinalIgnoreCase))
            {
                return value;
            }
        }

        return null;
    }

    /// <summary>
    ///     Whether <paramref name="header" /> (<c>ts=&lt;unix&gt;;h1=&lt;hex&gt;[;h1=&lt;hex&gt;]</c>) signs
    ///     <paramref name="body" /> with <paramref name="secret" />: some <c>h1</c> is the HMAC-SHA256 of
    ///     <c>"{ts}:{body}"</c> under the secret, and <c>ts</c> is within <see cref="Tolerance" /> of
    ///     <paramref name="now" />, either way. Paddle sends more than one <c>h1</c> while a secret is rotated out;
    ///     every one is compared, in constant time.
    /// </summary>
    /// <param name="header">The header's value; null when the request carries none.</param>
    /// <param name="body">The request's raw body, exactly as received.</param>
    /// <param name="secret">The notification destination's secret.</param>
    /// <param name="now">The time to hold the signature's against: the caller's, never the system clock's.</param>
    /// <returns>
    ///     True only for an authentic request. A missing or unparsable header, one with no <c>ts</c> or no <c>h1</c>,
    ///     a <c>ts</c> that is not a whole number of Unix seconds, and an empty secret are false; nothing throws.
    /// </returns>
    public static bool IsValid(string? header, string body, string secret, DateTimeOffset now)
    {
        if (string.IsNullOrWhiteSpace(header) || string.IsNullOrEmpty(secret))
        {
            return false;
        }

        string? timestamp = null;
        var signatures = new List<string>();

        foreach (var part in header.Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            var separator = part.IndexOf('=', StringComparison.Ordinal);

            if (separator <= 0)
            {
                continue;
            }

            var key = part[..separator];
            var value = part[(separator + 1)..];

            if (key == TimestampKey)
            {
                timestamp ??= value;
            }
            else if (key == SignatureKey)
            {
                signatures.Add(value);
            }
        }

        if (timestamp is null
            || signatures.Count == 0
            || !long.TryParse(timestamp, NumberStyles.None, CultureInfo.InvariantCulture, out var seconds)
            || seconds > DateTimeOffset.MaxValue.ToUnixTimeSeconds()
            || !WebhookClock.IsWithin(DateTimeOffset.FromUnixTimeSeconds(seconds), now, Tolerance))
        {
            return false;
        }

        // The timestamp is signed as the header wrote it, not as the number it parses to.
        var expected = HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret),
            Encoding.UTF8.GetBytes($"{timestamp}:{body}"));
        var valid = false;

        foreach (var signature in signatures)
        {
            // Every candidate is compared, whatever the earlier ones were; one that is not hexadecimal matches none.
            valid |= SignatureComparison.FixedTimeEqualsHex(expected, signature);
        }

        return valid;
    }
}
