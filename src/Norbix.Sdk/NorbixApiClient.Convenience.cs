using Norbix.Sdk.Transport;
using Norbix.Sdk.Types.Api;

namespace Norbix.Sdk;

public sealed partial class NorbixApiClient
{
    /// <summary>
    /// Lightweight gateway call that returns runtime/environment information.
    /// This is useful for diagnostics and smoke tests.
    /// </summary>
    public Task<EchoResponse?> EchoAsync(CancellationToken cancellationToken = default)
    {
        return Transport.SendAsync<EchoResponse>(
            new NorbixRequestSpec
            {
                Target = NorbixTarget.Api,
                Path = "/{version}/echo",
                Method = "GET",
                Request = new Echo(),
                PathParams = Array.Empty<string>(),
                Scope = NorbixScope.Project,
            },
            cancellationToken);
    }

    /// <summary>
    /// The URL that starts a project social sign-in:
    /// <c>GET {api}/{version}/membership/auth/social/{provider}?projectId=…[&amp;env=…][&amp;returnUrl=…][&amp;codeChallenge=…]</c>.
    /// Not a call: send the browser there (on a phone, the system browser) and
    /// the gateway redirects to the provider. A navigation carries no headers,
    /// so the project id and a non-PROD env (<see cref="WithEnv"/>) travel in the
    /// query. The gateway sends the browser back to <paramref name="returnUrl"/>
    /// (without one: the environment's Admin Portal <c>/oauth/callback</c>) with
    /// <c>?code=…&amp;provider=…</c>; trade the code with
    /// <c>Membership.ExchangeSocialSignInCodeAsync</c> within 2 minutes.
    /// </summary>
    /// <param name="provider"><c>google</c>, <c>apple</c>, <c>microsoft</c>, <c>github</c>, <c>facebook</c>, <c>x</c> or <c>okta</c>.</param>
    /// <param name="returnUrl">Page to come back to: absolute https (http only on localhost) on one of the project's allowed origins, or exactly one of the project's app return addresses (e.g. <c>myapp://auth/callback</c>). Null: the environment's Admin Portal <c>/oauth/callback</c>.</param>
    /// <param name="codeChallenge">PKCE S256 challenge from <see cref="NorbixPkce.Create"/>; the exchange then needs its <c>CodeVerifier</c>.</param>
    public string SocialSignInUrl(string provider, string? returnUrl = null, string? codeChallenge = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(provider);
        return _transport.NavigationUrl(
            NorbixTarget.Api,
            "/{version}/membership/auth/social/" + Uri.EscapeDataString(provider),
            new KeyValuePair<string, string?>[] { new("returnUrl", returnUrl), new("codeChallenge", codeChallenge) });
    }

    /// <summary>
    /// Starts a social sign-in with PKCE in one step: a fresh verifier, and the
    /// start URL (<see cref="SocialSignInUrl"/>) carrying its challenge. Send the
    /// browser to <see cref="NorbixSocialSignInStart.Url"/>; keep
    /// <see cref="NorbixSocialSignInStart.CodeVerifier"/> where the return comes
    /// back to (on a web server: the user's session; never in a URL or a cookie
    /// the browser can read) and pass it to <see cref="CompleteSocialSignInAsync"/>.
    /// </summary>
    /// <param name="provider"><c>google</c>, <c>apple</c>, <c>microsoft</c>, <c>github</c>, <c>facebook</c>, <c>x</c> or <c>okta</c>.</param>
    /// <param name="returnUrl">The return page: absolute https (http only on localhost) on an allowed origin, or an app return address. Null: the environment's Admin Portal <c>/oauth/callback</c>.</param>
    public NorbixSocialSignInStart BeginSocialSignIn(string provider, string? returnUrl = null)
    {
        var pkce = NorbixPkce.Create();
        return new NorbixSocialSignInStart(SocialSignInUrl(provider, returnUrl, pkce.CodeChallenge), pkce.CodeVerifier);
    }

