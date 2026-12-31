using System.Net;
using System.Text.Json;
using Norbix.Sdk.Tests.Helpers;
using Norbix.Sdk.Types;
using Norbix.Sdk.Types.Api;
using NUnit.Framework;

namespace Norbix.Sdk.Tests;

/// <summary>
/// Project social sign-in and link identity (gateway 3fb6f5569): the start URL
/// builder, the code exchange and the two link calls. Each call test pins the
/// exact verb, path and body.
/// </summary>
[TestFixture]
public sealed class SocialSignInTests
{
    private static string BodyJson(RecordedRequest? request) =>
        JsonSerializer.Serialize(request!.Body);

    [Test]
    public void SocialSignInUrl_carries_the_project_id_and_no_env_for_PROD()
    {
        using var fixture = NorbixTestFixture.Create(o => o.ApiBaseUrl = "https://api.test");

        Assert.That(
            fixture.Client.SocialSignInUrl("google"),
            Is.EqualTo("https://api.test/v2/membership/auth/social/google?projectId=test-project"));
        Assert.That(fixture.RecordedRequests, Is.Empty);
    }

    [Test]
    public void SocialSignInUrl_encodes_the_returnUrl_and_sends_no_mode()
    {
        using var fixture = NorbixTestFixture.Create(o => o.ApiBaseUrl = "https://api.test");

        var url = fixture.Client.SocialSignInUrl(
            "github",
            returnUrl: "https://app.example.com/oauth/callback?next=/a b&x=1");

        Assert.That(url, Does.Not.Contain("mode="));
        Assert.That(url, Is.EqualTo(
            "https://api.test/v2/membership/auth/social/github?projectId=test-project"
            + "&returnUrl=https%3A%2F%2Fapp.example.com%2Foauth%2Fcallback%3Fnext%3D%2Fa%20b%26x%3D1"));
    }

    [Test]
    public void SocialSignInUrl_puts_a_non_PROD_env_in_the_query()
    {
        using var fixture = NorbixTestFixture.Create(o =>
        {
            o.ApiBaseUrl = "https://api.test";
            o.Env = "TEST";
        });

        Assert.That(
            fixture.Client.SocialSignInUrl("okta"),
            Is.EqualTo("https://api.test/v2/membership/auth/social/okta?projectId=test-project&env=TEST"));
    }

    [Test]
    public async Task ExchangeSocialSignInCode_posts_the_code_without_a_token()
    {
        using var fixture = NorbixTestFixture.Create();
        fixture.Respond("/membership/auth/social/google/exchange", new
        {
            bearerToken = "a.b.c",
            userId = "usr_1",
            displayName = "Anna",
            expiresAt = "2026-11-27T10:00:00Z",
            meta = new Dictionary<string, string> { ["credentialVersion"] = "v7" },
        });

        var answer = await fixture.Client.Membership.ExchangeSocialSignInCodeAsync(
            new ExchangeSocialSignInCodeRequest { Provider = "google", Code = "one-time" });

        var sent = fixture.LastRequest!;
        Assert.That(sent.Method, Is.EqualTo("POST"));
        Assert.That(sent.Path, Is.EqualTo("/v2/membership/auth/social/google/exchange"));
        Assert.That(BodyJson(sent), Is.EqualTo("""{"code":"one-time"}"""));
        Assert.That(sent.Headers.ContainsKey("norbix-project-id"), Is.True);
        Assert.That(sent.Headers.ContainsKey("Authorization"), Is.False, "an API key must not be sent");
        Assert.That(answer!.BearerToken, Is.EqualTo("a.b.c"));
        Assert.That(answer.UserId, Is.EqualTo("usr_1"));
        Assert.That(answer.Meta!["credentialVersion"], Is.EqualTo("v7"));
    }

    /// <summary>
    /// The gateway judges any token it gets, even on this open route: a JWT
    /// from before a password change is refused 401. The exchange is how a
    /// user signs in again, so a client that still holds an old JWT and a key
    /// sends neither.
    /// </summary>
    [Test]
    public async Task ExchangeSocialSignInCode_sends_no_credentials_even_with_a_jwt()
    {
        using var fixture = NorbixTestFixture.Create(o => o.BearerToken = "old.jwt");
        fixture.Respond("/membership/auth/social/google/exchange", new { bearerToken = "a.b.c" });

        await fixture.Client.Membership.ExchangeSocialSignInCodeAsync(
            new ExchangeSocialSignInCodeRequest { Provider = "google", Code = "one-time" });

        var sent = fixture.LastRequest!;
        Assert.That(sent.Headers.ContainsKey("Authorization"), Is.False);
        Assert.That(sent.Headers["norbix-project-id"], Is.EqualTo("test-project"));
    }

