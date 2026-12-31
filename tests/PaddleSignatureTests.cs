using ArturRios.Billing.Paddle.Tests.Support;

namespace ArturRios.Billing.Paddle.Tests;

/// <summary>
///     UC-11, the check of <c>Paddle-Signature</c>: a forged or replayed webhook is refused, whatever the header holds,
///     and nothing throws (FR-WH-01 – FR-WH-05, BR-10, BR-25). The header is signed here the way Paddle signs it, by
///     <see cref="PaddleEvents" />, and time is the <c>now</c> each test passes.
/// </summary>
[Trait("Category", "Unit")]
public sealed class PaddleSignatureTests
{
    private const string Body = "{\"event_id\":\"evt_fake_0001\"}";
    private const string Secret = PaddleSettings.WebhookSecret;
    private const string AnotherSecret = "pdl_ntfset_fake_rotated_out";

    private static readonly DateTimeOffset s_now = new(2026, 12, 5, 12, 0, 0, TimeSpan.Zero);

    private static string Timestamp => s_now.ToUnixTimeSeconds().ToString();

    private static bool IsValid(string? header, string body = Body, string secret = Secret) =>
        PaddleSignature.IsValid(header, body, secret, s_now);

    [Fact]
    public void GivenAValidSignature_WhenChecked_ThenValid()
    {
        // Given
        var header = PaddleEvents.Sign(Body, Secret, s_now);

        // Then
        Assert.True(IsValid(header));
    }

    [Fact]
    public void GivenATamperedBody_WhenChecked_ThenInvalid()
    {
        // Given
        var header = PaddleEvents.Sign(Body, Secret, s_now);

        // Then
        Assert.False(IsValid(header, Body + " "));
    }

    [Fact]
    public void GivenAWrongSecret_WhenChecked_ThenInvalid()
    {
        // Given
        var header = PaddleEvents.Sign(Body, AnotherSecret, s_now);

        // Then
        Assert.False(IsValid(header));
    }

    [Theory]
    [InlineData("")]
    [InlineData(null)]
    public void GivenAnEmptySecret_WhenChecked_ThenInvalid(string? secret)
    {
        // Given: a header signed with the empty secret a forger would hope the app was left with (FR-WH-05)
        var header = $"ts={Timestamp};h1={PaddleEvents.Hash(Timestamp, Body, "")}";

        // Then
        Assert.False(IsValid(header, secret: secret!));
    }

    [Theory]
    [InlineData(-300)]
    [InlineData(300)]
    public void GivenATimestampExactlyFiveMinutesFromNow_WhenChecked_ThenValid(int seconds)
    {
        // Given: the bound itself is within (FR-WH-04)
        var header = PaddleEvents.Sign(Body, Secret, s_now.AddSeconds(seconds));

        // Then
        Assert.True(IsValid(header));
    }

    [Theory]
    [InlineData(-301)]
    [InlineData(301)]
    [InlineData(-360)]
    [InlineData(360)]
    public void GivenATimestampMoreThanFiveMinutesFromNow_WhenChecked_ThenInvalid(int seconds)
    {
        // Given: a second beyond the tolerance, and Heimdall's six minutes, either way (AF-02)
        var header = PaddleEvents.Sign(Body, Secret, s_now.AddSeconds(seconds));

        // Then
        Assert.False(IsValid(header));
    }

    [Fact]
    public void GivenATimestampFourMinutesOffEitherWay_WhenChecked_ThenValid()
    {
        Assert.True(IsValid(PaddleEvents.Sign(Body, Secret, s_now.AddMinutes(-4))));
        Assert.True(IsValid(PaddleEvents.Sign(Body, Secret, s_now.AddMinutes(4))));
    }

    [Fact]
    public void GivenNowWithAFractionOfASecond_WhenTheTimestampIsFiveMinutesAndThatFractionOld_ThenInvalid()
    {
        // Given: the tolerance is held against the now the caller passes, to the tick
        var header = PaddleEvents.Sign(Body, Secret, s_now.AddMinutes(-5));

        // Then
        Assert.False(PaddleSignature.IsValid(header, Body, Secret, s_now.AddMilliseconds(1)));
        Assert.True(PaddleSignature.IsValid(header, Body, Secret, s_now));
    }

    [Fact]
    public void GivenANowFarFromTheSystemClock_WhenTheSignatureIsOfThatTime_ThenValid()
    {
        // Given: years before any machine's clock, and years after
        foreach (var far in new[]
                 {
                     DateTimeOffset.FromUnixTimeSeconds(1_000_000_000),
                     DateTimeOffset.FromUnixTimeSeconds(4_000_000_000)
                 })
        {
            var header = PaddleEvents.Sign(Body, Secret, far);

            // Then: the time checked is the caller's, never the system's
            Assert.True(PaddleSignature.IsValid(header, Body, Secret, far));
            Assert.False(PaddleSignature.IsValid(header, Body, Secret, s_now));
        }
    }

    [Fact]
    public void GivenTwoH1sOneValid_WhenChecked_ThenValidWhicheverComesFirst()
    {
        // Given: Paddle sends more than one h1 while a secret is rotated out
        var valid = PaddleEvents.Hash(Timestamp, Body, Secret);
        var stale = PaddleEvents.Hash(Timestamp, Body, AnotherSecret);

        // Then
        Assert.True(IsValid($"ts={Timestamp};h1={valid};h1={stale}"));
        Assert.True(IsValid($"ts={Timestamp};h1={stale};h1={valid}"));
        Assert.True(IsValid($"ts={Timestamp};h1=zz;h1={valid}"));
        Assert.False(IsValid($"ts={Timestamp};h1={stale};h1={stale}"));
    }