    /// <summary>
    /// Finishes a social sign-in on the return page. Reads <c>code</c>,
    /// <c>provider</c>, <c>intent</c> and <c>error</c> from the URL the gateway
    /// sent the browser to (or its query string), then:
    /// <list type="bullet">
    ///   <item><description><c>error=…</c> → <see cref="NorbixSocialSignInResult.Error"/> (<c>access_denied</c>, <c>email_in_use</c>, <c>state_mismatch</c>, …); no call;</description></item>
    ///   <item><description><c>intent=link</c> → <see cref="NorbixSocialSignInResult.LinkCode"/>; no call. Finish it as the signed-in user with <c>Membership.LinkIdentityAsync</c> (and the link's own verifier);</description></item>
    ///   <item><description>a code → one <c>Membership.ExchangeSocialSignInCodeAsync</c> (no <c>Authorization</c> header) → <see cref="NorbixSocialSignInResult.Token"/>;</description></item>
    ///   <item><description>no code and no error → <see cref="NorbixSocialSignInResult.Error"/> <c>no_code</c>.</description></item>
    /// </list>
    /// A refused exchange throws <see cref="NorbixException"/>:
    /// <c>CM-ERRORS-MEMBERSHIP-051</c> (code used, expired or unknown — it lasts 2 minutes, once)
    /// or <c>-058</c> (the verifier does not match the start; the code is used up).
    /// </summary>
    /// <param name="returnUrlOrQuery">The full return URL, or only its query (<c>?code=…&amp;provider=…</c> or without the <c>?</c>).</param>
    /// <param name="codeVerifier">The verifier from <see cref="BeginSocialSignIn"/>; null when the start had no challenge (a plain link).</param>
    /// <param name="provider">Used only when the return has no <c>provider</c> (the gateway always sends it).</param>
    /// <param name="cancellationToken">Cancels the exchange call.</param>
    public async Task<NorbixSocialSignInResult> CompleteSocialSignInAsync(
        string returnUrlOrQuery,
        string? codeVerifier,
        string? provider = null,
        CancellationToken cancellationToken = default)
    {
        var back = NorbixSocialSignInReturn.Parse(returnUrlOrQuery);
        var name = back.Provider ?? NullIfEmpty(provider);
        if (back.Error is not null) return new NorbixSocialSignInResult(name, null, null, back.Error);
        if (back.Code is null) return new NorbixSocialSignInResult(name, null, null, "no_code");
        if (back.IsLink) return new NorbixSocialSignInResult(name, null, back.Code, null);
        if (name is null)
        {
            throw new ArgumentException(
                "The return has no provider; pass the provider the sign-in started with.", nameof(provider));
        }

        var token = await Membership.ExchangeSocialSignInCodeAsync(
            new ExchangeSocialSignInCodeRequest { Provider = name, Code = back.Code, CodeVerifier = NullIfEmpty(codeVerifier) },
            cancellationToken).ConfigureAwait(false);
        return new NorbixSocialSignInResult(name, token, null, null);
    }

    /// <summary>
    /// Native sign-in: a phone app signed in with the provider's own SDK (Sign
    /// in with Apple, Google Sign-In / Credential Manager, Facebook, Microsoft,
    /// Okta) and sent the token it got to your server; the server calls this.
    /// <c>POST /{version}/membership/auth/social/{provider}/id-token</c>, sent
    /// with no <c>Authorization</c> header. Norbix checks the token's signature,
    /// issuer, audience (your app), expiry and nonce, uses it once, and answers
    /// the same token as the code exchange.
    /// Refused: <see cref="NorbixException"/> <c>CM-ERRORS-MEMBERSHIP-063</c>
    /// (token refused, <c>meta.Reason</c>), <c>-049</c> (provider not offered),
    /// <c>-054</c> (refused: <c>email_in_use</c>, <c>invite_only</c>, …).
    /// GitHub and X have no ID token: use <see cref="BeginSocialSignIn"/>.
    /// </summary>
    /// <param name="provider"><c>google</c>, <c>apple</c>, <c>microsoft</c>, <c>facebook</c> or <c>okta</c>.</param>
    /// <param name="idToken">The provider's ID token (a JWT). Null only for Facebook on Android with <paramref name="accessToken"/>.</param>
    /// <param name="rawNonce">The raw nonce from <see cref="NorbixNonce.Create"/>; required when the token carries a nonce.</param>
    /// <param name="accessToken">Facebook on Android only: the Facebook access token instead of an ID token.</param>
    /// <param name="givenName">Apple only: the given name the app got on the first sign-in.</param>
    /// <param name="familyName">Apple only: the family name the app got on the first sign-in.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    public Task<SocialSignInTokenResponse?> SignInWithIdTokenAsync(
        string provider,
        string? idToken,
        string? rawNonce = null,
        string? accessToken = null,
        string? givenName = null,
        string? familyName = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(provider);
        if (string.IsNullOrEmpty(idToken) && string.IsNullOrEmpty(accessToken))
        {
            throw new ArgumentException(
                "SignInWithIdTokenAsync needs an idToken (or, for Facebook on Android, an accessToken).", nameof(idToken));
        }

