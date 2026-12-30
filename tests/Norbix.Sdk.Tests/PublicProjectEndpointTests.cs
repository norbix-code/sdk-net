using Norbix.Sdk.Tests.Helpers;
using Norbix.Sdk.Types.Api;
using NUnit.Framework;
using VerifyNUnit;

namespace Norbix.Sdk.Tests;

/// <summary>
/// The public project pages — <c>GET /{version}/public/projects/{ProjectId}/config</c>
/// and <c>/brand/{Kind}</c>. The gateway does not authenticate
/// them: an Admin Portal or a sign-in page reads them before anyone signs in.
/// <para>
/// So a client with no API key and no token can call both, and a client
/// that holds a key does not send it. Each snapshot holds the verb, the exact
/// path, the query and the headers sent.
/// </para>
/// </summary>
[TestFixture]
public sealed class PublicProjectEndpointTests
{
    private static readonly byte[] Png = [0x89, (byte)'P', (byte)'N', (byte)'G'];

    [Test]
    public async Task Config_and_brand_go_out_from_a_client_with_no_credentials()
    {
        using var fixture = NorbixTestFixture.Create(o => o.ApiKey = null);
        fixture.Respond("/config", new { displayName = "Shop" });
        fixture.RespondBytes("/brand/logo", Png, "image/png");

        var config = await fixture.Client.Public.GetPublicProjectConfigAsync(new GetPublicProjectConfig { ProjectId = "pr_1" });
        var logo = await fixture.Client.Public.GetPublicProjectBrandAssetAsync(new GetPublicProjectBrandAsset { ProjectId = "pr_1", Kind = "logo" });

        await Verifier.Verify(
            new
            {
                Sent = fixture.RecordedRequests,
                config!.DisplayName,
                LogoBytes = logo?.Length,
            },
            VerifyConfig.VerifySettings);
    }

    [Test]
    public async Task A_client_with_an_api_key_does_not_send_it_to_the_public_pages()
    {
        using var fixture = NorbixTestFixture.Create();
        fixture.Respond("/config", new { displayName = "Shop" });

        await fixture.Client.Public.GetPublicProjectConfigAsync(new GetPublicProjectConfig { ProjectId = "pr_1" });

        await Verifier.Verify(fixture.RecordedRequests, VerifyConfig.VerifySettings);
    }
}