    [Test]
    public async Task StartLinkIdentity_posts_provider_and_returnUrl()
    {
        using var fixture = NorbixTestFixture.Create(o => o.BearerToken = "jwt-1");
        fixture.Respond("/link-identity/start", new { authorizeUrl = "https://accounts.example/authorize" });

        var answer = await fixture.Client.Membership.StartLinkIdentityAsync(new StartLinkIdentityRequest
        {
            UserId = "usr_1",
            Provider = "google",
            ReturnUrl = "https://app.example.com/settings",
        });

        var sent = fixture.LastRequest!;
        Assert.That(sent.Method, Is.EqualTo("POST"));
        Assert.That(sent.Path, Is.EqualTo("/v2/membership/auth/usr_1/link-identity/start"));
        Assert.That(
            BodyJson(sent),
            Is.EqualTo("""{"provider":"google","returnUrl":"https://app.example.com/settings"}"""));
        Assert.That(sent.Headers["Authorization"], Is.EqualTo("Bearer jwt-1"));
        Assert.That(answer!.AuthorizeUrl, Is.EqualTo("https://accounts.example/authorize"));
    }

    [Test]
    public async Task LinkIdentity_posts_the_link_code()
    {
        using var fixture = NorbixTestFixture.Create(o => o.BearerToken = "jwt-1");

        await fixture.Client.Membership.LinkIdentityAsync(
            new LinkIdentityRequest { UserId = "usr_1", Code = "link-code" });

        var sent = fixture.LastRequest!;
        Assert.That(sent.Method, Is.EqualTo("POST"));
        Assert.That(sent.Path, Is.EqualTo("/v2/membership/auth/usr_1/link-identity"));
        Assert.That(BodyJson(sent), Is.EqualTo("""{"code":"link-code"}"""));
        Assert.That(sent.Headers["Authorization"], Is.EqualTo("Bearer jwt-1"));
    }

    [Test]
    public void Pkce_matches_the_RFC_7636_appendix_B_vector()
    {
        Assert.That(
            NorbixPkce.ChallengeOf("dBjftJeZ4CVP-mB92K27uhbUJU1p1r_wW1gFWFOEjXk"),
            Is.EqualTo("E9Melhoa2OwvFrEMTJguCHaoeK1t8URWbuGJSstw-cM"));
    }

    [Test]
    public void Pkce_Create_makes_a_43_character_verifier_and_its_challenge()
    {
        var a = NorbixPkce.Create();
        var b = NorbixPkce.Create();
        Assert.That(a.CodeVerifier, Does.Match("^[A-Za-z0-9_-]{43}$"));
        Assert.That(a.CodeChallenge, Is.EqualTo(NorbixPkce.ChallengeOf(a.CodeVerifier)));
        Assert.That(b.CodeVerifier, Is.Not.EqualTo(a.CodeVerifier));
        Assert.Throws<ArgumentException>(() => NorbixPkce.ChallengeOf("short"));
    }

    private const string Verifier = "dBjftJeZ4CVP-mB92K27uhbUJU1p1r_wW1gFWFOEjXk";
    private const string Challenge = "E9Melhoa2OwvFrEMTJguCHaoeK1t8URWbuGJSstw-cM";

    [Test]
    public void SocialSignInUrl_carries_the_codeChallenge_last()
    {
        using var fixture = NorbixTestFixture.Create(o => o.ApiBaseUrl = "https://api.test");

        Assert.That(
            fixture.Client.SocialSignInUrl("google", returnUrl: "https://app.test/cb", codeChallenge: Challenge),
            Is.EqualTo("https://api.test/v2/membership/auth/social/google?projectId=test-project"
                + "&returnUrl=https%3A%2F%2Fapp.test%2Fcb&codeChallenge=" + Challenge));
    }

    [Test]
    public async Task ExchangeSocialSignInCode_posts_code_and_codeVerifier()
    {
        using var fixture = NorbixTestFixture.Create();
        fixture.Respond("/membership/auth/social/google/exchange", new { bearerToken = "a.b.c" });

        await fixture.Client.Membership.ExchangeSocialSignInCodeAsync(
            new ExchangeSocialSignInCodeRequest { Provider = "google", Code = "one-time", CodeVerifier = Verifier });

        var sent = fixture.LastRequest!;
        Assert.That(sent.Path, Is.EqualTo("/v2/membership/auth/social/google/exchange"));
        Assert.That(BodyJson(sent), Is.EqualTo("{\"code\":\"one-time\",\"codeVerifier\":\"" + Verifier + "\"}"));
    }

