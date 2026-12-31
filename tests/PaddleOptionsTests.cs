using ArturRios.Billing.Paddle.Tests.Support;

namespace ArturRios.Billing.Paddle.Tests;

/// <summary>
///     UC-01: Paddle's settings, read under the app's prefix the way registration reads them, and the same checks on a
///     ready options object (FR-RG-01 – FR-RG-12).
/// </summary>
[Trait("Category", "Unit")]
public sealed class PaddleOptionsTests
{
    private static PaddleOptions Read(Dictionary<string, string?> settings,
        IReadOnlyCollection<string>? requiredPlanCodes = null) =>
        PaddleOptions.From(PaddleSettings.Reader(settings), PaddleSettings.Prefix, requiredPlanCodes);

    private static InvalidOperationException Fails(Dictionary<string, string?> settings,
        IReadOnlyCollection<string>? requiredPlanCodes = null) =>
        Assert.Throws<InvalidOperationException>(() => Read(settings, requiredPlanCodes));

    private static InvalidOperationException Fails(PaddleOptions options,
        IReadOnlyCollection<string>? requiredPlanCodes = null) =>
        Assert.Throws<InvalidOperationException>(() => options.Check(requiredPlanCodes));

    private static void ShowsNoValue(Exception failure)
    {
        foreach (var value in new[]
                 {
                     PaddleSettings.ApiKey, PaddleSettings.WebhookSecret, PaddleSettings.CheckoutUrl,
                     PaddleSettings.PriceIds
                 })
        {
            Assert.DoesNotContain(value, failure.Message);
        }
    }

    [Fact]
    public void GivenEverySetting_WhenRead_ThenTheyAreParsed()
    {
        // When
        var options = Read(PaddleSettings.Valid());

        // Then
        Assert.Equal(PaddleEnvironments.Sandbox, options.Environment);
        Assert.Equal(PaddleSettings.ApiKey, options.ApiKey);
        Assert.Equal(PaddleSettings.WebhookSecret, options.WebhookSecret);
        Assert.Equal(PaddleSettings.CheckoutUrl, options.CheckoutUrl);
        Assert.Equal(PaddleSettings.GrowthYearly, options.Prices.IdFor("growth", BillingCycles.Yearly));
        Assert.Equal(PaddleSettings.StarterMonthly, options.Prices.IdFor("starter", BillingCycles.Monthly));
        Assert.Equal(new PlanMapEntry("scale", BillingCycles.Monthly), options.Prices.Find(PaddleSettings.ScaleMonthly));
        Assert.Equal(new PlanMapEntry("starter", BillingCycles.Yearly),
            options.Prices.Find(PaddleSettings.StarterYearly));
        Assert.Null(options.Prices.Find("pri_fake_unknown"));
        Assert.Equal(PaddleSettings.LaunchDiscount, options.Coupons.IdFor("launch"));
    }

    [Fact]
    public void GivenAOneOffProductInThePriceMap_WhenRead_ThenItIsMappedWithNoCycle()
    {
        // When
        var options = Read(PaddleSettings.Valid());

        // Then (FR-RG-07)
        Assert.Equal(PaddleSettings.Ebook, options.Prices.IdFor("ebook", null));
        Assert.Equal(new PlanMapEntry("ebook", null), options.Prices.Find(PaddleSettings.Ebook));
    }

    [Fact]
    public void GivenCodesInAnotherCase_WhenRead_ThenTheyMatchInAnyCase()
    {
        // Given
        var settings = PaddleSettings.Valid();
        settings[PaddleSettings.PriceIdsName] = "Starter:pri_fake_a:pri_fake_b";
        settings[PaddleSettings.CouponIdsName] = "LAUNCH:dsc_fake_a";

        // When
        var options = Read(settings);

        // Then (FR-RG-07)
        Assert.Equal("pri_fake_a", options.Prices.IdFor("STARTER", BillingCycles.Monthly));
        Assert.Equal("dsc_fake_a", options.Coupons.IdFor("launch"));
    }

