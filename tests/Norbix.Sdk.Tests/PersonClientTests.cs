using Norbix.Sdk.Tests.Helpers;
using Norbix.Sdk.Types.Api;
using NUnit.Framework;

namespace Norbix.Sdk.Tests;

/// <summary>
/// A client that acts for a person must never fall back to the server's API
/// key. A server app has <c>NORBIX_API_KEY</c> in its environment; when the
/// person's token is taken off the client (<c>client.Options.BearerToken</c>
/// set to null or ""), the next call has to fail as not signed in, not run
/// with the key and read everybody's records. Every case talks to an
/// in-memory handler; nothing leaves the process.
/// </summary>
[TestFixture]
[NonParallelizable]
public sealed class PersonClientTests
{
    private static readonly string[] EnvironmentVariables =
    [
        "NORBIX_API_KEY",
        "NORBIX_BEARER_TOKEN",
        "NORBIX_PROJECT_ID",
        "NORBIX_ACCOUNT_ID",
        "NORBIX_ENV",
        "NORBIX_REGION",
        "NORBIX_LANGUAGE",
        "NORBIX_API_URL",
        "NORBIX_HUB_URL",
    ];

    private readonly Dictionary<string, string?> _savedVariables = new();

    [SetUp]
    public void ClearEnvironmentVariables()
    {
        foreach (var name in EnvironmentVariables)
        {
            _savedVariables[name] = Environment.GetEnvironmentVariable(name);
            Environment.SetEnvironmentVariable(name, null);
        }
    }

    [TearDown]
    public void RestoreEnvironmentVariables()
    {
        foreach (var (name, value) in _savedVariables)
        {
            Environment.SetEnvironmentVariable(name, value);
        }
    }

    private static NorbixTestFixture Fixture(string? apiKey, string? bearerToken) =>
        NorbixTestFixture.Create(o =>
        {
            o.ApiKey = apiKey;
            o.BearerToken = bearerToken;
            o.ProjectId = "proj_1";
            o.ApiBaseUrl = "https://api.example.test";
            o.HubBaseUrl = "https://hub.example.test";
        });

    private static string? SentAuthorization(NorbixTestFixture fixture) =>
        fixture.LastRequest!.Headers.TryGetValue("Authorization", out var value) ? value : null;

    /// <summary>
    /// A call that needs a sign-in fails with NORBIX_NOT_AUTHENTICATED and
    /// sends nothing; an open route still goes out, with no credentials.
    /// </summary>
    private static async Task AssertNotSignedIn(NorbixTestFixture fixture, NorbixApiClient client)
    {
        var before = fixture.RecordedRequests.Count;

        var ex = Assert.ThrowsAsync<NorbixException>(() =>
            client.Database.CountAsync(new CountRequest { CollectionName = "orders" }));
        Assert.That(ex!.Code, Is.EqualTo(NorbixErrorCodes.NotAuthenticated));
        Assert.That(
            fixture.RecordedRequests,
            Has.Count.EqualTo(before),
            "a call that needs a sign-in left the client");

        await client.Echo.EchoAsync(new Echo());
        Assert.That(fixture.RecordedRequests, Has.Count.EqualTo(before + 1));
        Assert.That(SentAuthorization(fixture), Is.Null, "an open call carried credentials");

        Assert.That(client.IsAuthenticated, Is.False, "IsAuthenticated is true for a signed-out person");
    }

    [Test]
    public async Task A_signed_out_person_does_not_use_the_server_key_from_the_environment()
    {
        Environment.SetEnvironmentVariable("NORBIX_API_KEY", "sk_server");
        using var fixture = Fixture(apiKey: null, bearerToken: "jwt_ada");

        await fixture.Client.Echo.EchoAsync(new Echo());
        Assert.That(SentAuthorization(fixture), Is.EqualTo("Bearer jwt_ada"));

        fixture.Client.Options.BearerToken = null;

        await AssertNotSignedIn(fixture, fixture.Client);
    }

    [Test]
    public async Task A_signed_out_person_does_not_use_the_key_given_in_options()
    {
        using var fixture = Fixture(apiKey: "sk_server", bearerToken: "jwt_ada");

        fixture.Client.Options.BearerToken = "";
        await AssertNotSignedIn(fixture, fixture.Client);

        fixture.Client.Options.BearerToken = "jwt_grace";
        await fixture.Client.Echo.EchoAsync(new Echo());
        Assert.That(SentAuthorization(fixture), Is.EqualTo("Bearer jwt_grace"));
        Assert.That(fixture.Client.IsAuthenticated, Is.True);

        fixture.Client.Options.BearerToken = null;
        await AssertNotSignedIn(fixture, fixture.Client);
    }