    [Test]
    public async Task StartLinkIdentity_posts_the_codeChallenge()
    {
        using var fixture = NorbixTestFixture.Create(o => o.BearerToken = "jwt-1");
        fixture.Respond("/link-identity/start", new { authorizeUrl = "https://a" });

        await fixture.Client.Membership.StartLinkIdentityAsync(new StartLinkIdentityRequest
        {
            UserId = "usr_1",
            Provider = "github",
            CodeChallenge = Challenge,
        });

        var sent = fixture.LastRequest!;
        Assert.That(sent.Path, Is.EqualTo("/v2/membership/auth/usr_1/link-identity/start"));
        Assert.That(BodyJson(sent), Is.EqualTo("{\"provider\":\"github\",\"codeChallenge\":\"" + Challenge + "\"}"));
    }

    [Test]
    public async Task LinkIdentity_posts_code_and_codeVerifier()
    {
        using var fixture = NorbixTestFixture.Create(o => o.BearerToken = "jwt-1");

        await fixture.Client.Membership.LinkIdentityAsync(
            new LinkIdentityRequest { UserId = "usr_1", Code = "link-code", CodeVerifier = Verifier });

        var sent = fixture.LastRequest!;
        Assert.That(sent.Path, Is.EqualTo("/v2/membership/auth/usr_1/link-identity"));
        Assert.That(BodyJson(sent), Is.EqualTo("{\"code\":\"link-code\",\"codeVerifier\":\"" + Verifier + "\"}"));
    }

    // ── The server-side pair: BeginSocialSignIn / CompleteSocialSignInAsync ──

    [Test]
    public void BeginSocialSignIn_gives_the_start_url_with_the_challenge_of_its_verifier()
    {
        using var fixture = NorbixTestFixture.Create(o => o.ApiBaseUrl = "https://api.test");

        var start = fixture.Client.BeginSocialSignIn("google", returnUrl: "https://app.test/cb");

        Assert.That(start.CodeVerifier, Does.Match("^[A-Za-z0-9_-]{43}$"));
        Assert.That(start.Url, Is.EqualTo(
            "https://api.test/v2/membership/auth/social/google?projectId=test-project"
            + "&returnUrl=https%3A%2F%2Fapp.test%2Fcb&codeChallenge=" + NorbixPkce.ChallengeOf(start.CodeVerifier)));
        Assert.That(start.Url, Does.Not.Contain(start.CodeVerifier));
        Assert.That(fixture.RecordedRequests, Is.Empty);
    }

    [Test]
    public void BeginSocialSignIn_with_an_app_return_address()
    {
        using var fixture = NorbixTestFixture.Create(o =>
        {
            o.ApiBaseUrl = "https://api.test";
            o.Env = "TEST";
        });

        var start = fixture.Client.BeginSocialSignIn("apple", returnUrl: "myapp://auth/callback");

        Assert.That(start.Url, Does.StartWith(
            "https://api.test/v2/membership/auth/social/apple?projectId=test-project&env=TEST"
            + "&returnUrl=myapp%3A%2F%2Fauth%2Fcallback&codeChallenge="));
    }

    [Test]
    public void BeginSocialSignIn_without_a_returnUrl_leaves_the_landing_to_the_portal()
    {
        using var fixture = NorbixTestFixture.Create(o => o.ApiBaseUrl = "https://api.test");

        var start = fixture.Client.BeginSocialSignIn("okta");

        Assert.That(start.Url, Does.StartWith(
            "https://api.test/v2/membership/auth/social/okta?projectId=test-project&codeChallenge="));
    }

    // ── Native sign-in with a provider ID token ──

    [Test]
    public async Task SignInWithIdToken_posts_the_token_and_the_nonce_with_no_Authorization()
    {
        using var fixture = NorbixTestFixture.Create(o => o.BearerToken = "old.jwt");
        fixture.Respond("/membership/auth/social/apple/id-token", new
        {
            bearerToken = "a.b.c",
            userId = "usr_1",
            displayName = "Ann Lee",
            meta = new { credentialVersion = "3" },
        });

        var answer = await fixture.Client.SignInWithIdTokenAsync(
            "apple", "id.token.jwt", rawNonce: "raw-nonce", givenName: "Ann", familyName: "Lee");

        var sent = fixture.LastRequest!;
        Assert.That(sent.Method, Is.EqualTo("POST"));
        Assert.That(sent.Path, Is.EqualTo("/v2/membership/auth/social/apple/id-token"));
        Assert.That(
            BodyJson(sent),
            Is.EqualTo("""{"idToken":"id.token.jwt","rawNonce":"raw-nonce","givenName":"Ann","familyName":"Lee"}"""));
        Assert.That(sent.Headers.ContainsKey("Authorization"), Is.False);
        Assert.That(sent.Headers["norbix-project-id"], Is.EqualTo("test-project"));
        Assert.That(answer!.BearerToken, Is.EqualTo("a.b.c"));
        Assert.That(answer.UserId, Is.EqualTo("usr_1"));
        Assert.That(answer.Meta!["credentialVersion"], Is.EqualTo("3"));
    }

