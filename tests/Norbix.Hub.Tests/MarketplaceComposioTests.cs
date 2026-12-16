using System.Text.Json;

using Norbix.Sdk.Tests.Helpers;
using Norbix.Sdk.Types.Hub;

using NUnit.Framework;

namespace Norbix.Hub.Tests;

/// <summary>
/// Composio listings and discovery (gateway campaign feat/composio,
/// Code.Marketplace.md §10.10 / §10.11, routes 31 and 32): where each
/// parameter lands and what comes back. Nothing leaves the process.
/// </summary>
[TestFixture]
public sealed class MarketplaceComposioTests
{
    private static NorbixTestFixture Fixture() => NorbixTestFixture.Create(o =>
    {
        o.AccountId = "test-account";
        o.BearerToken = "test-bearer";
    });

    [Test]
    public async Task Categories_is_a_GET_with_no_parameters_and_reads_the_counts()
    {
        using var fixture = Fixture();
        fixture.RespondNext(new
        {
            totalListings = 42,
            categories = new[] { new { key = "email", title = "Email", description = "Send and read e-mail", listings = 7, connected = 1 } },
        });

        var response = await fixture.Client.Code.GetMarketplaceCategoriesAsync(new GetMarketplaceCategories());

        var sent = fixture.LastRequest!;
        Assert.That(sent.Method, Is.EqualTo("GET"));
        Assert.That(sent.Path, Does.EndWith("/code/marketplace/categories"));
        Assert.That(sent.Query ?? string.Empty, Is.Empty);
        Assert.That(response!.TotalListings, Is.EqualTo(42));
        Assert.That(response.Categories, Has.Count.EqualTo(1));
        Assert.That(response.Categories[0].Key, Is.EqualTo("email"));
        Assert.That(response.Categories[0].Listings, Is.EqualTo(7));
    }

    [Test]
    public async Task Discover_sends_category_and_paging_in_the_query_and_reads_the_three_groups()
    {
        using var fixture = Fixture();
        fixture.RespondNext(new
        {
            ready = new[] { new { listingViewId = "ml_composio_gmail_v1" } },
            onConnection = Array.Empty<object>(),
            notConnected = Array.Empty<object>(),
            hasMore = true,
            startingAfter = "cursor-2",
        });

        var response = await fixture.Client.Code.DiscoverMarketplaceAsync(new DiscoverMarketplace
        {
            Category = "email",
            PageSize = 20,
            StartingAfter = "cursor-1",
        });

        var sent = fixture.LastRequest!;
        Assert.That(sent.Method, Is.EqualTo("GET"));
        Assert.That(sent.Path, Does.EndWith("/code/marketplace/discover"));
        Assert.That(sent.Query, Does.Contain("category=email"));
        Assert.That(sent.Query, Does.Contain("pageSize=20").IgnoreCase);
        Assert.That(sent.Query, Does.Contain("startingAfter=cursor-1").IgnoreCase);
        Assert.That(sent.Query, Does.Not.Contain("vendor="));
        Assert.That(response!.Ready, Has.Count.EqualTo(1));
        Assert.That(response.HasMore, Is.True);
        Assert.That(response.StartingAfter, Is.EqualTo("cursor-2"));
    }

    [Test]
    public async Task Browse_sends_the_sources_filter()
    {
        using var fixture = Fixture();
        fixture.RespondNext(new { });

        await fixture.Client.Code.GetMarketplaceListingsAsync(new GetMarketplaceListings
        {
            Sources = new HashSet<MarketplaceListingSource> { MarketplaceListingSource.Composio },
        });

        Assert.That(fixture.LastRequest!.Query, Does.Contain("Composio").IgnoreCase);
        Assert.That(fixture.LastRequest!.Query, Does.Contain("sources").IgnoreCase);
    }

    [Test]
    public async Task Catalog_sends_page_size_starting_after_and_prefix()
    {
        using var fixture = Fixture();
        fixture.RespondNext(new { });

        await fixture.Client.Code.GetMarketplaceFunctionCatalogAsync(new GetMarketplaceFunctionCatalog
        {
            IntegrationViewId = "int_6Qp1dW2kRm8NsT4vYc0Hb",
            PageSize = 25,
            StartingAfter = "GMAIL_CREATE_DRAFT",
            Prefix = "GMAIL_FETCH",
        });

        var sent = fixture.LastRequest!;
        Assert.That(sent.Path, Does.EndWith("/code/marketplace/integrations/int_6Qp1dW2kRm8NsT4vYc0Hb/catalog"));
        Assert.That(sent.Query, Does.Contain("pageSize=25").IgnoreCase);
        Assert.That(sent.Query, Does.Contain("startingAfter=GMAIL_CREATE_DRAFT").IgnoreCase);
        Assert.That(sent.Query, Does.Contain("prefix=GMAIL_FETCH").IgnoreCase);
    }

    [Test]
    public async Task Enable_sends_the_composio_key_and_integration_name_in_the_body()
    {
        using var fixture = Fixture();
        fixture.RespondNext(new { id = "int_1" });

        await fixture.Client.Code.SaveMarketplaceIntegrationAsync(new SaveMarketplaceIntegration
        {
            Integration = new MarketplaceIntegrationDto { ListingViewId = "ml_composio_gmail_v1" },
            ComposioApiKey = "test-composio-key-placeholder",
            ComposioIntegrationName = "Composio",
        });

        var body = JsonSerializer.SerializeToElement(fixture.LastRequest!.Body);
        Assert.That(body.GetProperty("composioApiKey").GetString(), Is.EqualTo("test-composio-key-placeholder"));
        Assert.That(body.GetProperty("composioIntegrationName").GetString(), Is.EqualTo("Composio"));
    }

    [Test]
    public async Task Code_integration_save_sends_provider_composio_and_the_api_key()
    {
        using var fixture = Fixture();
        fixture.RespondNext(new { id = "int_2" });

        await fixture.Client.Code.SaveCodeIntegrationAsync(new SaveCodeIntegration
        {
            Integration = new ComposioCodeIntegrationRequest
            {
                Provider = CodeProvider.Composio,
                IntegrationName = "Composio",
                IsEnabled = true,
                ApiKey = "test-composio-key-placeholder",
            },
        });

        var body = JsonSerializer.SerializeToElement(fixture.LastRequest!.Body);
        var integration = body.GetProperty("integration");
        Assert.That(integration.GetProperty("provider").GetString(), Is.EqualTo("composio").IgnoreCase);
        Assert.That(integration.GetProperty("apiKey").GetString(), Is.EqualTo("test-composio-key-placeholder"));
    }
}