    [Test]
    public void A_signed_out_person_cannot_open_the_chat_stream_with_the_server_key()
    {
        using var fixture = Fixture(apiKey: "sk_server", bearerToken: "jwt_ada");
        fixture.Client.Options.BearerToken = null;

        var ex = Assert.ThrowsAsync<NorbixException>(async () =>
        {
            await foreach (var _ in fixture.Client.AiChatAsync("usr_1", new AiChatStreamOptions { Reconnect = false }))
            {
            }
        });

        Assert.That(ex!.Code, Is.EqualTo(NorbixErrorCodes.NotAuthenticated));
        Assert.That(fixture.RecordedRequests, Is.Empty);
    }

    [Test]
    public async Task Setting_an_api_key_after_the_sign_out_uses_that_key()
    {
        Environment.SetEnvironmentVariable("NORBIX_API_KEY", "sk_env");
        using var fixture = Fixture(apiKey: null, bearerToken: "jwt_ada");

        fixture.Client.Options.BearerToken = null;
        fixture.Client.Options.ApiKey = "sk_chosen";

        await fixture.Client.Database.CountAsync(new CountRequest { CollectionName = "orders" });
        Assert.That(SentAuthorization(fixture), Is.EqualTo("Bearer sk_chosen"));
        Assert.That(fixture.Client.IsAuthenticated, Is.True);
    }

    [Test]
    public async Task WithApiKey_on_a_signed_out_client_uses_that_key()
    {
        using var fixture = Fixture(apiKey: "sk_server", bearerToken: "jwt_ada");
        fixture.Client.Options.BearerToken = null;

        using var service = fixture.Client.WithApiKey("sk_chosen");

        await service.Database.CountAsync(new CountRequest { CollectionName = "orders" });
        Assert.That(SentAuthorization(fixture), Is.EqualTo("Bearer sk_chosen"));
    }

    [Test]
    public async Task A_key_client_that_never_held_a_token_still_uses_its_key()
    {
        Environment.SetEnvironmentVariable("NORBIX_API_KEY", "sk_server");
        using var fixture = Fixture(apiKey: null, bearerToken: null);

        fixture.Client.Options.BearerToken = null; // nobody was signed in: nothing changes
        fixture.Client.Options.BearerToken = "";

        await fixture.Client.Database.CountAsync(new CountRequest { CollectionName = "orders" });
        Assert.That(SentAuthorization(fixture), Is.EqualTo("Bearer sk_server"));
        Assert.That(fixture.Client.IsAuthenticated, Is.True);
    }

    [Test]
    public async Task Options_that_are_not_a_clients_own_are_not_changed()
    {
        // The app's own options object: taking the token off it before a
        // client is built is the "built without a token" case, a key client.
        var options = new NorbixClientOptions
        {
            ApiKey = "sk_server",
            BearerToken = "jwt_ada",
            ProjectId = "proj_1",
            ApiBaseUrl = "https://api.example.test",
            HubBaseUrl = "https://hub.example.test",
        };
        options.BearerToken = null;

        var handler = new MockHttpHandler().RespondNoContentDefault();
        using var client = new NorbixApiClient(options, handler);
        await client.Database.CountAsync(new CountRequest { CollectionName = "orders" });

        Assert.That(handler.Requests[^1].Headers["Authorization"], Is.EqualTo("Bearer sk_server"));
    }

    [Test]
    public async Task Clients_made_from_a_signed_out_client_stay_signed_out()
    {
        using var fixture = Fixture(apiKey: "sk_server", bearerToken: "jwt_ada");
        fixture.Client.Options.BearerToken = null;

        // The environment must not sign the person back in either.
        Environment.SetEnvironmentVariable("NORBIX_API_KEY", "sk_env");
        Environment.SetEnvironmentVariable("NORBIX_BEARER_TOKEN", "jwt_from_env");

        using var otherEnv = fixture.Client.WithEnv("TEST");
        await AssertNotSignedIn(fixture, otherEnv);

        using var otherScope = fixture.Client.WithScope("proj_2");
        await AssertNotSignedIn(fixture, otherScope);

        using var otherRegion = fixture.Client.WithRegion("nb-eu-germany");
        await AssertNotSignedIn(fixture, otherRegion);

        using var otherLanguage = fixture.Client.WithLanguage("nl");
        await AssertNotSignedIn(fixture, otherLanguage);

        using var noToken = fixture.Client.WithoutBearerToken();
        await AssertNotSignedIn(fixture, noToken);

        using var copy = new NorbixApiClient(fixture.Client.Options);
        Assert.That(copy.IsAuthenticated, Is.False);
    }

    [Test]
    public async Task A_new_token_signs_a_signed_out_client_in_again()
    {
        using var fixture = Fixture(apiKey: "sk_server", bearerToken: "jwt_ada");
        fixture.Client.Options.BearerToken = null;

        using var asGrace = fixture.Client.WithBearerToken("jwt_grace");

        await asGrace.Database.CountAsync(new CountRequest { CollectionName = "orders" });
        Assert.That(SentAuthorization(fixture), Is.EqualTo("Bearer jwt_grace"));
    }
}