    [Test]
    public async Task SignInWithIdToken_sends_a_Facebook_access_token_instead_of_an_ID_token()
    {
        using var fixture = NorbixTestFixture.Create();
        fixture.Respond("/membership/auth/social/facebook/id-token", new { bearerToken = "a.b.c" });

        await fixture.Client.SignInWithIdTokenAsync("facebook", idToken: null, accessToken: "fb-access");

        Assert.That(BodyJson(fixture.LastRequest), Is.EqualTo("""{"accessToken":"fb-access"}"""));
    }

    [Test]
    public void SignInWithIdToken_without_a_token_throws_before_any_call()
    {
        using var fixture = NorbixTestFixture.Create();

        Assert.ThrowsAsync<ArgumentException>(() => fixture.Client.SignInWithIdTokenAsync("google", idToken: ""));
        Assert.ThrowsAsync<ArgumentException>(() => fixture.Client.SignInWithIdTokenAsync("", idToken: "t"));
        Assert.That(fixture.RecordedRequests, Is.Empty);
    }

    [Test]
    public void Nonce_Create_makes_a_raw_nonce_and_its_lower_hex_SHA256()
    {
        var a = NorbixNonce.Create();
        var b = NorbixNonce.Create();
        Assert.That(a.RawNonce, Does.Match("^[A-Za-z0-9_-]{43}$"));
        Assert.That(a.HashedNonce, Does.Match("^[0-9a-f]{64}$"));
        Assert.That(a.HashedNonce, Is.EqualTo(NorbixNonce.Hash(a.RawNonce)));
        Assert.That(b.RawNonce, Is.Not.EqualTo(a.RawNonce));
        // SHA-256("abc"), FIPS 180-2 test vector
        Assert.That(
            NorbixNonce.Hash("abc"),
            Is.EqualTo("ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad"));
    }

    [Test]
    public async Task CompleteSocialSignIn_exchanges_the_code_of_a_return_url_with_the_verifier()
    {
        using var fixture = NorbixTestFixture.Create(o => o.BearerToken = "old.jwt");
        fixture.Respond("/membership/auth/social/google/exchange", new { bearerToken = "a.b.c", userId = "usr_1" });

        var result = await fixture.Client.CompleteSocialSignInAsync(
            "https://app.example.com/oauth/callback?code=one%2Dtime&provider=google#ignored", Verifier);

        var sent = fixture.LastRequest!;
        Assert.That(sent.Method, Is.EqualTo("POST"));
        Assert.That(sent.Path, Is.EqualTo("/v2/membership/auth/social/google/exchange"));
        Assert.That(BodyJson(sent), Is.EqualTo("{\"code\":\"one-time\",\"codeVerifier\":\"" + Verifier + "\"}"));
        Assert.That(sent.Headers.ContainsKey("Authorization"), Is.False);
        Assert.That(result.IsSignedIn, Is.True);
        Assert.That(result.Provider, Is.EqualTo("google"));
        Assert.That(result.Token!.BearerToken, Is.EqualTo("a.b.c"));
        Assert.That(result.LinkCode, Is.Null);
        Assert.That(result.Error, Is.Null);
    }

    [Test]
    public async Task CompleteSocialSignIn_with_a_bare_query_and_no_verifier_sends_none()
    {
        using var fixture = NorbixTestFixture.Create();
        fixture.Respond("/membership/auth/social/github/exchange", new { bearerToken = "a.b.c" });

        var result = await fixture.Client.CompleteSocialSignInAsync("code=c1&provider=github", codeVerifier: null);

        Assert.That(BodyJson(fixture.LastRequest), Is.EqualTo("""{"code":"c1"}"""));
        Assert.That(result.IsSignedIn, Is.True);
    }

    [Test]
    public async Task CompleteSocialSignIn_uses_the_given_provider_when_the_return_has_none()
    {
        using var fixture = NorbixTestFixture.Create();
        fixture.Respond("/membership/auth/social/okta/exchange", new { bearerToken = "a.b.c" });

        var result = await fixture.Client.CompleteSocialSignInAsync("?code=c1", Verifier, provider: "okta");

        Assert.That(fixture.LastRequest!.Path, Is.EqualTo("/v2/membership/auth/social/okta/exchange"));
        Assert.That(result.Provider, Is.EqualTo("okta"));
    }