        return Membership.SignInWithSocialIdTokenAsync(
            new SignInWithSocialIdTokenRequest
            {
                Provider = provider,
                IdToken = NullIfEmpty(idToken),
                AccessToken = NullIfEmpty(accessToken),
                RawNonce = NullIfEmpty(rawNonce),
                GivenName = NullIfEmpty(givenName),
                FamilyName = NullIfEmpty(familyName),
            },
            cancellationToken);
    }

    private static string? NullIfEmpty(string? value) => string.IsNullOrEmpty(value) ? null : value;
}

/// <summary>The start of a social sign-in: where to send the browser, and the PKCE verifier to keep.</summary>
/// <param name="Url">The start URL on the project's own API host, with <c>codeChallenge</c>.</param>
/// <param name="CodeVerifier">Keep it server-side (the session) or in memory; never put it in a URL.</param>
public sealed record NorbixSocialSignInStart(string Url, string CodeVerifier);

/// <summary>
/// The outcome of <see cref="NorbixApiClient.CompleteSocialSignInAsync"/>: exactly one of
/// <see cref="Token"/> (signed in), <see cref="LinkCode"/> (a link return) or <see cref="Error"/>.
/// </summary>
/// <param name="Provider">The provider the return names.</param>
/// <param name="Token">The exchange answer: <c>BearerToken</c>, <c>UserId</c>, <c>DisplayName</c>, <c>ExpiresAt</c>.</param>
/// <param name="LinkCode">The one-time code of a link return (<c>intent=link</c>), for <c>Membership.LinkIdentityAsync</c>.</param>
/// <param name="Error">The <c>error</c> value of the return (see the README's error list), or <c>no_code</c>.</param>
public sealed record NorbixSocialSignInResult(
    string? Provider,
    SocialSignInTokenResponse? Token,
    string? LinkCode,
    string? Error)
{
    /// <summary>True when the exchange gave a token.</summary>
    public bool IsSignedIn => Token is not null;
}

/// <summary>What the gateway put on the return URL of a social sign-in or a link.</summary>
/// <param name="Code">The one-time code (2 minutes, once).</param>
/// <param name="Provider">google, apple, …</param>
/// <param name="IsLink">True for <c>intent=link</c> (a link identity return).</param>
/// <param name="Error">The error value, when the sign-in did not finish.</param>
public sealed record NorbixSocialSignInReturn(string? Code, string? Provider, bool IsLink, string? Error)
{
    /// <summary>
    /// Reads a return URL or its query string. Unknown parameters are ignored;
    /// an empty value counts as missing. Never throws.
    /// </summary>
    public static NorbixSocialSignInReturn Parse(string? returnUrlOrQuery)
    {
        var text = returnUrlOrQuery ?? string.Empty;
        var hash = text.IndexOf('#');
        if (hash >= 0) text = text[..hash];
        // A URL (scheme:// or a path) has its query after the first '?'; a
        // leading '?' starts a bare query; anything else is the query itself
        // (it may hold "://" in a value such as next=https://…).
        if (text.StartsWith('?'))
        {
            text = text[1..];
        }
        else if (text.StartsWith('/') || UrlStart.IsMatch(text))
        {
            var q = text.IndexOf('?');
            text = q >= 0 ? text[(q + 1)..] : string.Empty;
        }

        string? code = null, provider = null, intent = null, error = null;
        foreach (var pair in text.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var eq = pair.IndexOf('=');
            var key = Decode(eq < 0 ? pair : pair[..eq]);
            var value = eq < 0 ? string.Empty : Decode(pair[(eq + 1)..]);
            if (value.Length == 0) continue;
            switch (key)
            {
                case "code": code ??= value; break;
                case "provider": provider ??= value; break;
                case "intent": intent ??= value; break;
                case "error": error ??= value; break;
            }
        }
        return new NorbixSocialSignInReturn(code, provider, string.Equals(intent, "link", StringComparison.Ordinal), error);
    }

    private static string Decode(string value) => Uri.UnescapeDataString(value.Replace('+', ' '));

    private static readonly System.Text.RegularExpressions.Regex UrlStart =
        new("^[A-Za-z][A-Za-z0-9+.-]*://", System.Text.RegularExpressions.RegexOptions.CultureInvariant);
}