    [Fact]
    public void GivenNoCouponMap_WhenRead_ThenThereAreNoCoupons()
    {
        // Given
        var settings = PaddleSettings.Valid();
        settings.Remove(PaddleSettings.CouponIdsName);

        // When
        var options = Read(settings);

        // Then (FR-RG-11: the coupon map is optional)
        Assert.Null(options.Coupons.IdFor("launch"));
    }

    [Fact]
    public void GivenSomeSettingsMissing_WhenRead_ThenItThrowsNamingThem()
    {
        // Given (AF-01)
        var settings = PaddleSettings.Valid();
        settings.Remove(PaddleSettings.ApiKeyName);
        settings.Remove(PaddleSettings.CheckoutUrlName);

        // When
        var exception = Fails(settings);

        // Then
        Assert.Contains(PaddleSettings.ApiKeyName, exception.Message);
        Assert.Contains(PaddleSettings.CheckoutUrlName, exception.Message);
        Assert.DoesNotContain(PaddleSettings.WebhookSecretName, exception.Message);
        ShowsNoValue(exception);
    }

    [Fact]
    public void GivenEveryRequiredSettingMissingOrBlank_WhenRead_ThenItThrowsNamingEachAndNotTheOptionalOne()
    {
        // Given (AF-01, FR-RG-12)
        var settings = new Dictionary<string, string?>
        {
            [PaddleSettings.Environment] = "",
            [PaddleSettings.ApiKeyName] = "   ",
            [PaddleSettings.PriceIdsName] = null
        };

        // When
        var exception = Fails(settings);

        // Then
        foreach (var name in new[]
                 {
                     PaddleSettings.Environment, PaddleSettings.ApiKeyName, PaddleSettings.WebhookSecretName,
                     PaddleSettings.PriceIdsName, PaddleSettings.CheckoutUrlName
                 })
        {
            Assert.Contains(name, exception.Message);
        }

        Assert.DoesNotContain(PaddleSettings.CouponIdsName, exception.Message);
    }

    [Fact]
    public void GivenTheSettingsUnderAnotherPrefix_WhenRead_ThenItThrowsNamingThemUnderTheAppsPrefix()
    {
        // Given (FR-RG-01)
        var settings = PaddleSettings.Valid();

        // When
        var exception = Assert.Throws<InvalidOperationException>(() =>
            PaddleOptions.From(PaddleSettings.Reader(settings), "OTHER", null));

        // Then
        Assert.Contains("OTHER_PADDLE_API_KEY", exception.Message);
    }

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    public void GivenABlankPrefix_WhenRead_ThenItIsRefused(string prefix)
    {
        // Then
        Assert.Throws<ArgumentException>(() =>
            PaddleOptions.From(PaddleSettings.Reader(PaddleSettings.Valid()), prefix, null));
    }

    [Theory]
    [InlineData("sandbox", PaddleEnvironments.Sandbox)]
    [InlineData("SANDBOX", PaddleEnvironments.Sandbox)]
    [InlineData(" Sandbox ", PaddleEnvironments.Sandbox)]
    [InlineData("production", PaddleEnvironments.Production)]
    [InlineData("Production", PaddleEnvironments.Production)]
    public void GivenTheEnvironmentInAnyCase_WhenRead_ThenItIsAccepted(string value, PaddleEnvironments expected)
    {
        // Given (FR-RG-03)
        var settings = PaddleSettings.Valid();
        settings[PaddleSettings.Environment] = value;
        settings[PaddleSettings.ApiKeyName] = "apikey_fake_with_neither_prefix";

        // Then
        Assert.Equal(expected, Read(settings).Environment);
    }

    [Theory]
    [InlineData("staging")]
    [InlineData("live")]
    [InlineData("sandbox,production")]
    public void GivenAnUnknownEnvironment_WhenRead_ThenItThrows(string value)
    {
        // Given (AF-02)
        var settings = PaddleSettings.Valid();
        settings[PaddleSettings.Environment] = value;

        // When
        var exception = Fails(settings);

        // Then
        Assert.Contains(PaddleSettings.Environment, exception.Message);
        Assert.DoesNotContain(value, exception.Message);
    }