    [Test]
    public void CompleteSocialSignIn_with_no_provider_anywhere_throws_before_a_call()
    {
        using var fixture = NorbixTestFixture.Create();

        Assert.ThrowsAsync<ArgumentException>(() => fixture.Client.CompleteSocialSignInAsync("?code=c1", Verifier));
        Assert.That(fixture.RecordedRequests, Is.Empty);
    }

    [TestCase("https://app.test/cb?error=state_mismatch", "state_mismatch")]
    [TestCase("?error=access_denied&provider=google", "access_denied")]
    [TestCase("https://app.test/cb?provider=google", "no_code")]
    [TestCase("https://app.test/cb", "no_code")]
    [TestCase("", "no_code")]
    public async Task CompleteSocialSignIn_returns_the_error_without_a_call(string back, string error)
    {
        using var fixture = NorbixTestFixture.Create();

        var result = await fixture.Client.CompleteSocialSignInAsync(back, Verifier);

        Assert.That(result.Error, Is.EqualTo(error));
        Assert.That(result.IsSignedIn, Is.False);
        Assert.That(result.LinkCode, Is.Null);
        Assert.That(fixture.RecordedRequests, Is.Empty);
    }

    [Test]
    public async Task CompleteSocialSignIn_of_a_link_return_gives_the_link_code_without_a_call()
    {
        using var fixture = NorbixTestFixture.Create();

        var result = await fixture.Client.CompleteSocialSignInAsync(
            "https://app.test/settings?code=link-code&provider=github&intent=link", Verifier);

        Assert.That(result.LinkCode, Is.EqualTo("link-code"));
        Assert.That(result.Provider, Is.EqualTo("github"));
        Assert.That(result.IsSignedIn, Is.False);
        Assert.That(result.Error, Is.Null);
        Assert.That(fixture.RecordedRequests, Is.Empty);
    }

    [Test]
    public void SocialSignInReturn_Parse_decodes_and_ignores_unknown_and_empty_values()
    {
        var back = NorbixSocialSignInReturn.Parse("?code=a%2Bb+c&provider=&x=1&intent=link");

        Assert.That(back, Is.EqualTo(new NorbixSocialSignInReturn("a+b c", null, true, null)));
    }

    [TestCase("next=https://app.test/x&code=c1&provider=google")]
    [TestCase("?next=https://app.test/x&code=c1&provider=google")]
    [TestCase("https://app.test/cb?next=https://app.test/x&code=c1&provider=google")]
    [TestCase("/cb?next=https%3A%2F%2Fapp.test%2Fx&code=c1&provider=google")]
    public void SocialSignInReturn_Parse_reads_a_query_that_holds_a_url_value(string back)
    {
        Assert.That(
            NorbixSocialSignInReturn.Parse(back),
            Is.EqualTo(new NorbixSocialSignInReturn("c1", "google", false, null)));
    }

    [Test]
    public async Task CompleteSocialSignIn_exchanges_the_code_of_a_bare_query_with_a_url_value()
    {
        using var fixture = NorbixTestFixture.Create();
        fixture.Respond("/membership/auth/social/google/exchange", new { bearerToken = "a.b.c" });

        var result = await fixture.Client.CompleteSocialSignInAsync(
            "next=https://app.test/x&code=c1&provider=google", Verifier);

        Assert.That(BodyJson(fixture.LastRequest), Is.EqualTo("{\"code\":\"c1\",\"codeVerifier\":\"" + Verifier + "\"}"));
        Assert.That(result.IsSignedIn, Is.True);
    }
    // ── The merge step: a password account already has the e-mail ──

    private const string MergeRequired409 =
        """
        {"responseStatus":{"errorCode":"CM-ERRORS-MEMBERSHIP-068","message":"An account with this e-mail already exists. Enter its password to connect Google.",
        "errors":[{"errorCode":"CM-ERRORS-MEMBERSHIP-068","message":"An account with this e-mail already exists. Enter its password to connect Google.",
        "context":{"Reason":"merge_required","NextStep":"Ask for the password of the existing account and call the merge route.","Provider":"google","Email":"o***@example.com","Ticket":"tk_123"}}]}}
        """;