    [Fact]
    public void GivenAnH1InUpperCaseHex_WhenChecked_ThenValid()
    {
        // Given: the same bytes, written in the other case
        var header = $"ts={Timestamp};h1={PaddleEvents.Hash(Timestamp, Body, Secret).ToUpperInvariant()}";

        // Then
        Assert.True(IsValid(header));
    }

    [Fact]
    public void GivenSpacesAroundTheParts_WhenChecked_ThenValid()
    {
        // Given
        var header = $" ts={Timestamp} ; h1={PaddleEvents.Hash(Timestamp, Body, Secret)} ;";

        // Then
        Assert.True(IsValid(header));
    }

    [Fact]
    public void GivenTheTimestampAfterTheSignature_WhenChecked_ThenValid()
    {
        // Given: the parts in the other order
        var header = $"h1={PaddleEvents.Hash(Timestamp, Body, Secret)};ts={Timestamp}";

        // Then
        Assert.True(IsValid(header));
    }

    [Fact]
    public void GivenPartsOfOtherKeys_WhenChecked_ThenTheyAreIgnored()
    {
        // Given: a scheme Paddle may add beside h1 is not one the package compares
        var signed = PaddleEvents.Hash(Timestamp, Body, Secret);

        // Then
        Assert.True(IsValid($"ts={Timestamp};h2=00ff;h1={signed};v=1"));
        Assert.False(IsValid($"ts={Timestamp};h2={signed}"));
        Assert.False(IsValid($"ts={Timestamp};H1={signed}"));
        Assert.False(IsValid($"TS={Timestamp};h1={signed}"));
    }

    [Fact]
    public void GivenTwoTimestamps_WhenChecked_ThenTheFirstIsTheOneSigned()
    {
        // Given
        var signed = PaddleEvents.Hash(Timestamp, Body, Secret);

        // Then
        Assert.True(IsValid($"ts={Timestamp};ts=1;h1={signed}"));
        Assert.False(IsValid($"ts=1;ts={Timestamp};h1={signed}"));
    }

    [Fact]
    public void GivenAnH1OfAnotherTimestampWithinTheTolerance_WhenChecked_ThenInvalid()
    {
        // Given: a captured signature replayed under a fresher timestamp
        var earlier = s_now.AddMinutes(-2).ToUnixTimeSeconds().ToString();
        var header = $"ts={Timestamp};h1={PaddleEvents.Hash(earlier, Body, Secret)}";

        // Then
        Assert.False(IsValid(header));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("ts=1796472000")]
    [InlineData("h1=abcd")]
    [InlineData("ts=notanumber;h1=abcd")]
    [InlineData("ts=1796472000;h1=abc")]
    [InlineData("ts=1796472000;h1=zz")]
    [InlineData("ts=1796472000;h1=")]
    [InlineData("ts=;h1=abcd")]
    [InlineData("ts=-1796472000;h1=abcd")]
    [InlineData("ts=+1796472000;h1=abcd")]
    [InlineData("ts= 1796472000;h1=abcd")]
    [InlineData("ts=1796472000.5;h1=abcd")]
    [InlineData("ts=253402300800;h1=abcd")]
    [InlineData("ts=9223372036854775807;h1=abcd")]
    [InlineData("ts=99999999999999999999999999;h1=abcd")]
    [InlineData("=1796472000;=abcd")]
    [InlineData("garbage")]
    [InlineData(";;;")]
    [InlineData("kit-not-a-signature")]
    public void GivenNoHeaderOrOneThatCannotBeRead_WhenChecked_ThenInvalidAndNothingThrows(string? header)
    {
        Assert.False(IsValid(header));
    }

    [Fact]
    public void GivenATimestampThatIsNoNumberSignedAsWritten_WhenChecked_ThenInvalid()
    {
        // Given: the signature matches the header as written, whose timestamp is no number
        var header = $"ts=soon;h1={PaddleEvents.Hash("soon", Body, Secret)}";

        // Then
        Assert.False(IsValid(header));
    }

    [Theory]
    [InlineData("Paddle-Signature")]
    [InlineData("paddle-signature")]
    [InlineData("PADDLE-SIGNATURE")]
    [InlineData("pAdDlE-sIgNaTuRe")]
    public void GivenTheHeaderUnderANameInAnyCase_WhenLookedFor_ThenItIsFound(string name)
    {
        // Given: a dictionary that matches names exactly, as a host may pass them (FR-WH-01)
        var headers = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["Content-Type"] = "application/json",
            [name] = "ts=1;h1=ab"
        };

        // Then
        Assert.Equal("ts=1;h1=ab", PaddleSignature.HeaderIn(headers));
    }

    [Fact]
    public void GivenNoSignatureHeader_WhenLookedFor_ThenThereIsNone()
    {
        Assert.Null(PaddleSignature.HeaderIn(new Dictionary<string, string> { ["Content-Type"] = "application/json" }));
        Assert.Null(PaddleSignature.HeaderIn(new Dictionary<string, string>()));
        Assert.Null(PaddleSignature.HeaderIn(null));
    }

    [Fact]
    public void GivenTheToleranceTheDocumentsState_WhenRead_ThenItIsFiveMinutes()
    {
        // BR-25: Heimdall's five minutes, kept
        Assert.Equal(TimeSpan.FromMinutes(5), PaddleSignature.Tolerance);
        Assert.Equal("Paddle-Signature", PaddleSignature.HeaderName);
    }
}
