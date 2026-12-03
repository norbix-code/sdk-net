using Norbix.Sdk;
using Norbix.Sdk.Tests.Helpers;
using Norbix.Sdk.Types.Hub;
using NUnit.Framework;
using VerifyNUnit;

namespace Norbix.Hub.Tests;

/// <summary>
/// The signed-in person's own e-mail preferences and the account's costs for
/// the current month. The gateway reads the account from the session, so the
/// client needs only a token. Nothing leaves the process.
/// </summary>
[TestFixture]
public sealed class AccountEmailPreferencesAndCostsTests
{
    private static NorbixTestFixture TokenOnlyClient() =>
        NorbixTestFixture.Create(o => o.BearerToken = "test-bearer");

    private static readonly string[] AlwaysSent = ["security"];

    [Test]
    public async Task Get_email_preferences_sends_a_get_and_reads_the_choices()
    {
        using var fixture = TokenOnlyClient();
        fixture.RespondNext(
            new
            {
                item = new
                {
                    gettingStartedTips = true,
                    newsAndOffers = false,
                    alwaysSent = AlwaysSent,
                },
            }
        );

        var response = await fixture.Client.Account.GetMyEmailPreferencesAsync(
            new GetMyEmailPreferences()
        );

        var settings = VerifyConfig.VerifySettings;
        settings.UseFileName("AccountEmailPreferencesAndCostsTests.GetEmailPreferences");
        await Verifier.Verify(new { Sent = fixture.LastRequest, response!.Item }, settings);
    }

    /// <summary>A field left out keeps its value, so it is not in the body.</summary>
    [Test]
    public async Task Update_email_preferences_puts_only_the_fields_that_are_set()
    {
        using var fixture = TokenOnlyClient();
        fixture.RespondNext(
            new
            {
                item = new
                {
                    gettingStartedTips = true,
                    newsAndOffers = false,
                    alwaysSent = AlwaysSent,
                },
            }
        );

        var response = await fixture.Client.Account.UpdateMyEmailPreferencesAsync(
            new UpdateMyEmailPreferencesRequest { NewsAndOffers = false }
        );

        var settings = VerifyConfig.VerifySettings;
        settings.UseFileName("AccountEmailPreferencesAndCostsTests.UpdateEmailPreferences");
        await Verifier.Verify(
            new { Sent = fixture.LastRequest, response!.Item!.NewsAndOffers },
            settings
        );
    }

    [Test]
    public async Task Current_month_costs_send_a_get_and_read_plan_clusters_and_databases()
    {
        using var fixture = TokenOnlyClient();
        fixture.RespondNext(
            new
            {
                item = new
                {
                    period = "2026-12",
                    plan = new
                    {
                        bundle = "Growth",
                        isTrial = false,
                        enabledProjects = 3,
                        projectCap = 10,
                        regions = new[] { new { code = "us-east-1", name = "Virginia" } },
                    },
                    extraUsage = new
                    {
                        totalCents = 1250L,
                        lines = new[] { new { name = "Storage", cents = 1250L } },
                    },
                    clusters = new[]
                    {
                        new
                        {
                            id = "cl-1",
                            displayName = "Main",
                            region = new { code = "us-east-1", name = "Virginia" },
                            tierCode = "M10",
                            databaseCount = 1,
                            databases = new[]
                            {
                                new
                                {
                                    projectId = "pr-1",
                                    projectName = "Shop",
                                    env = "PROD",
                                    integrationName = "Primary",
                                },
                            },
                        },
                    },
                    addOns = new[] { new { code = "extra-region", name = "Extra region", quantity = 1 } },
                    otherRegions = Array.Empty<object>(),
                },
            }
        );

        var response = await fixture.Client.Account.GetAccountCurrentMonthCostsAsync(
            new GetAccountCurrentMonthCosts()
        );

        var settings = VerifyConfig.VerifySettings;
        settings.UseFileName("AccountEmailPreferencesAndCostsTests.CurrentMonthCosts");
        await Verifier.Verify(
            new
            {
                Sent = fixture.LastRequest,
                response!.Item!.Period,
                response.Item.Plan.Bundle,
                response.Item.ExtraUsage!.TotalCents,
                Database = response.Item.Clusters[0].Databases[0].ProjectName,
                AddOn = response.Item.AddOns[0].Code,
            },
            settings
        );
    }
}