    [Test]
    public async Task MergeSocialSignIn_posts_ticket_password_and_verifier_without_a_token()
    {
        using var fixture = NorbixTestFixture.Create(o => o.BearerToken = "old.jwt");
        fixture.Respond("/membership/auth/social/google/merge", new
        {
            bearerToken = "a.b.c",
            userId = "usr_1",
            displayName = "Anna",
            expiresAt = "2026-12-31T10:00:00Z",
            meta = new Dictionary<string, string> { ["credentialVersion"] = "v8" },
        });

        var answer = await fixture.Client.MergeSocialSignInAsync("google", "tk_123", "pw-secret", Verifier);

        var sent = fixture.LastRequest!;
        Assert.That(sent.Method, Is.EqualTo("POST"));
        Assert.That(sent.Path, Is.EqualTo("/v2/membership/auth/social/google/merge"));
        Assert.That(
            BodyJson(sent),
            Is.EqualTo("{\"ticket\":\"tk_123\",\"password\":\"pw-secret\",\"codeVerifier\":\"" + Verifier + "\"}"));
        Assert.That(sent.Headers.ContainsKey("Authorization"), Is.False, "the merge is a sign-in: no key, no old JWT");
        Assert.That(sent.Headers["norbix-project-id"], Is.EqualTo("test-project"));
        Assert.That(answer!.BearerToken, Is.EqualTo("a.b.c"));
        Assert.That(answer.UserId, Is.EqualTo("usr_1"));
        Assert.That(answer.Meta!["credentialVersion"], Is.EqualTo("v8"));
    }

    [Test]
    public async Task MergeSocialSignIn_of_a_native_sign_in_sends_no_verifier_and_the_mode()
    {
        using var fixture = NorbixTestFixture.Create();
        fixture.Respond("/membership/auth/social/apple/merge", new { sessionId = "ses_1", userId = "usr_1" });

        var answer = await fixture.Client.MergeSocialSignInAsync("apple", "tk_123", "pw-secret", codeVerifier: null, mode: "session");

        Assert.That(fixture.LastRequest!.Path, Is.EqualTo("/v2/membership/auth/social/apple/merge"));
        Assert.That(BodyJson(fixture.LastRequest), Is.EqualTo("""{"ticket":"tk_123","password":"pw-secret","mode":"session"}"""));
        Assert.That(answer!.SessionId, Is.EqualTo("ses_1"));
        Assert.That(answer.BearerToken, Is.Null);
    }

    [Test]
    public async Task MergeSocialSignIn_generated_call_is_the_same_route()
    {
        using var fixture = NorbixTestFixture.Create();
        fixture.Respond("/membership/auth/social/github/merge", new { bearerToken = "a.b.c" });

        await fixture.Client.Membership.MergeSocialSignInAsync(
            new MergeSocialSignInRequest { Provider = "github", Ticket = "tk_1", Password = "pw" });

        Assert.That(fixture.LastRequest!.Path, Is.EqualTo("/v2/membership/auth/social/github/merge"));
        Assert.That(BodyJson(fixture.LastRequest), Is.EqualTo("""{"ticket":"tk_1","password":"pw"}"""));
        Assert.That(fixture.LastRequest.Headers.ContainsKey("Authorization"), Is.False);
    }

    [Test]
    public void MergeSocialSignIn_without_provider_ticket_or_password_throws_before_any_call()
    {
        using var fixture = NorbixTestFixture.Create();

        Assert.ThrowsAsync<ArgumentException>(() => fixture.Client.MergeSocialSignInAsync("", "tk", "pw"));
        Assert.ThrowsAsync<ArgumentException>(() => fixture.Client.MergeSocialSignInAsync("google", "", "pw"));
        Assert.ThrowsAsync<ArgumentException>(() => fixture.Client.MergeSocialSignInAsync("google", "tk", ""));
        Assert.That(fixture.RecordedRequests, Is.Empty);
    }

    [Test]
    public void SocialSignInReturn_Parse_reads_a_merge_required_return_with_its_ticket_and_masked_email()
    {
        var back = NorbixSocialSignInReturn.Parse(
            "https://app.test/cb?error=merge_required&provider=google&ticket=tk_123&email=o%2A%2A%2A%40example.com");

        Assert.That(back.IsMergeRequired, Is.True);
        Assert.That(back.Error, Is.EqualTo("merge_required"));
        Assert.That(back.Provider, Is.EqualTo("google"));
        Assert.That(back.Ticket, Is.EqualTo("tk_123"));
        Assert.That(back.Email, Is.EqualTo("o***@example.com"));
        Assert.That(back.Code, Is.Null);
        Assert.That(back.IsLink, Is.False);
    }

