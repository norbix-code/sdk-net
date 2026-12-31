using Norbix.Sdk.Transport;
using Norbix.Sdk.Types;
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
    ///   <item><description><c>error=merge_required&amp;ticket=…</c> → <see cref="NorbixSocialSignInResult.MergeRequired"/> (and <c>Error</c> <c>merge_required</c>); no call. The person already has a password account with this e-mail: ask for that password once and call <see cref="MergeSocialSignInAsync"/> with the ticket and the verifier it carries;</description></item>
    ///   <item><description>another <c>error=…</c> → <see cref="NorbixSocialSignInResult.Error"/> (<c>access_denied</c>, <c>email_in_use</c>, <c>state_mismatch</c>, …); no call;</description></item>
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
        if (back.IsMergeRequired)
        {
            // Keep the verifier: the merge call must send the one the start used.
            return new NorbixSocialSignInResult(name, null, null, back.Error)
            {
                MergeRequired = new NorbixSocialMergeRequired(name, back.Ticket!, back.Email, null, null, NullIfEmpty(codeVerifier)),
            };
        }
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

    /// <summary>
    /// The merge step of a social sign-in. A person who signed up with e-mail
    /// and password (in a project that does not verify e-mails) and then signs
    /// in with Google, Apple, Facebook or GitHub on the same address gets
    /// <c>merge_required</c> instead of a token: on the return page as
    /// <c>?error=merge_required&amp;ticket=…</c> (<see cref="CompleteSocialSignInAsync"/>
    /// → <see cref="NorbixSocialSignInResult.MergeRequired"/>), from
    /// <see cref="SignInWithIdTokenAsync"/> or the exchange as a 409
    /// <see cref="NorbixException"/> <c>CM-ERRORS-MEMBERSHIP-068</c>
    /// (<see cref="NorbixSocialMergeRequired.FromError"/>). Ask for the existing
    /// account's password once and call this:
    /// <c>POST /{version}/membership/auth/social/{provider}/merge</c>, sent with
    /// no <c>Authorization</c> header. The e-mail is verified, the provider is
    /// linked and the answer is the same token as the exchange gives.
    /// Refused: <c>CM-ERRORS-MEMBERSHIP-069</c> (401, wrong password;
    /// <c>Errors[0].Context["AttemptsLeft"]</c> counts down from 4 — see
    /// <see cref="NorbixSocialMergeRequired.AttemptsLeftOf"/>; at 0 the ticket is
    /// spent), <c>-070</c> (400, the ticket is unknown, used up, expired, of
    /// another provider, or the verifier is wrong or missing — start the
    /// sign-in again), <c>-054</c> (400, <c>account_locked</c> or
    /// <c>user_blocked</c>), <c>-065</c> (400, bad <paramref name="mode"/>).
    /// An older gateway answers 404 and still says <c>email_in_use</c>.
    /// </summary>
    /// <param name="provider"><c>google</c>, <c>apple</c>, <c>facebook</c> or <c>github</c>: the provider the <c>merge_required</c> answer named.</param>
    /// <param name="ticket">The ticket of the <c>merge_required</c> answer (<see cref="NorbixSocialMergeRequired.Ticket"/>). Short-lived; five password tries.</param>
    /// <param name="password">The password of the existing account.</param>
    /// <param name="codeVerifier">The PKCE verifier of the web start (<see cref="NorbixSocialMergeRequired.CodeVerifier"/>); required when the start had a challenge. Null for a native ID-token sign-in.</param>
    /// <param name="mode"><c>token</c> (default), <c>session</c> or <c>browserSession</c>, as on the exchange.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    public Task<SocialSignInTokenResponse?> MergeSocialSignInAsync(
        string provider,
        string ticket,
        string password,
        string? codeVerifier = null,
        string? mode = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(provider);
        ArgumentException.ThrowIfNullOrEmpty(ticket);
        ArgumentException.ThrowIfNullOrEmpty(password);

        return Membership.MergeSocialSignInAsync(
            new MergeSocialSignInRequest
            {
                Provider = provider,
                Ticket = ticket,
                Password = password,
                CodeVerifier = NullIfEmpty(codeVerifier),
                Mode = NullIfEmpty(mode),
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

    /// <summary>
    /// Set when the return said <c>error=merge_required</c> with a ticket
    /// (<see cref="Error"/> is <c>merge_required</c> too): the person has a
    /// password account with the same e-mail. Ask for that password once and
    /// call <see cref="NorbixApiClient.MergeSocialSignInAsync"/> with
    /// <see cref="NorbixSocialMergeRequired.Ticket"/> and
    /// <see cref="NorbixSocialMergeRequired.CodeVerifier"/>. Null otherwise.
    /// </summary>
    public NorbixSocialMergeRequired? MergeRequired { get; init; }

    /// <summary>True when <see cref="MergeRequired"/> is set.</summary>
    public bool IsMergeRequired => MergeRequired is not null;
}

/// <summary>
/// A <c>merge_required</c> answer of a social sign-in: the e-mail the provider
/// vouches for already belongs to a password account of this project. The
/// merge step (<see cref="NorbixApiClient.MergeSocialSignInAsync"/>) takes
/// <see cref="Ticket"/>, the existing password and <see cref="CodeVerifier"/>.
/// </summary>
/// <param name="Provider">google, apple, facebook or github.</param>
/// <param name="Ticket">The short-lived merge ticket (five password tries).</param>
/// <param name="Email">The account's e-mail, masked (<c>o***@example.com</c>); to show, not to send.</param>
/// <param name="Message">The gateway's words (a JSON answer only; null from a return page).</param>
/// <param name="NextStep">What the gateway says to do next (a JSON answer only; null from a return page).</param>
/// <param name="CodeVerifier">The PKCE verifier of the web start, kept for the merge call. Null for a native sign-in.</param>
public sealed record NorbixSocialMergeRequired(
    string? Provider,
    string Ticket,
    string? Email,
    string? Message,
    string? NextStep,
    string? CodeVerifier)
{
    /// <summary>The gateway error code of a <c>merge_required</c> answer (HTTP 409).</summary>
    public const string ErrorCode = NorbixErrorCodes.SocialMergeRequired;

    /// <summary>
    /// Reads a <c>merge_required</c> answer out of a failed
    /// <see cref="NorbixApiClient.SignInWithIdTokenAsync"/> or exchange:
    /// a <see cref="NorbixException"/> with an error <c>CM-ERRORS-MEMBERSHIP-068</c>
    /// whose <c>Context</c> carries <c>Reason</c> <c>merge_required</c> and the
    /// <c>Ticket</c>. Null for any other error (and for null).
    /// <see cref="CodeVerifier"/> is <paramref name="codeVerifier"/> (null for a
    /// native sign-in, which has none).
    /// </summary>
    public static NorbixSocialMergeRequired? FromError(Exception? error, string? codeVerifier = null)
    {
        if (error is not NorbixException failure) return null;
        foreach (var item in failure.FieldErrors)
        {
            if (!string.Equals(item.ErrorCode, ErrorCode, StringComparison.Ordinal)) continue;
            var reason = ContextValue(item, "Reason");
            var ticket = ContextValue(item, "Ticket");
            if (ticket is null || (reason is not null && reason != "merge_required")) continue;
            return new NorbixSocialMergeRequired(
                ContextValue(item, "Provider"),
                ticket,
                ContextValue(item, "Email"),
                string.IsNullOrEmpty(item.Message) ? failure.Message : item.Message,
                ContextValue(item, "NextStep"),
                string.IsNullOrEmpty(codeVerifier) ? null : codeVerifier);
        }
        return null;
    }

    /// <summary>
    /// The password tries left after a refused merge (<c>CM-ERRORS-MEMBERSHIP-069</c>,
    /// HTTP 401, <c>Context["AttemptsLeft"]</c>: 4 … 0; at 0 the ticket is
    /// spent and the sign-in starts again). Null when <paramref name="error"/> is
    /// not a wrong-password answer of the merge step.
    /// </summary>
    public static int? AttemptsLeftOf(Exception? error)
    {
        if (error is not NorbixException failure) return null;
        foreach (var item in failure.FieldErrors)
        {
            if (!string.Equals(item.ErrorCode, NorbixErrorCodes.SocialMergeWrongPassword, StringComparison.Ordinal)) continue;
            return int.TryParse(ContextValue(item, "AttemptsLeft"), out var left) ? left : null;
        }
        return null;
    }

    private static string? ContextValue(ResponseError item, string key)
    {
        if (item.Context is null) return null;
        if (item.Context.TryGetValue(key, out var exact)) return string.IsNullOrEmpty(exact) ? null : exact;
        foreach (var pair in item.Context)
        {
            if (string.Equals(pair.Key, key, StringComparison.OrdinalIgnoreCase))
            {
                return string.IsNullOrEmpty(pair.Value) ? null : pair.Value;
            }
        }
        return null;
    }
}

/// <summary>What the gateway put on the return URL of a social sign-in or a link.</summary>
/// <param name="Code">The one-time code (2 minutes, once).</param>
/// <param name="Provider">google, apple, …</param>
/// <param name="IsLink">True for <c>intent=link</c> (a link identity return).</param>
/// <param name="Error">The error value, when the sign-in did not finish.</param>
public sealed record NorbixSocialSignInReturn(string? Code, string? Provider, bool IsLink, string? Error)
{
    /// <summary>The merge ticket of an <c>error=merge_required</c> return; null otherwise.</summary>
    public string? Ticket { get; init; }

    /// <summary>The masked e-mail (<c>o***@example.com</c>) of an <c>error=merge_required</c> return; null otherwise.</summary>
    public string? Email { get; init; }

    /// <summary>True for <c>error=merge_required</c> with a <c>ticket</c>: the merge step is next.</summary>
    public bool IsMergeRequired => Error == "merge_required" && Ticket is not null;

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

        string? code = null, provider = null, intent = null, error = null, ticket = null, email = null;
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
                case "ticket": ticket ??= value; break;
                case "email": email ??= value; break;
            }
        }
        // ticket and email belong to a merge_required return only.
        var merge = error == "merge_required";
        return new NorbixSocialSignInReturn(code, provider, string.Equals(intent, "link", StringComparison.Ordinal), error)
        {
            Ticket = merge ? ticket : null,
            Email = merge ? email : null,
        };
    }

    private static string Decode(string value) => Uri.UnescapeDataString(value.Replace('+', ' '));

    private static readonly System.Text.RegularExpressions.Regex UrlStart =
        new("^[A-Za-z][A-Za-z0-9+.-]*://", System.Text.RegularExpressions.RegexOptions.CultureInvariant);
}