    [Fact]
    public void GivenALiveKeyInSandbox_WhenRead_ThenItThrows()
    {
        // Given (AF-03, FR-RG-05)
        var settings = PaddleSettings.Valid();
        settings[PaddleSettings.ApiKeyName] = "pdl_live_apikey_fake_for_the_tests";

        // When
        var exception = Fails(settings);

        // Then
        Assert.Contains(PaddleSettings.ApiKeyName, exception.Message);
        Assert.Contains(PaddleSettings.Environment, exception.Message);
        Assert.DoesNotContain("pdl_live_apikey_fake_for_the_tests", exception.Message);
    }

    [Fact]
    public void GivenASandboxKeyInProduction_WhenRead_ThenItThrows()
    {
        // Given (AF-03, FR-RG-04)
        var settings = PaddleSettings.Valid();
        settings[PaddleSettings.Environment] = "production";

        // When
        var exception = Fails(settings);

        // Then
        Assert.Contains(PaddleSettings.ApiKeyName, exception.Message);
        Assert.Contains(PaddleSettings.Environment, exception.Message);
        ShowsNoValue(exception);
    }

    [Fact]
    public void GivenALiveKeyInProduction_WhenRead_ThenItIsAccepted()
    {
        // Given
        var settings = PaddleSettings.Valid();
        settings[PaddleSettings.Environment] = "production";
        settings[PaddleSettings.ApiKeyName] = "pdl_live_apikey_fake_for_the_tests";

        // Then
        Assert.Equal(PaddleEnvironments.Production, Read(settings).Environment);
    }

    [Theory]
    [InlineData("http://checkout.example.com/checkout", true)]
    [InlineData("http://localhost:8081/checkout", false)]
    [InlineData("http://127.0.0.1:8081/checkout", false)]
    [InlineData("http://[::1]:8081/checkout", false)]
    [InlineData("https://checkout.example.com/checkout", false)]
    [InlineData("not a url", true)]
    [InlineData("/checkout", true)]
    [InlineData("ftp://checkout.example.com/checkout", true)]
    public void GivenAnHttpCheckoutUrlNotOnLocalhost_WhenRead_ThenItThrows(string url, bool throws)
    {
        // Given (AF-04, FR-RG-06)
        var settings = PaddleSettings.Valid();
        settings[PaddleSettings.CheckoutUrlName] = url;

        // Then
        if (throws)
        {
            var exception = Fails(settings);
            Assert.Contains(PaddleSettings.CheckoutUrlName, exception.Message);
            Assert.DoesNotContain(url, exception.Message);
        }
        else
        {
            Assert.Equal(url, Read(settings).CheckoutUrl);
        }
    }

    [Theory]
    [InlineData("starter")]
    [InlineData("starter:pri_fake_a:pri_fake_b:pri_fake_c")]
    [InlineData("starter::pri_fake_b")]
    [InlineData("starter:pri_fake_a:pri_fake_b,:pri_fake_c")]
    public void GivenAMalformedPriceMap_WhenRead_ThenItThrowsNamingTheSetting(string priceIds)
    {
        // Given (AF-05)
        var settings = PaddleSettings.Valid();
        settings[PaddleSettings.PriceIdsName] = priceIds;

        // When
        var exception = Fails(settings);

        // Then
        Assert.Contains(PaddleSettings.PriceIdsName, exception.Message);
    }

    [Theory]
    [InlineData("starter:pri_fake_a:pri_fake_b,STARTER:pri_fake_c:pri_fake_d")]
    [InlineData("starter:pri_fake_a:pri_fake_b,starter:pri_fake_c")]
    public void GivenARepeatedCodeInThePriceMap_WhenRead_ThenItThrowsNamingTheSetting(string priceIds)
    {
        // Given (AF-05, FR-RG-08)
        var settings = PaddleSettings.Valid();
        settings[PaddleSettings.PriceIdsName] = priceIds;

        // When
        var exception = Fails(settings);

        // Then
        Assert.Contains(PaddleSettings.PriceIdsName, exception.Message);
        Assert.Contains("starter", exception.Message);
    }