    [TestCase("?error=merge_required&provider=google", "merge_required")]
    [TestCase("?error=email_in_use&provider=google&ticket=tk_1", "email_in_use")]
    public void SocialSignInReturn_Parse_without_a_ticket_or_another_error_is_not_merge_required(string back, string error)
    {
        var parsed = NorbixSocialSignInReturn.Parse(back);

        Assert.That(parsed.IsMergeRequired, Is.False);
        Assert.That(parsed.Ticket, Is.Null);
        Assert.That(parsed.Error, Is.EqualTo(error));
    }

    [Test]
    public async Task CompleteSocialSignIn_of_a_merge_required_return_hands_back_ticket_email_and_the_verifier_without_a_call()
    {
        using var fixture = NorbixTestFixture.Create();

        var result = await fixture.Client.CompleteSocialSignInAsync(
            "https://app.test/cb?error=merge_required&provider=google&ticket=tk_123&email=o%2A%2A%2A%40example.com", Verifier);

        Assert.That(fixture.RecordedRequests, Is.Empty);
        Assert.That(result.IsMergeRequired, Is.True);
        Assert.That(result.IsSignedIn, Is.False);
        Assert.That(result.Error, Is.EqualTo("merge_required"));
        Assert.That(result.LinkCode, Is.Null);
        Assert.That(result.Provider, Is.EqualTo("google"));
        var merge = result.MergeRequired!;
        Assert.That(merge.Provider, Is.EqualTo("google"));
        Assert.That(merge.Ticket, Is.EqualTo("tk_123"));
        Assert.That(merge.Email, Is.EqualTo("o***@example.com"));
        Assert.That(merge.CodeVerifier, Is.EqualTo(Verifier), "the merge call needs the verifier the start used");
        Assert.That(merge.Message, Is.Null);
        Assert.That(merge.NextStep, Is.Null);
    }

    [Test]
    public async Task CompleteSocialSignIn_then_merge_sends_the_kept_verifier()
    {
        using var fixture = NorbixTestFixture.Create();
        fixture.Respond("/membership/auth/social/google/merge", new { bearerToken = "a.b.c" });

        var result = await fixture.Client.CompleteSocialSignInAsync("?error=merge_required&provider=google&ticket=tk_123", Verifier);
        var merge = result.MergeRequired!;
        var token = await fixture.Client.MergeSocialSignInAsync(merge.Provider!, merge.Ticket, "pw-secret", merge.CodeVerifier);

        Assert.That(fixture.RecordedRequests, Has.Count.EqualTo(1));
        Assert.That(
            BodyJson(fixture.LastRequest),
            Is.EqualTo("{\"ticket\":\"tk_123\",\"password\":\"pw-secret\",\"codeVerifier\":\"" + Verifier + "\"}"));
        Assert.That(token!.BearerToken, Is.EqualTo("a.b.c"));
    }

    [Test]
    public void MergeRequired_FromError_reads_the_409_of_a_native_sign_in()
    {
        using var fixture = NorbixTestFixture.Create();
        fixture.RespondText("/membership/auth/social/google/id-token", MergeRequired409, HttpStatusCode.Conflict, "application/json");

        var error = Assert.ThrowsAsync<NorbixException>(
            () => fixture.Client.SignInWithIdTokenAsync("google", "id.token.jwt"))!;

        Assert.That(error.HttpStatus, Is.EqualTo(409));
        Assert.That(error.ErrorCode, Is.EqualTo(NorbixErrorCodes.SocialMergeRequired));
        Assert.That(error.ErrorCode, Is.EqualTo("CM-ERRORS-MEMBERSHIP-068"));

        var merge = NorbixSocialMergeRequired.FromError(error)!;
        Assert.That(merge, Is.Not.Null);
        Assert.That(merge.Provider, Is.EqualTo("google"));
        Assert.That(merge.Ticket, Is.EqualTo("tk_123"));
        Assert.That(merge.Email, Is.EqualTo("o***@example.com"));
        Assert.That(merge.Message, Is.EqualTo("An account with this e-mail already exists. Enter its password to connect Google."));
        Assert.That(merge.NextStep, Is.EqualTo("Ask for the password of the existing account and call the merge route."));
        Assert.That(merge.CodeVerifier, Is.Null, "a native sign-in has no PKCE verifier");
    }

    [Test]
    public void MergeRequired_FromError_of_an_exchange_keeps_the_given_verifier()
    {
        using var fixture = NorbixTestFixture.Create();
        fixture.RespondText("/membership/auth/social/google/exchange", MergeRequired409, HttpStatusCode.Conflict, "application/json");

        var error = Assert.ThrowsAsync<NorbixException>(
            () => fixture.Client.CompleteSocialSignInAsync("?code=c1&provider=google", Verifier))!;

        var merge = NorbixSocialMergeRequired.FromError(error, Verifier)!;
        Assert.That(merge.Ticket, Is.EqualTo("tk_123"));
        Assert.That(merge.CodeVerifier, Is.EqualTo(Verifier));
    }

