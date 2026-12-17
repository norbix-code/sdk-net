using Norbix.Sdk.Tests.Helpers;
using Norbix.Sdk.Types.Hub;

using NUnit.Framework;

using VerifyNUnit;

namespace Norbix.Hub.Tests;

/// <summary>
/// GET /{version}/code/marketplace/listings/{ListingViewId}/tools pages a
/// listing's tools before any connection exists (gateway route 33). This case
/// pins the listing id in the path, the paging values (pageSize, startingAfter,
/// prefix) in the query, no body, and the page read back from the generated
/// response (Tools, Total, HasMore). Nothing leaves the process.
/// </summary>
[TestFixture]
public sealed class MarketplaceListingToolsTests
{
    private static NorbixTestFixture NewFixture() =>
        NorbixTestFixture.Create(o =>
        {
            o.AccountId = "test-account";
            o.BearerToken = "test-bearer";
        });

    [Test]
    public async Task Listing_tools_put_the_listing_id_in_the_path_and_the_paging_in_the_query()
    {
        using var fixture = NewFixture();
        fixture.RespondNext(new
        {
            tools = new[]
            {
                new
                {
                    key = "GMAIL_FETCH_EMAILS",
                    name = "Fetch emails",
                    description = "Read messages from the inbox",
                    readOnly = true,
                },
            },
            total = 3,
            hasMore = true,
        });

        var response = await fixture.Client.Code.GetMarketplaceListingToolsAsync(
            new GetMarketplaceListingTools
            {
                ListingViewId = "ml_composio_gmail",
                PageSize = 1,
                StartingAfter = "GMAIL_A",
                Prefix = "gmail_fetch",
            });

        await Verifier.Verify(
            new { Sent = fixture.LastRequest, response!.Tools, response.Total, response.HasMore },
            VerifyConfig.VerifySettings);
    }
}