    [Theory]
    [InlineData("starter:pri_fake_same:pri_fake_same,growth:pri_fake_g1:pri_fake_g2", "pri_fake_same")]
    [InlineData("starter:pri_fake_s1:pri_fake_s2,growth:pri_fake_s1:pri_fake_g2", "pri_fake_s1")]
    [InlineData("starter:pri_fake_s1:pri_fake_s2,ebook:pri_fake_s2", "pri_fake_s2")]
    public void GivenARepeatedPriceId_WhenRead_ThenItThrows(string priceIds, string repeated)
    {
        // Given: one price id for two plans, cycles or products, so no event naming it could be told apart
        var settings = PaddleSettings.Valid();
        settings[PaddleSettings.PriceIdsName] = priceIds;

        // When
        var exception = Fails(settings);

        // Then: at start-up, naming the setting and the id (AF-05, FR-RG-09)
        Assert.Contains(PaddleSettings.PriceIdsName, exception.Message);
        Assert.Contains(repeated, exception.Message);
    }

    [Fact]
    public void GivenAPlanCodeMissingFromPriceIds_WhenRead_ThenItThrows()
    {
        // Given (AF-06, FR-RG-10)
        var settings = PaddleSettings.Valid();
        settings[PaddleSettings.PriceIdsName] = "starter:pri_fake_a:pri_fake_b";

        // When
        var exception = Fails(settings, ["starter", "growth", "scale"]);

        // Then
        Assert.Contains(PaddleSettings.PriceIdsName, exception.Message);
        Assert.Contains("'growth'", exception.Message);
        Assert.Contains("'scale'", exception.Message);
        Assert.DoesNotContain("'starter'", exception.Message);
    }

    [Fact]
    public void GivenARequiredPlanCodeMappedAsAOneOffProduct_WhenRead_ThenItThrows()
    {
        // Given: a plan needs its monthly and yearly prices (AF-06)
        var settings = PaddleSettings.Valid();

        // When
        var exception = Fails(settings, ["ebook"]);

        // Then
        Assert.Contains("'ebook'", exception.Message);
    }

    [Fact]
    public void GivenTheRequiredPlanCodesInAnotherCase_WhenRead_ThenTheMapCoversThem()
    {
        // When (FR-RG-07, FR-RG-10)
        var options = Read(PaddleSettings.Valid(), ["STARTER", "Growth", "scale", "starter"]);

        // Then
        Assert.Equal(PaddleSettings.ScaleYearly, options.Prices.IdFor("scale", BillingCycles.Yearly));
    }

    [Fact]
    public void GivenAPlanCodeBeyondTheRequiredOnes_WhenRead_ThenItIsKept()
    {
        // Given: the package knows no plan, so the map only has to cover the app's list (BR-06)
        var settings = PaddleSettings.Valid();
        settings[PaddleSettings.PriceIdsName] = PaddleSettings.PriceIds + ",platinum:pri_fake_p1:pri_fake_p2";

        // When
        var options = Read(settings, ["starter", "growth", "scale"]);

        // Then
        Assert.Equal("pri_fake_p2", options.Prices.IdFor("platinum", BillingCycles.Yearly));
    }

    [Theory]
    [InlineData("launch")]
    [InlineData("launch:dsc_fake_a:dsc_fake_b")]
    [InlineData("launch:")]
    [InlineData("launch:dsc_fake_a,LAUNCH:dsc_fake_b")]
    [InlineData("launch:dsc_fake_a,spring:dsc_fake_a")]
    public void GivenAMalformedOrRepeatingCouponMap_WhenRead_ThenItThrowsNamingTheSetting(string couponIds)
    {
        // Given (AF-07, FR-RG-11)
        var settings = PaddleSettings.Valid();
        settings[PaddleSettings.CouponIdsName] = couponIds;

        // When
        var exception = Fails(settings);

        // Then
        Assert.Contains(PaddleSettings.CouponIdsName, exception.Message);
    }

    [Fact]
    public void GivenValidOptions_WhenChecked_ThenTheyPass()
    {
        // Given (AF-08)
        var options = PaddleSettings.Options();

        // When
        options.Check(["starter", "growth", "scale"]);

        // Then
        Assert.Null(options.Coupons.IdFor("launch"));
    }

