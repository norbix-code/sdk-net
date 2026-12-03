using System.Text.Json;

using Norbix.Sdk.Tests.Helpers;
using Norbix.Sdk.Types.Hub;

using NUnit.Framework;

namespace Norbix.Hub.Tests;

/// <summary>
/// Social sign-in settings without OAuth modes (gateway
/// docs/tasks/social-portal-native.md): the app return addresses a sign-in may
/// come back to, and the Google native client ids of the project's phone apps.
/// Where each field lands on the wire. Nothing leaves the process.
/// </summary>
[TestFixture]
public sealed class MembershipSocialSettingsTests
{
    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);
    private static readonly string[] Flows = ["email"];
    private static readonly string[] AppLink = ["myapp://auth/callback"];
    private static readonly string[] Ios = ["ios"];

    private static NorbixTestFixture Fixture() => NorbixTestFixture.Create(o =>
    {
        o.AccountId = "test-account";
        o.BearerToken = "test-bearer";
    });

    [Test]
    public async Task UpdateAppReturnUrls_puts_the_full_list()
    {
        using var fixture = Fixture();
        fixture.RespondNext(new { });

        await fixture.Client.Membership.UpdateAppReturnUrlsAsync(new UpdateAppReturnUrls
        {
            Urls = ["myapp://auth/callback", "https://app.example.com/auth/done"],
        });

        var sent = fixture.LastRequest!;
        Assert.That(sent.Method, Is.EqualTo("PUT"));
        Assert.That(sent.Path, Does.EndWith("/membership/authentication/app-return-urls"));
        Assert.That(sent.Headers["norbix-project-id"], Is.EqualTo("test-project"));
        var urls = JsonSerializer.SerializeToElement(sent.Body).GetProperty("urls");
        Assert.That(urls.GetArrayLength(), Is.EqualTo(2));
        Assert.That(urls[0].GetString(), Is.EqualTo("myapp://auth/callback"));
    }

    [Test]
    public async Task UpdateAppReturnUrls_sends_an_empty_list_to_clear_them()
    {
        using var fixture = Fixture();
        fixture.RespondNext(new { });

        await fixture.Client.Membership.UpdateAppReturnUrlsAsync(new UpdateAppReturnUrls());

        var urls = JsonSerializer.SerializeToElement(fixture.LastRequest!.Body).GetProperty("urls");
        Assert.That(urls.GetArrayLength(), Is.EqualTo(0));
    }

    [Test]
    public async Task GetAuthenticationSettings_reads_the_app_return_addresses()
    {
        using var fixture = Fixture();
        fixture.RespondNext(new { result = new { flows = Flows, appReturnUrls = AppLink } });

        var answer = await fixture.Client.Membership.GetAuthenticationSettingsAsync(new GetAuthenticationSettings());

        Assert.That(answer!.Result!.AppReturnUrls, Is.EqualTo(AppLink));
    }

    [Test]
    public void Google_integration_carries_native_client_ids_and_no_OAuth_modes()
    {
        var request = new GoogleMembershipIntegrationRequest
        {
            ClientId = "web.apps.googleusercontent.com",
            ClientSecret = "secret",
            NativeClientIds = ["ios.apps.googleusercontent.com", "android.apps.googleusercontent.com"],
        };
        var json = JsonSerializer.SerializeToElement(request, Web);

        Assert.That(json.GetProperty("nativeClientIds").GetArrayLength(), Is.EqualTo(2));
        Assert.That(json.TryGetProperty("oAuthModes", out _), Is.False);

        var read = JsonSerializer.Deserialize<GoogleMembershipIntegrationDto>(
            """{"clientId":"web","nativeClientIds":["ios"]}""", Web);
        Assert.That(read!.NativeClientIds, Is.EqualTo(Ios));
    }
}