    [Test]
    public void MergeRequired_FromError_is_null_for_another_error_or_no_error()
    {
        var emailInUse = new NorbixException(
            "E-mail in use", statusCode: 400, code: "CM-ERRORS-MEMBERSHIP-054",
            fieldErrors: new[]
            {
                new ResponseError
                {
                    ErrorCode = "CM-ERRORS-MEMBERSHIP-054",
                    Context = new Dictionary<string, string?> { ["Reason"] = "email_in_use" },
                },
            });
        var sameCodeNoTicket = new NorbixException(
            "odd", statusCode: 409, code: NorbixErrorCodes.SocialMergeRequired,
            fieldErrors: new[] { new ResponseError { ErrorCode = NorbixErrorCodes.SocialMergeRequired } });

        Assert.That(NorbixSocialMergeRequired.FromError(emailInUse), Is.Null);
        Assert.That(NorbixSocialMergeRequired.FromError(sameCodeNoTicket), Is.Null);
        Assert.That(NorbixSocialMergeRequired.FromError(new InvalidOperationException("x")), Is.Null);
        Assert.That(NorbixSocialMergeRequired.FromError(null), Is.Null);
        Assert.That(NorbixSocialMergeRequired.AttemptsLeftOf(emailInUse), Is.Null);
    }

    [Test]
    public void MergeSocialSignIn_with_a_wrong_password_surfaces_the_attempts_left()
    {
        using var fixture = NorbixTestFixture.Create();
        fixture.RespondText(
            "/membership/auth/social/google/merge",
            """
            {"responseStatus":{"errorCode":"CM-ERRORS-MEMBERSHIP-069","message":"Wrong password.",
            "errors":[{"errorCode":"CM-ERRORS-MEMBERSHIP-069","message":"Wrong password.",
            "context":{"Reason":"wrong_password","NextStep":"Try again.","AttemptsLeft":"4"}}]}}
            """,
            HttpStatusCode.Unauthorized,
            "application/json");

        var error = Assert.ThrowsAsync<NorbixException>(
            () => fixture.Client.MergeSocialSignInAsync("google", "tk_123", "nope", Verifier))!;

        Assert.That(error.HttpStatus, Is.EqualTo(401));
        Assert.That(error.ErrorCode, Is.EqualTo(NorbixErrorCodes.SocialMergeWrongPassword));
        Assert.That(error.Message, Is.EqualTo("Wrong password."));
        Assert.That(error.Errors[0].Context!["Reason"], Is.EqualTo("wrong_password"));
        Assert.That(error.Errors[0].Context!["AttemptsLeft"], Is.EqualTo("4"));
        Assert.That(NorbixSocialMergeRequired.AttemptsLeftOf(error), Is.EqualTo(4));
        Assert.That(NorbixSocialMergeRequired.FromError(error), Is.Null);
        // One request: a 401 on a sign-in is never retried (a retry would spend another try).
        Assert.That(fixture.RecordedRequests, Has.Count.EqualTo(1));
    }

    [Test]
    public void MergeSocialSignIn_with_a_spent_ticket_is_ticket_invalid()
    {
        using var fixture = NorbixTestFixture.Create();
        fixture.RespondText(
            "/membership/auth/social/google/merge",
            """
            {"responseStatus":{"errorCode":"CM-ERRORS-MEMBERSHIP-070","message":"The ticket is no longer valid. Start the sign-in again.",
            "errors":[{"errorCode":"CM-ERRORS-MEMBERSHIP-070","message":"The ticket is no longer valid. Start the sign-in again.",
            "context":{"Reason":"ticket_invalid","NextStep":"Start the sign-in again."}}]}}
            """,
            HttpStatusCode.BadRequest,
            "application/json");

        var error = Assert.ThrowsAsync<NorbixException>(
            () => fixture.Client.MergeSocialSignInAsync("google", "tk_old", "pw", Verifier))!;

        Assert.That(error.HttpStatus, Is.EqualTo(400));
        Assert.That(error.ErrorCode, Is.EqualTo(NorbixErrorCodes.SocialMergeTicketInvalid));
        Assert.That(error.Errors[0].Context!["Reason"], Is.EqualTo("ticket_invalid"));
        Assert.That(NorbixSocialMergeRequired.AttemptsLeftOf(error), Is.Null);
    }
}