    [Fact]
    public void GivenABlankKeySecretAndAddress_WhenChecked_ThenItThrowsNamingEachOption()
    {
        // Given (AF-08, FR-RG-02, FR-RG-12)
        var options = PaddleSettings.Options(apiKey: " ", webhookSecret: "", checkoutUrl: "  ");

        // When
        var exception = Fails(options);

        // Then
        Assert.Contains(nameof(PaddleOptions.ApiKey), exception.Message);
        Assert.Contains(nameof(PaddleOptions.WebhookSecret), exception.Message);
        Assert.Contains(nameof(PaddleOptions.CheckoutUrl), exception.Message);
        Assert.DoesNotContain(nameof(PaddleOptions.Prices), exception.Message);
    }

    [Fact]
    public void GivenAnEnvironmentThatIsNeither_WhenChecked_ThenItThrowsNamingTheOption()
    {
        // Given (AF-08, FR-RG-03)
        var options = PaddleSettings.Options(environment: (PaddleEnvironments)7);

        // When
        var exception = Fails(options);

        // Then
        Assert.Contains(nameof(PaddleOptions.Environment), exception.Message);
    }

    [Theory]
    [InlineData(PaddleEnvironments.Sandbox, "pdl_live_apikey_fake_for_the_tests")]
    [InlineData(PaddleEnvironments.Production, "pdl_sdbx_apikey_fake_for_the_tests")]
    public void GivenAKeyOfTheOtherEnvironment_WhenChecked_ThenItThrowsNamingBothOptionsAndNoValue(
        PaddleEnvironments environment, string apiKey)
    {
        // Given (AF-08, FR-RG-04, FR-RG-05)
        var options = PaddleSettings.Options(environment, apiKey);

        // When
        var exception = Fails(options);

        // Then
        Assert.Contains(nameof(PaddleOptions.ApiKey), exception.Message);
        Assert.Contains(nameof(PaddleOptions.Environment), exception.Message);
        Assert.DoesNotContain(apiKey, exception.Message);
    }

    [Theory]
    [InlineData("http://checkout.example.com/checkout")]
    [InlineData("checkout.example.com/checkout")]
    public void GivenACheckoutAddressThatIsNotHttps_WhenChecked_ThenItThrowsNamingTheOptionAndNoValue(string url)
    {
        // Given (AF-08, FR-RG-06)
        var options = PaddleSettings.Options(checkoutUrl: url);

        // When
        var exception = Fails(options);

        // Then
        Assert.Contains(nameof(PaddleOptions.CheckoutUrl), exception.Message);
        Assert.DoesNotContain(url, exception.Message);
    }

    [Fact]
    public void GivenNoPriceMapAndNoCouponMap_WhenChecked_ThenItThrowsNamingBothOptions()
    {
        // Given (AF-08, FR-RG-12)
        var options = new PaddleOptions
        {
            Environment = PaddleEnvironments.Sandbox,
            ApiKey = PaddleSettings.ApiKey,
            WebhookSecret = PaddleSettings.WebhookSecret,
            CheckoutUrl = PaddleSettings.CheckoutUrl,
            Prices = null!,
            Coupons = null!
        };

        // When
        var exception = Fails(options, ["starter"]);

        // Then
        Assert.Contains(nameof(PaddleOptions.Prices), exception.Message);
        Assert.Contains(nameof(PaddleOptions.Coupons), exception.Message);
        ShowsNoValue(exception);
    }

    [Fact]
    public void GivenRequiredPlanCodesTheOptionsLack_WhenChecked_ThenItThrowsNamingTheMissingCodes()
    {
        // Given (AF-08, FR-RG-10)
        var options = PaddleSettings.Options(priceIds: "starter:pri_fake_a:pri_fake_b");

        // When
        var exception = Fails(options, ["starter", "team"]);

        // Then
        Assert.Contains(nameof(PaddleOptions.Prices), exception.Message);
        Assert.Contains("'team'", exception.Message);
        Assert.DoesNotContain("'starter'", exception.Message);
    }

    [Fact]
    public void GivenOptions_WhenWrittenAsText_ThenNeitherTheKeyNorTheSecretIsShown()
    {
        // Given (NFR-02)
        var options = PaddleSettings.Options();

        // When
        var text = options.ToString();

        // Then
        Assert.DoesNotContain(PaddleSettings.ApiKey, text);
        Assert.DoesNotContain(PaddleSettings.WebhookSecret, text);
    }
}
