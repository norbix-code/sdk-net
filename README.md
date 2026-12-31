# Norbix .NET SDK

[![CI](https://github.com/norbix-code/sdk-net/actions/workflows/ci.yml/badge.svg)](https://github.com/norbix-code/sdk-net/actions/workflows/ci.yml)
[![NuGet](https://img.shields.io/nuget/v/Norbix.Api.svg?logo=nuget)](https://www.nuget.org/packages/Norbix.Api)
[![NuGet](https://img.shields.io/nuget/v/Norbix.Hub.svg?logo=nuget)](https://www.nuget.org/packages/Norbix.Hub)
[![License](https://img.shields.io/nuget/l/Norbix.Api.svg)](./LICENSE)

Official .NET SDK for [Norbix](https://norbix.ai). There are **two packages**:

- **`Norbix.Api`**: project-scoped data (collections, users)
- **`Norbix.Hub`**: project/account configuration (schemas, integrations, team, billing)

Each package exposes the same ergonomic surface (e.g. `client.Database`, `client.Membership`) but targets only its gateway (API or Hub). Targets .NET 10.

The client is **`NorbixApiClient`** in `Norbix.Api` and **`NorbixHubClient`** in `Norbix.Hub`. `NorbixClientOptions`, `NorbixException` and the login types are shared, so one project can reference both packages.

## Install

```bash
dotnet add package Norbix.Api
```

Or install Hub only:

```bash
dotnet add package Norbix.Hub
```

## Quickstart

### API package (`Norbix.Api`)

```csharp
using Norbix.Sdk;
using Norbix.Sdk.Types.Api;

// Service mode — long-lived API key
using var client = new NorbixApiClient(new NorbixClientOptions
{
    ApiKey = "<api_key>",
    ProjectId = "proj_123",
});

await client.Database.FindAsync(new FindRequest { CollectionName = "orders" });
```

```csharp
// User mode — exchange credentials for a JWT
using var client = new NorbixApiClient(new NorbixClientOptions
{
    ProjectId = "proj_123",
});

var login = await client.LoginAsync(new()
{
    UserName = "alice@team.io",
    Password = "secret",
});
// Signed in, but the password breaks the project's current password rules:
// send the user to change it.
if (login.PasswordChangeRequired) { /* show your change-password screen */ }

await client.Database.FindAsync(new FindRequest { CollectionName = "orders" }); // acts as Alice
```

### Hub package (`Norbix.Hub`)

```csharp
using Norbix.Sdk;
using Norbix.Sdk.Types.Hub;

using var client = new NorbixHubClient(new NorbixClientOptions
{
    ApiKey = "<api_key>",
    ProjectId = "proj_123",
    AccountId = "acc_456", // only required for account-scoped Hub endpoints
});

await client.Database.GetDatabaseSchemasAsync(new GetDatabaseSchemas());
```

### Both packages in one project

```csharp
using Norbix.Sdk;

var options = new NorbixClientOptions("<api_key>", "proj_123");

using var api = new NorbixApiClient(options); // project data
using var hub = new NorbixHubClient(options); // project configuration
```

## Authentication

| Mode | When to use | How |
| --- | --- | --- |
| **API key** | Server-to-server, scripts, scheduled jobs | `ApiKey = "..."` or `NORBIX_API_KEY` |
| **JWT bearer** | Logged-in user session | `BearerToken = "..."`, `NORBIX_BEARER_TOKEN`, or `await client.LoginAsync(...)` |

Both are sent as `Authorization: Bearer <token>`. If both are set, JWT wins. With neither set the SDK throws `NORBIX_NOT_AUTHENTICATED` on the first call.

```csharp
var asUser = client.WithBearerToken(userToken);
var asService = client.WithoutBearerToken(); // falls back to ApiKey if configured
var forOtherProject = client.WithScope("proj_456");
```

### Sessions

A project user's sign-in lasts **12 hours**, sliding: every call keeps it alive. With `RememberMe = true` it lasts **30 days**, sliding. It never lasts more than **90 days** from the sign-in; after that the user signs in again. `LoginAsync` always sends `RememberMe` (`false` when you leave it empty).

When less than half of the window is left, the gateway answers with a fresh JWT in the `norbix-session-token` header. The client then uses it in place of its `BearerToken` and calls `OnSessionToken`, so your app can save it:

```csharp
var session = await client.LoginAsync(new() { UserName = "alice", Password = "secret", RememberMe = true });

using var asUser = new NorbixApiClient(new NorbixClientOptions
{
    ProjectId = "proj_123",
    BearerToken = session.BearerToken,
    OnSessionToken = token => tokenStore.Save(token), // keep it short; an exception is logged, not thrown
});
```

The swap happens only when the call sent the client's own `BearerToken`. A call made with an API key, or with no token, never swaps, and an empty header is ignored. The swap changes only the client that made the call: a client made with `WithEnv`, `WithRegion`, `WithScope` or `WithLanguage` has its own copy of the token. Save the token from `OnSessionToken` and build later clients from the saved one.

### Social sign-in

Project users can sign in with Google, Apple, Microsoft, GitHub, Facebook, X or Okta. The project's enabled providers are in the public config (`GetPublicProjectConfigAsync` → `Auth.SocialSignIn`: `Provider`, `DisplayName`, `StartPath`, `StartUrl`, `CallbackUrl`).

How it runs: the browser goes to the **start URL** on the project's own API host (`https://pr-<32 hex>.api.norbix.ai/v3/membership/auth/social/<provider>?projectId=…`), the gateway sends it to the provider, the provider sends it back to the gateway's callback, and the gateway sends it to **your return page** with `?code=…&provider=…` (or `?error=…`). Your server trades the code for a token with one call. The code lasts 2 minutes and works once.

#### Web app with a server (ASP.NET Core, MVC, Razor Pages)

The pair `BeginSocialSignIn` / `CompleteSocialSignInAsync` does the whole job with PKCE:

```csharp
// Needs builder.Services.AddSession() / app.UseSession(); NorbixApiClient comes from AddNorbixApi.
// GET /login/google — send the browser to the start URL, keep the verifier in the session.
app.MapGet("/login/{provider}", (string provider, HttpContext http, NorbixApiClient norbix) =>
{
    var start = norbix.BeginSocialSignIn(provider, returnUrl: "https://app.example.com/oauth/callback");
    http.Session.SetString("norbix_pkce", start.CodeVerifier);   // server-side; never in a URL
    return Results.Redirect(start.Url);
});

// GET /oauth/callback — the return page: trade the code.
app.MapGet("/oauth/callback", async (HttpContext http, NorbixApiClient norbix) =>
{
    var verifier = http.Session.GetString("norbix_pkce");
    http.Session.Remove("norbix_pkce");
    var result = await norbix.CompleteSocialSignInAsync(http.Request.QueryString.Value ?? "", verifier);
    if (result.Error is not null) return Results.Redirect("/login?error=" + Uri.EscapeDataString(result.Error));
    // result.Token: BearerToken (14 days, no refresh token), UserId, DisplayName, ExpiresAt.
    // Put it in your own session or an HttpOnly cookie; call Norbix as the user with norbix.WithBearerToken(...).
    return Results.Redirect("/");
});
```

- `BeginSocialSignIn(provider, returnUrl)` → `{ Url, CodeVerifier }`. The URL carries the project id, a non-PROD env (`WithEnv`), `returnUrl` and the PKCE `codeChallenge`. There are no OAuth modes: where the user lands is only `returnUrl`.
- `CompleteSocialSignInAsync(returnUrlOrQuery, codeVerifier, provider?)` reads `code`, `provider`, `intent`, `error` (and a merge `ticket`) from the return URL (or only its query) and gives a `NorbixSocialSignInResult` with exactly one of: `Token` (signed in), `Error` (no call made), or `LinkCode` (an `intent=link` return; no call made — finish it with `LinkIdentityAsync`, below). An `error=merge_required` return also sets `MergeRequired` (see [The merge step](#the-merge-step)). No code and no error is `Error = "no_code"`. A refused exchange throws `NorbixException` (codes below).
- `returnUrl` must be absolute `https` (`http` only on `localhost`) with its origin in the project's allowed origins (CORS), or exactly one of the project's **app return addresses** (Membership → App return addresses in Cloud, or `Hub.Membership.UpdateAppReturnUrlsAsync`; e.g. `myapp://auth/callback`). Without `returnUrl` the gateway comes back to the environment's Admin Portal `/oauth/callback`. A refused `returnUrl` sends the browser to the portal's `/oauth/callback` with `error=return_url_not_allowed` (JSON `-052` when there is no portal).
- Keep the verifier on the server (the session). The start is also tied to the browser by a short `HttpOnly` cookie, so the return must come back in the same browser.
- The building blocks are still public: `SocialSignInUrl(provider, returnUrl, codeChallenge)`, `NorbixPkce.Create()` (`{ CodeVerifier, CodeChallenge }`, S256) and `Membership.ExchangeSocialSignInCodeAsync`. `NorbixSocialSignInReturn.Parse(url)` only reads a return URL.
- A plain link works too: `StartUrl` from the public config plus `&returnUrl=…` (no PKCE). Then call `CompleteSocialSignInAsync(query, codeVerifier: null)`: a code started without a challenge must be exchanged without a verifier.
- The exchange sends no `Authorization` header, even when the client has a key or a JWT: the gateway refuses an old token on any route, and the exchange is how a user signs in again.

#### Native apps: sign in with a provider ID token

A phone app signs in with the provider's own SDK (Sign in with Apple, Google Sign-In / Credential Manager, Facebook, Microsoft, Okta) and gets an ID token. When the app sends that token to **your server**, the server calls `SignInWithIdTokenAsync`. Norbix checks the token's signature, issuer, audience (your app), expiry and nonce, uses it once, and answers the same token as the code exchange:

```csharp
// Before the phone asks the provider (on the server, or on the phone itself):
var nonce = NorbixNonce.Create();   // nonce.RawNonce → back to Norbix (and to Google); nonce.HashedNonce → Apple's request.nonce

// POST /auth/native — the phone posts the provider's token (and Apple's first-time name) here.
app.MapPost("/auth/native", async (NativeSignIn body, NorbixApiClient norbix) =>
{
    var token = await norbix.SignInWithIdTokenAsync(
        body.Provider, body.IdToken, rawNonce: body.RawNonce,
        givenName: body.GivenName, familyName: body.FamilyName);   // Apple only, first sign-in only
    // token.BearerToken, token.UserId, token.DisplayName, token.ExpiresAt
    return Results.Ok(new { token!.UserId });
});
```

- Providers: `google`, `apple`, `microsoft`, `okta`, `facebook`. GitHub and X have no ID token: use the browser way (`BeginSocialSignIn` with an app return address).
- `rawNonce` is required when the token carries a nonce. Pass `NorbixNonce.Hash(raw)` (lower-case SHA-256 hex) to Apple and the raw value to Google. A token with a nonce works once.
- Facebook on Android: `SignInWithIdTokenAsync("facebook", idToken: null, accessToken: fbAccessToken)`.
- Google: the token's audience may be the web client id or one of the integration's `NativeClientIds` (the iOS / Android OAuth client ids, saved on `GoogleMembershipIntegrationRequest`).
- The call sends no `Authorization` header. The generated `Membership.SignInWithSocialIdTokenAsync(new SignInWithSocialIdTokenRequest { … })` is the same route.
- Refused (`NorbixException`): `CM-ERRORS-MEMBERSHIP-063` (token refused, `context.Reason`), `-049` (provider not offered), `-054` (refused: `email_in_use`, `invite_only`, …).

#### The merge step

A person signs up with e-mail and password in a project that does not verify e-mails, then presses "Continue with Google" with the same e-mail. The gateway does not open a second account and does not refuse with `email_in_use` any more: it answers **`merge_required`** with a short-lived ticket. Ask for the existing account's password once and call `MergeSocialSignInAsync`; the e-mail is verified, the provider is linked and the answer is the same token as the exchange gives.

```csharp
// Web (the return page): CompleteSocialSignInAsync gives MergeRequired instead of a token.
var result = await norbix.CompleteSocialSignInAsync(http.Request.QueryString.Value ?? "", verifier);
if (result.IsMergeRequired)
{
    var merge = result.MergeRequired!;              // Provider, Ticket, Email (masked: o***@example.com), CodeVerifier (kept for you)
    http.Session.SetString("norbix_merge", JsonSerializer.Serialize(merge));
    return Results.Redirect("/login/merge");        // a page that says "Enter the password of {merge.Email} to connect {merge.Provider}"
}

// POST /login/merge — the password form (the password travels in the form body, never in a URL).
app.MapPost("/login/merge", async (HttpContext http, NorbixApiClient norbix) =>
{
    var password = (await http.Request.ReadFormAsync())["password"].ToString();
    var merge = JsonSerializer.Deserialize<NorbixSocialMergeRequired>(http.Session.GetString("norbix_merge")!)!;
    try
    {
        var token = await norbix.MergeSocialSignInAsync(merge.Provider!, merge.Ticket, password, merge.CodeVerifier);
        http.Session.Remove("norbix_merge");
        // token.BearerToken, token.UserId … — signed in, e-mail verified, Google linked.
        return Results.Redirect("/");
    }
    catch (NorbixException ex) when (NorbixSocialMergeRequired.AttemptsLeftOf(ex) is { } left && left > 0)
    {
        return Results.Redirect($"/login/merge?error=wrong_password&left={left}");   // same ticket, try again
    }
    catch (NorbixException ex) when (ex.ErrorCode is NorbixErrorCodes.SocialMergeWrongPassword or NorbixErrorCodes.SocialMergeTicketInvalid)
    {
        http.Session.Remove("norbix_merge");
        return Results.Redirect("/login?error=start_again");   // the ticket is spent or expired: start the sign-in again
    }
});

// Native (your server took the phone's ID token): the 409 carries the ticket.
try { token = await norbix.SignInWithIdTokenAsync(provider, idToken, rawNonce: nonce); }
catch (NorbixException ex) when (NorbixSocialMergeRequired.FromError(ex) is { } merge)
{
    // merge.Ticket, merge.Email, merge.Message, merge.NextStep — ask the phone for the password, then:
    token = await norbix.MergeSocialSignInAsync(merge.Provider!, merge.Ticket, password);   // no codeVerifier for a native sign-in
}
```

- `MergeSocialSignInAsync(provider, ticket, password, codeVerifier?, mode?)` → `POST /{version}/membership/auth/social/{provider}/merge`, no `Authorization` header, same `SocialSignInTokenResponse` as the exchange. `codeVerifier` is the PKCE verifier of the web start (required when the start had a challenge; `MergeRequired.CodeVerifier` keeps it for you); leave it out for a native sign-in. `mode` is `token` (default), `session` or `browserSession`, as on the exchange. The generated `Membership.MergeSocialSignInAsync(new MergeSocialSignInRequest { … })` is the same route.
- Where `merge_required` shows up: the return page as `?error=merge_required&provider=google&ticket=…&email=o%2A%2A%2A%40example.com` (no code) → `NorbixSocialSignInReturn.Parse(...).IsMergeRequired` / `CompleteSocialSignInAsync(...).MergeRequired`; the ID-token call and the exchange as HTTP 409 `CM-ERRORS-MEMBERSHIP-068` with `context.Reason = merge_required`, `Ticket`, `Provider`, `Email`, `NextStep` → `NorbixSocialMergeRequired.FromError(ex, codeVerifier?)` (null for any other error).
- Refused merge (`NorbixException`): `CM-ERRORS-MEMBERSHIP-069` (401, wrong password; `context.AttemptsLeft` counts down from 4 — `NorbixSocialMergeRequired.AttemptsLeftOf(ex)`; five tries per ticket, each also counts toward the account's own lockout; at 0 the ticket is spent), `-070` (400, `ticket_invalid`: unknown, used up, expired, another provider, or a wrong or missing `codeVerifier` — then the ticket is spent; start the sign-in again), `-054` (400, `account_locked` or `user_blocked`), `-065` (400, bad `mode`; the ticket is not touched). The codes are `NorbixErrorCodes.SocialMergeRequired`, `SocialMergeWrongPassword`, `SocialMergeTicketInvalid`.
- Providers: `google`, `apple`, `facebook`, `github`. An older gateway does not know the route (404) and still answers `email_in_use`.

#### The redirect URI to register at the provider

Register the callback Norbix shows, not your return page, in the provider's console (Google: "Authorized redirect URIs"; Apple: the Services ID "Return URLs", plus that host under "Domains and Subdomains"). When the environment has an Admin Portal address, it is the portal's `https://<portal>/auth/social/<provider>/callback`; otherwise the project host:

```
https://pr-<32 hex>.api.norbix.ai/v3/membership/auth/social/<provider>/callback/<projectId>/<ENV>
```

One per environment that signs users in (`PROD`, `TEST`, …). Read it, ready to copy, from Cloud (each integration), from the Hub (`GetMembershipIntegrationAsync` → `Item.CallbackUrl`, `MembershipIntegrationDto.CallbackUrl`) or from the public config (`Auth.SocialSignIn[].CallbackUrl`). An environment with no integration of its own uses the PROD one, so the PROD OAuth client must also register that environment's URI.

#### Errors

On the return page (`error=`): `access_denied` (or another provider error), `merge_required` (with `ticket` and a masked `email`; see [The merge step](#the-merge-step)), `email_in_use`, `invite_only`, `user_blocked`, `state_mismatch` (the return came back in another browser, or the cookie was lost), `return_url_not_allowed`, `provider_not_available`, `integration_not_configured`, `provider_error`, `account_not_ready`, `no_users_database`, `sign_in_refused`, `no_code`.

At the start (JSON, the browser shows it): `CM-ERRORS-MEMBERSHIP-052` (`returnUrl` refused, or none sent, and the environment has no Admin Portal), `-059` (the challenge is not a 43-character S256).

From the exchange (`NorbixException`): `CM-ERRORS-MEMBERSHIP-051` (code used, expired or unknown), `-058` (PKCE: `context.Reason` `verifier_missing`, `verifier_wrong` or `challenge_missing`; the code is used up — start again), `-068` (409, `merge_required`: a password account has the e-mail — the merge step). From the merge: `-069` (401, wrong password, `context.AttemptsLeft`), `-070` (400, ticket invalid). From the link: `-055` (409, the provider account belongs to another user), `-056` (403, not yourself).

#### Link another provider to the signed-in user

```csharp
var linkPkce = NorbixPkce.Create();
var start = await asUser.Membership.StartLinkIdentityAsync(new StartLinkIdentityRequest
    { UserId = "usr_…", Provider = "github", ReturnUrl = "https://app.example.com/settings", CodeChallenge = linkPkce.CodeChallenge });
// send the browser to start.AuthorizeUrl; it comes back with ?code=…&provider=github&intent=link
var back = await asUser.CompleteSocialSignInAsync(returnUrl, linkPkce.CodeVerifier); // back.LinkCode, no call
await asUser.Membership.LinkIdentityAsync(
    new LinkIdentityRequest { UserId = "usr_…", Code = back.LinkCode!, CodeVerifier = linkPkce.CodeVerifier });
```

#### Phone apps without a server of their own

This SDK is for servers. An iOS, Android, React Native or Flutter app that talks to Norbix directly uses its own Norbix mobile SDK: the provider's native sign-in plus the ID-token call (above), or the system browser auth session with `returnUrl` set to an app return address such as `myapp://auth/callback`.

### Sign-up and the marketing choice

Every sign-up request (`SaveEmailUser`, `SaveUserNameUser`, `SavePhoneUser`, `SaveGuestUser` and the `*WithPermissions` ones) and `FinishInvitationRequest` take `MarketingOptIn`: `true` = the person agreed to news and offers. Leave it out and the person starts with marketing off. Transactional e-mails always go. A Hub user import row (`ImportUserRowDto`) takes the same field.

```csharp
await client.Membership.SaveEmailUserAsync(new SaveEmailUser
{
    Email = "ada@example.com",
    Password = password,
    MarketingOptIn = newsletterCheckbox.Checked, // the box on your sign-up form
});
```

### E-mail address verification

A project can ask users who sign up with an e-mail and a password to confirm their address. Norbix sends a link to the project's "confirm your e-mail" page (Hub setting `UserVerificationCallback`) with `#token=…` after it; that page confirms the token. Both calls are public: no API key or user token is needed, and none is demanded.

```csharp
// The confirm page: the token is the part after #token= in the link.
var verified = await client.Membership.VerifyEmailAddressAsync(
    new VerifyEmailAddressRequest { Token = token });
// verified.AuthId, verified.VerifiedAtUtc

// "Send the link again" — always answers OK, so it never tells whether the address exists.
await client.Membership.ResendEmailAddressVerificationAsync(
    new ResendEmailAddressVerificationRequest { Email = "ada@example.com" });

// While the project requires a verified address (Hub setting `RequireEmailVerification`),
// a password sign-in of an unverified user is refused: HTTP 401, CM-ERRORS-MEMBERSHIP-USERS-052.
try
{
    await client.LoginAsync(new() { UserName = "ada@example.com", Password = password });
}
catch (NorbixException ex) when (ex.IsEmailNotVerified)
{
    // show "check your inbox" and offer ResendEmailAddressVerificationAsync
}
```

- `NorbixErrorCodes.EmailNotVerified` is `"CM-ERRORS-MEMBERSHIP-USERS-052"`; `NorbixErrorCodes.IsEmailNotVerified(exception)` is the same test for any `Exception`.
- `VerifyEmailAddressAsync` refusals: `CM-ERRORS-MEMBERSHIP-USERS-051` (the link is invalid, expired, already used or replaced by a newer one) and `-049` (the link belongs to another environment).
- `DatabaseIntegrationId` is optional on both requests; the default is the request environment's default integration.

### Sign-in code

A project can ask every password sign-in for a 6-digit code sent to the login's e-mail address (project setting `RequireSignInEmailCode`). There are no extra routes. The first `LoginAsync` call (right password, no code) throws `NorbixSignInCodeException` with `Kind = CodeNeeded`: nobody is signed in, a code is in the mailbox, and `SentTo` is the masked address to show. Send the same user name and password again with `SignInCode`. The same call without a code sends a new one (nothing new is sent within 30 seconds). A login with no e-mail address is not asked. The SDK never keeps the password: hold it in memory only while the code screen is open.

```csharp
try
{
    await client.LoginAsync(new() { UserName = "tom.baker@bookclub.example", Password = password });
}
catch (NorbixSignInCodeException ex) when (ex.Kind == NorbixSignInCodeKind.CodeNeeded)
{
    ShowCodeScreen(ex.SentTo); // "to•••@bookclub.example"
}

// later, with the code the user typed:
var session = await client.LoginAsync(new()
{
    UserName = "tom.baker@bookclub.example",
    Password = password,
    SignInCode = "123456",
});
```

| `Kind` | gateway code (HTTP 401) | what to do |
| --- | --- | --- |
| `CodeNeeded` | `CM-ERRORS-MEMBERSHIP-USERS-055` | ask for the code; `Method` is `EmailCode`, `SentTo` the masked address |
| `WrongCode` | `…-056` | wrong, used or older than 10 minutes: let the user type again or ask for a new code |
| `Locked` | `…-057` | five wrong codes: code sign-in is locked for 30 minutes |
| `TooManyCodes` | `…-058` | five codes sent within 30 minutes: wait before asking for another |
| `CannotSend` | `…-059` | the project cannot send the e-mail right now |

- `NorbixSignInCodeException` is a `NorbixException`, so an older `catch (NorbixException)` keeps working; `StatusCode` is 401 and `Code` is the gateway code.
- The five codes are constants: `NorbixErrorCodes.SignInCodeNeeded`, `SignInCodeWrong`, `SignInCodeLocked`, `SignInCodeTooMany`, `SignInCodeCannotSend`. `NorbixErrorCodes.IsSignInCode(exception)` is the same test for any `Exception`.
- `SignInCode` is sent as `meta.signInCode`, next to anything you put in `Meta`. Without a code the request is the same as before.
- Switch it on in the Hub (`Norbix.Hub`): `await hub.Membership.UpdateAuthorizationSettingsAsync(new() { Setting = "RequireSignInEmailCode", RequireSignInEmailCode = true });`. It is read back as `RequireSignInEmailCode` on the authorization settings. Saving is refused with `CM-ERRORS-MEMBERSHIP-USERS-060` when an environment has no default e-mail integration or e-mail + password sign-in is off.

## Configuration from Environment

Any field you do not set on `NorbixClientOptions` is read from environment variables.

```bash
NORBIX_API_KEY=sk_live_...
NORBIX_PROJECT_ID=proj_123
NORBIX_ACCOUNT_ID=acc_456            # optional
NORBIX_REGION=nb-eu-germany          # optional — no default region (see "Regions")
NORBIX_LANGUAGE=lt                   # optional — sent as Accept-Language (see "Language")
NORBIX_API_URL=https://api.norbix.ai
NORBIX_HUB_URL=https://hub.norbix.ai
NORBIX_API_VERSION=v3
NORBIX_HUB_VERSION=v3
NORBIX_TIMEOUT_MS=30000
```

```csharp
using var client = new NorbixApiClient(); // reads everything from env
```

The SDK does not load `.env` files itself. Load them in your app bootstrap or deployment environment before constructing the client.

You can also override gateways for a custom domain or a local deployment:

```csharp
var client = new NorbixApiClient(new NorbixClientOptions
{
    ProjectId = "proj_123",
    ApiKey = "<api_key>",
    ApiBaseUrl = "https://api.norbix.isidos.lt",  // or "http://localhost:5000"
    HubBaseUrl = "https://hub.norbix.isidos.lt",  // or "http://localhost:5001"
});
```

## Regions

Norbix can run in multiple regions. The SDK resolves the region in this order — unlike other settings there is **no default region**:

1. Per-call override — `client.WithRegion("...")`
2. `Region` on `NorbixClientOptions` (explicit values win over env vars)
3. `NORBIX_REGION` environment variable
4. Unset — no region header is sent and requests stay byte-identical to a region-less SDK

When a region is resolved, every request carries the `nb-region` header.

```csharp
using var client = new NorbixApiClient(new NorbixClientOptions
{
    ApiKey = "<api_key>",
    ProjectId = "proj_123",
    Region = "nb-eu-germany",
});
```

```bash
# or from the environment
NORBIX_REGION=nb-eu-germany
```

```csharp
using var client = new NorbixApiClient(); // picks up NORBIX_REGION
```

`WithRegion(...)` creates a derived client for per-call or per-scope overrides. Like `WithBearerToken` / `WithScope`, the new client shares the underlying `HttpClient`:

```csharp
var eu = client.WithRegion("nb-eu-germany");
var us = client.WithRegion("nb-us-east");   // overrides a region set on options
var unpinned = client.WithRegion(null);     // clears the region — header omitted again
```

### Regional URLs

When a region is resolved **and** the base URL is still the SDK default, the SDK composes the regional endpoint per request:

| Base URL | With `Region = "nb-eu-germany"` |
| --- | --- |
| `https://hub.norbix.ai` (default) | `https://nb-eu-germany.hub.norbix.ai` |
| `https://api.norbix.ai` (default) | The project's own host, with **no** region label — see [Project host](#project-host). Only a project id that is not a Norbix id (a test id like `p1`) gives `https://nb-eu-germany.api.norbix.ai` |
| Custom `HubBaseUrl` | Never rewritten — the `nb-region` header is still sent |
| Custom `ApiBaseUrl` | No region label is added — see [Project host](#project-host) for where calls go; the `nb-region` header is still sent |

A custom Hub URL is never rewritten, and with no region configured the Hub URL does not change at all.

### Discovering regions

The echo endpoint reports the regions a deployment knows about, with their composed per-region endpoints:

```csharp
var echo = await client.Echo.EchoAsync(new Echo());

foreach (var region in echo!.Regions ?? [])
{
    // EchoRegionDto: Code, DisplayName, ApiUrl, HubUrl
    Console.WriteLine($"{region.Code} ({region.DisplayName}) → {region.ApiUrl}");
}
```

With the `Norbix.Hub` package, the account module lists the regions available to your account (no token needed — the sign-up form calls it before there is a session):

```csharp
using Norbix.Sdk.Types.Hub;

var regions = await client.Account.GetAccountRegionsAsync(new GetAccountRegions());
// regions.Items — set of ProjectRegionDto { Id, Name, Continent }
```

### Project regions (`Norbix.Hub`)

A project has a **primary region** (where its main DB / control data live) and optional **additional regions** (where app-data infrastructure may be placed — requires a multi-region deployment). Pass region codes when creating a project, or change them later:

```csharp
// At creation
await client.Account.CreateProjectAsync(new CreateProjectRequest
{
    ProjectName = "my-project",
    Integration = new DatabaseIntegrationRequest { /* ... */ },
    PrimaryRegion = "nb-eu-germany",
    AdditionalRegions = ["nb-us-east"],
});

// Later
await client.Account.UpdateProjectRegionsAsync(new UpdateProjectRegions
{
    ProjectId = "proj_123",
    PrimaryRegion = "nb-eu-germany",
    AdditionalRegions = ["nb-us-east"],
});
```

`ProjectDto` (returned by `client.Account.GetProjectAsync(...)`) exposes the same shape as `PrimaryRegion` / `AdditionalRegions` (`ProjectRegionDto`).

Every other project setting (name, CORS, languages, admin URL, Admin Portal, AI) is on [docs/hub/project.md](./docs/hub/project.md).

## Project host

Every API call of a project goes to the project's own host wherever the API address serves one — on the SDK's default address that is:

```
https://pr-<32 hex>.api.norbix.ai
```

The label is the project id written as hex — `pr_5XvmrTA6JVggZdmEE5bGdm` → `pr-022c4aca9f9e4df787ab0a20c83c44b6`. The SDK builds it locally, with no call; `NorbixProjectHost.Label(projectId)` returns it (or `null` for an id that is not a Norbix project id).

Which address a project's API calls use, from the `ApiBaseUrl` the client has (option, configuration or `NORBIX_API_URL`):

| `ApiBaseUrl` | calls go to |
| --- | --- |
| none (the default), `https://api.norbix.ai`, `https://nb-eu-germany.api.norbix.ai` | `https://pr-<hex>.api.norbix.ai` |
| a template, `https://{projectHostLabel}.api.example.com` | `https://pr-<hex>.api.example.com` |
| a project's host already, `https://pr-<hex>.api.example.com` | the same, with the current project's label |
| anything else (`https://api.example.com`, staging, `localhost`, `http://`) | as given |

An install on its own domain gives its template in `GET /v3/echo` → `apiUrlTemplate` when it serves project hosts; put that as `ApiBaseUrl` (or `NORBIX_API_URL`). Without it the install's plain address is used as given. Scheme, port and path (`/v3`) are kept as written.

`NorbixProjectHost.ApiBaseUrl(baseUrl, projectId)` applies the same rule and returns both addresses; `NorbixProjectHost.LabelPlaceholder` is `{projectHostLabel}`:

```csharp
var (project, shared) = NorbixProjectHost.ApiBaseUrl(
    "https://{projectHostLabel}.api.example.com", "pr_5XvmrTA6JVggZdmEE5bGdm");
// project: https://pr-022c4aca9f9e4df787ab0a20c83c44b6.api.example.com
// shared:  https://api.example.com
```

What changes:

- API calls — data, files, membership, login (`/auth`), notifications, payments, code, logs, echo — go to the project host. The host carries **no region label**, whatever the region is: the project's DNS record already points at its region.
- `WithScope(otherProjectId)` gives a client on the other project's host. The host is computed per request, so it always names the same project as the `norbix-project-id` header.
- The social sign-in link from `SocialSignInUrl(...)` / `BeginSocialSignIn(...)` starts on the project host too: the gateway runs the start and its callback there. (Before 2026-12, it was on the shared host, whose region gate refused a project of another region with `CM-ERRORS-PROJECTS-040`.)

What does not change:

- The `norbix-project-id` header is still sent, and `nb-region` too when a region is set.
- Hub calls (`Norbix.Hub`) stay on `https://hub.norbix.ai`, `https://<region>.hub.norbix.ai` with a region, or your own `HubBaseUrl`.
- A project id that is not a Norbix id (`p1`, `proj_123`) keeps the shared host.

**Firewalls:** if outgoing traffic is restricted by host name, allow `*.api.norbix.ai` (not only `api.norbix.ai`).

## Language

The gateway reads exactly one language input: the standard `Accept-Language` header (q-values are honoured; the project's default language is used when nothing matches). The response says which language it picked in `Content-Language`. The old `cultureCode` request field and the `CultureCode` / `norbix-language` headers are gone — the SDK never sends them.

The SDK resolves the language like the region — there is **no default language**:

1. Per-call override — `client.WithLanguage("...")`
2. `Language` on `NorbixClientOptions` (explicit values win over env vars)
3. `NORBIX_LANGUAGE` environment variable
4. Unset — no `Accept-Language` header is sent and the gateway uses the project default

The value is sent as-is, so a single tag or a full header value both work:

```csharp
var client = new NorbixApiClient(new NorbixClientOptions
{
    ProjectId = "proj_123",
    ApiKey = "<api_key>",
    Language = "lt-LT, en;q=0.8",
});

var lt = client.WithLanguage("lt");      // shares the HttpClient, like WithRegion
var dflt = client.WithLanguage(null);    // clears it — header omitted, project default
```

## Project vs Account Scope

- `ProjectId` is required. The SDK works at project scope by default.
- `AccountId` is optional. When set, account-scoped endpoints become callable. Calling one without `AccountId` throws `NORBIX_ACCOUNT_SCOPE_REQUIRED` before the request leaves your machine.
- Four account calls need no token and no `AccountId`, and are always sent with no `Authorization` header: `CreateAccountAsync` (sign-up), `CreateTeamMemberFromInvitationAsync` (join a team from an invitation), `GetAccountRegionsAsync` and `VerifyAccountAsync`. `VerifyAccountAsync` takes the account id once, in the request (`new VerifyAccount { AccountId = ..., Token = ... }`), and sends it in the query.

## Integration Guides

- [**Using with ASP.NET Core**](./docs/integrations/aspnet-core.md) — register `NorbixApiClient` / `NorbixHubClient`, bind configuration, inject into controllers/services.
- [**Using with Generic Host / DI**](./docs/integrations/di.md) — lifetime patterns, retries (Polly), and advanced options.

## ASP.NET Core / DI

```csharp
// Program.cs
builder.Services.AddNorbixApi(builder.Configuration); // singleton, reads the "Norbix" section

// or configure explicitly
builder.Services.AddNorbixApi(o =>
{
    o.ProjectId = "proj_123";
    o.ApiKey = "<api_key>";
});

// Scoped — for per-request auth (derive with WithBearerToken):
builder.Services.AddNorbixApiScoped(o => o.ProjectId = "proj_123");

// Norbix.Hub has the same helpers: AddNorbixHub, AddNorbixHubScoped.
// Each client reads its own named options, so both can live in one container.
builder.Services.AddNorbixHub(builder.Configuration);
```

```csharp
public sealed class OrdersController(NorbixApiClient norbix) : ControllerBase
{
    [HttpGet]
    public async Task<IActionResult> Index(CancellationToken ct)
    {
        var orders = await norbix.Database.FindAsync(
            new FindRequest { CollectionName = "orders" },
            ct);

        return Ok(orders);
    }
}
```

## Module Reference

The public endpoint surface is generated from gateway DTOs at compile time. The test snapshots in `tests/Norbix.Sdk.Tests/test_results` verify every generated module by sending a request and deserializing a representative response.

### API — project-scoped data (101 endpoints)

| Module | Endpoints | Description |
| --- | ---: | --- |
| `ai` | 18 | End-user AI chat for a signed-in project user: availability, sessions, entries, feedback, attachments, memory, `StartEndUserChatTurnAsync` (answers at once with a turn id; the answer streams on the user's channel `ai-chat:{projectId}:{authId}` — read it with `client.AiChatAsync(authId)`, see [End-user AI chat stream](#end-user-ai-chat-stream)), plus the end-user tools. |
| `code` | 4 | Beta: workflows for a signed-in project user — the waiting inbox (`GetCodeWorkflowWaitingRunsAsync`), `ResumeCodeWorkflowRunAsync`, and the signed resume links (`OpenCodeWorkflowResumeLinkAsync`, `UseCodeWorkflowResumeLinkAsync` — no key needed, the link's token is the key). See [Workflows (beta)](#workflows-beta). |
| `database` | 22 | Collection CRUD (`FindAsync`, `FindOneAsync`, `FindOwnAsync`, insert / update / replace / delete one or many), count, distinct, aggregate, saved aggregate execution (`ExecuteAggregateAsync`), `ChangeResponsibilityAsync`, schema reads, taxonomy and term reads (`FindTermsAsync`, `FindTermsChildrenAsync`, `FindTaxonomyTreeAsync`, `FindTermTreeAsync`, `FindMergedTermTreeAsync`). |
| `echo` | 1 | Smoke-test echo endpoint. |
| `files` | 14 | List, info, signed URL, upload URL + commit, download, delete one / many, public links, a file by its stored id (`GetFileByIdAsync`), and the resized copies Norbix made of a picture (`GetFileCopiesAsync`). |
| `logs` | 1 | `WriteLogsAsync` sends your app's own log entries to the project's logs: 1–100 `WriteLogEntry` per call (`Title` up to 200 characters; optional `Level` `information` / `warning` / `error`, `Message`, `EventCode` stored as `app:<code>`, `CorrelationId`, `Timestamp`, `Meta` up to 20 keys). It answers `Accepted` at once — the entries are queued. Over the project's per-minute quota it throws `NorbixException` with `HttpStatus` 429 and `CM-ERRORS-LOGGING-003`; `RetryAfterSeconds` says how many seconds to wait before sending again (the SDK never resends a POST itself); `CM-ERRORS-LOGGING-002` means the Logs module is off. |
| `membership` | 20 | User CRUD, registration, preferences, roles, and permissions; social sign-in (`ExchangeSocialSignInCodeAsync`, `SignInWithSocialIdTokenAsync`, the merge step `MergeSocialSignInAsync`) and linking a social account (`StartLinkIdentityAsync`, `LinkIdentityAsync`); e-mail address verification (`VerifyEmailAddressAsync`, `ResendEmailAddressVerificationAsync`). `GetUserAiPlanAsync` (`UserId`) reads the AI plan a user gets from their roles. See [Social sign-in](#social-sign-in) and [E-mail address verification](#e-mail-address-verification). |
| `payments` | 4 | Payment orders and checkout: `CreatePaymentOrderAsync`, `GetPaymentOrderAsync`, `GetPaymentOrdersAsync`, `StartPaymentCheckoutAsync`. See [Payment orders and checkout](#payment-orders-and-checkout). |
| `public` | 2 | The project's public config and brand logo / icon, read by the Admin Portal before sign-in with no credentials (`GetPublicProjectConfigAsync`, `GetPublicProjectBrandAssetAsync`). See [docs/hub/project.md](./docs/hub/project.md#public-config-no-sign-in). |

### Hub — project & account configuration (524 endpoints)

| Module | Endpoints | Description |
| --- | ---: | --- |
| `account` | 113 | Account profile, status, projects, regions, team invites, billing, verification; your own account user (`GetMyAccountUserProfileAsync`, `UpdateMyAccountUserPhoneAsync` — the phone "Account users" SMS campaigns send to); the team list (`GetAccountCollaboratorsAsync`: flat `PageSize` / `StartingAfter` / `EndingBefore`, optional `ProjectId`); project AI settings and assistants (`GetProjectAiSettingsAsync`, `UpdateProjectAiSettingsAsync`, `CreateProjectAiAssistantAsync`, `UpdateProjectAiAssistantAsync`, `DeleteProjectAiAssistantAsync`), AI wallet usage (`GetProjectAiUsageAsync`), `CheckProjectLanguagesAsync` (which email, push and SMS templates miss a proposed project language — call it before changing the languages). Managed Service bundles: `GetManagedServiceBundlesAsync` (the three bundles — `Starter`, `Growth`, `Scale` — with the project limit and the monthly and annual price in minor units) and `ChangeManagedServiceBundleAsync` (move to another `Bundle` or `BillingPeriod`; refused with `CM-ERRORS-ACCOUNT-023` when the account has more enabled projects than the new bundle allows); `CreateStripeCheckoutSessionAsync` takes `Bundle` and `BillingPeriod` for Managed Service. Bundle discount codes: `CheckBundleDiscountAsync` (`Code`, optional `Bundle` and `BillingPeriod`; returns the `Discount` — percent or amount off, months, end date — and changes nothing) and `ApplyBundleDiscountAsync` (puts the `Code` on the running bundle subscription); `SetExtraRegionsAsync` (`ExtraRegions`, 0 removes them: how many extra regions the Starter or Growth plan carries; Stripe changes the subscription pro rata and the account follows on Stripe's webhook); `CreateStripeCheckoutSessionAsync` takes `DiscountCode` and `GetAccountStatusAsync` returns the active `Discount`. A refused code is HTTP 400 `CM-ERRORS-ACCOUNT-027` with the reason in `ex.Errors[0].Context["reason"]` (`not_found`, `not_started`, `expired`, `not_for_bundle`, `monthly_only`, `wrong_billing_period`, `already_has_discount`, `already_used`). Trial limits: `GetTrialAvailabilityAsync` (optional `Region` in the query) asks whether a free Managed Service trial can start in a region now, before you open a checkout — `LimitsOn` false means this installation has no trial limits, so start the trial as before; `TrialsOpen` false means the region's trials are full, so offer buy now without a trial (checkout with `WithoutTrial` true) or the waiting list when `WaitlistOpen` is true; `OnWaitlist` says the owner email is already on the list; `Refusal` says why this account's trial was refused after checkout (`CardAlreadyHadTrial`) or is empty. `JoinTrialWaitlistAsync` (`Region`, `Consent` — must be true — and `ConsentVersion`, the consent text shown) puts the account owner's email on the region's waiting list; when a slot frees Norbix emails an invitation link valid a few days. `Status` is `added`, `alreadyListed` or `alreadyCustomer` (an email that already had a trial or pays is never added) and `Message` can be shown as is; errors: `CM-ERRORS-ACCOUNT-044` list switched off, `CM-ERRORS-ACCOUNT-043` unknown region, a validation error when `Consent` is not true. `CreateStripeCheckoutSessionAsync` takes `Region`, `WithoutTrial` and `TrialInvite`: a trial checkout in a full region fails with `CM-ERRORS-ACCOUNT-040`; the invitation token from the waiting-list email goes in `TrialInvite` and starts the trial once even when the region is full (expired or someone else's invitation: `CM-ERRORS-ACCOUNT-042`). The waiting-list intake route (`/account/trial-waitlist/intake`) is for the norbix.ai website server only and has no SDK method. Norbix-managed Atlas clusters: `GetFlexClustersAsync` (each cluster with its databases and usage, and whether a new one can be created) and `UpgradeFlexClusterAsync` (`FlexClusterId` in the path; one step on the ladder FLEX → M10 → M20 → M30 → M40 within the plan — trial FLEX only, Starter up to M20, Growth up to M30, Scale up to M40; send the cluster's `NextTierCode` as `TierCode`, `TopTierCode` is the plan's highest tier). `GetProjectHealthAsync` takes `PeriodDays` (7, 30 or 90) for the user and e-mail numbers, and pages the warnings: `Severity`, `Module`, `PageNumber` (0-based), `PageSize` (1–100, empty = every warning; errors come first; the answer has `WarningsTotal`, `PageNumber`, `PageSize`). One team member with roles and push devices: `GetTeamMemberAsync` (`MemberId`); `UpdateTeamMemberAsync` also takes `Phone`. Your own e-mail preferences: `GetMyEmailPreferencesAsync` and `UpdateMyEmailPreferencesAsync` (`GettingStartedTips`, `NewsAndOffers`; a field left out keeps its value; the answer lists the e-mails that are `AlwaysSent`). This month's costs: `GetAccountCurrentMonthCostsAsync` (plan, extra usage, database clusters with their databases, add-ons, other regions). Project settings, CORS, admin portal, AI service users: [docs/hub/project.md](./docs/hub/project.md). |
| `ai` | 20 | LLM, MCP and embedding integration configuration and tests (`SaveEmbeddingIntegrationAsync`, `TestEmbeddingIntegrationAsync`, …); `SetLlmIntegrationAsDefaultAsync`. LLM and MCP: [docs/hub/project.md](./docs/hub/project.md#llm-integrations). |
| `code` | 70 | Cloud functions, code integrations, the function marketplace, and the beta workflows: save / validate / publish / drafts / versions and diff, invoke, runs, run logs, the waiting inbox, resume / resume by key / retry / cancel, signed resume links (no key needed), the schema, and the beta switch (`EnableCodeWorkflowsAsync`; `DisableCodeWorkflowsAsync` is refused since 2026-11-17 with `CM-ERRORS-WORKFLOWS-045` — workflows cannot be switched off, so stop one workflow with `DisableCodeWorkflowAsync`). See [Workflows (beta)](#workflows-beta). |
| `database` | 73 | Database is always on (no enable or disable method); schemas with drafts, versions and diff, publish, rename, settings, list settings, embed (`UpdateDatabaseSchemaEmbedAsync`) and `ApplyDatabaseSchemaBundleAsync`; collection records from the dashboard (`FindRecordsAsync`, `InsertRecordAsync`, `UpdateManyRecordsAsync`, `AggregateRecordsAsync`, `SeedCollectionRecordsAsync`, `GetCollectionIndexesAsync`, …); taxonomies and terms with trees (`GetDatabaseTaxonomyTreeAsync`, `GetDatabaseTaxonomyTermTreeAsync`, `GetDatabaseMergedTermTreeAsync`); schema triggers; database integrations (including `GetAllowedFlexTiersAsync`, `TestDatabaseIntegrationAsync`, `RevealManagedFlexConnectionStringAsync`); saved aggregates (`TestDatabaseAggregateAsync`); collection imports.; `GetNetworkAddressesAsync` (`RegionCode` optional) lists the IP addresses Norbix connects to databases from, per region — add them to your MongoDB Atlas IP access list for a connection-string integration. |
| `echo` | 1 | Smoke-test echo endpoint. |
| `email` | 2 | Public e-mail link endpoints: `OneClickUnsubscribeAsync` and `GetEmailPreferencesByLinkAsync` (reads the marketing preferences behind a signed unsubscribe link; pass the link's `Token`). Both are public links: they work on a client with no API key (the key is sent only when there is one), like the three `Preview*NotificationAsync` methods. |
| `files` | 25 | File storage integrations, triggers, public links, a file by its stored id (`GetFileByIdAsync`), the resized copies of a picture (`GetFileCopiesAsync`), and module settings: `UpdateFilesMaxUploadSizeAsync` (`MaxUploadSizeMb`, 1 to 5120) sets the biggest file the project accepts; it reads back as `ProjectDto.MaxUploadSizeMb`, none = 500. |
| `integrations` | 5 | Shared integration helpers: saved secrets of any integration (`GetIntegrationSecretsAsync` — key, field, `IsSet`, `IsOptional`, never a value; `RemoveIntegrationSecretsAsync` removes optional keys, a needed key answers `CM-ERRORS-SECRETS-012`), quick connect (`GetQuickConnectProvidersAsync`, `GetIntegrationConnectTargetsAsync`) and the keyless cloud setup (`GetKeylessIntegrationSetupAsync` — `Module` files / email / code, `Cloud` azure / aws / google, optional `IntegrationId`; returns the integration id, issuer, subject, audience, `Available` / `UnavailableReason`, the setup script and `Templates`). See [Keyless cloud connections](#keyless-cloud-connections). |
| `logs` | 15 | Module on / off, the log list (`GetLogsAsync`), one entry by id (`GetLogAsync`), one flow by correlation id (`GetLogsByCorrelationIdAsync`), `CleanLogsAsync`, log settings, and logging integrations (MongoDB, Datadog, AWS CloudWatch, …). After saving an integration call `TestLoggingIntegrationAsync`: nothing is delivered to an integration until its last test passed. |
| `membership` | 49 | Roles, policies, users, preferences, integrations, triggers. Membership is always on (no enable or disable method); sign-in integrations have no default. `GetUserAiPlanAsync` (`UserId`) reads the AI plan one user gets from their roles (plans are given by role in the project's AI plans). |
| `notifications` | 123 | Email, push and SMS templates, integrations, campaigns, devices, settings. Email click ids: `UpdateEmailClickTrackingAsync` (`Enabled` — when on, every web link of a marketing email gets `?nblid=<click id>`; off by default, the state reads back as `ProjectDto.EmailClickTracking`) and `RecordEmailClicksAsync` (hand back 1–500 clicks your own site saw — `Nblid`, optional `Url`, `ClickedAt`, `UserAgent`; each click answers `recorded`, `duplicate` or `rejected` with a `Reason`, and a suspected mail scanner carries `Flag` / `FlagReason`; the same nblid + url + time sent again is a `duplicate`). Push: [docs/hub/push.md](./docs/hub/push.md). SMS: [docs/hub/sms.md](./docs/hub/sms.md). |
| `oauth` | 5 | The gateway's OAuth server routes (register, authorize, token, revoke). |
| `payments` | 19 | Payment integrations (Stripe, Mollie, Montonio — `MontonioPaymentIntegrationRequest` with `AccessKey`, `SecretKey`, `IsSandbox` — `bool?`, empty = true (sandbox), `Locale`), triggers, tests, and module settings. `StartPaymentsIntegrationTestPaymentAsync` (`IntegrationId`, `ReturnUrl`) opens a real 0.01 test payment at the provider and returns `PayUrl` to pay it — Neopay and Montonio only. Saving an integration again with an empty secret keeps the saved one; `GoogleInAppPaymentIntegrationRequest.RemovePrivateKeyOrToken` true removes it. Received gateway webhooks as records (kept 30 days): `GetPaymentsWebhookRunsAsync` (filters `IntegrationId`, `EventName`, `TriggerId`, `Outcome` = applied / ignored / refused / failed / all, `FromUtc`, `ToUtc`; cursor paging) and `GetPaymentsWebhookRunAsync` (one `pwr_…` run: the payment fact, Norbix's answer, the order change, every trigger's action outcome, and the masked raw call, kept 7 days). |
| `support` | 11 | Support cases (open, list, read, reply, resolve, close, reopen), `ReportNorbixIssueAsync`, and case files: `client.AddSupportCaseAttachmentAsync(caseId, bytes, fileName, contentType[, messageId])` (one multipart file part; PNG or JPEG screenshots only, at most 5 MB, 5 per message, 25 per case; `messageId` links it to one of your messages), `Support.GetSupportCaseAttachmentsAsync`, `Support.DownloadSupportCaseAttachmentAsync` (the file's bytes) and `Support.DeleteSupportCaseAttachmentAsync` (only a file you added, not on a closed case). |
| `scheduler` | 8 | Scheduler module on / off (`EnableSchedulerAsync`, `DisableSchedulerAsync` — `PUT`) and cron tasks: list, read, save, enable, disable, delete. Only email campaign tasks today (`EmailCampaignSchedulerTaskRequest`). Every method and a typed save example: [docs/hub/scheduler.md](./docs/hub/scheduler.md). |
| `triggers` | 6 | `GetTriggersNeedingAttentionAsync` — triggers of one type (`TriggerType`) whose last run needs attention, with the reason and the time. `GetTriggerRunsAsync` / `GetTriggerRunAsync` — a trigger's runs (30 days; `GetTriggerRun` needs `TriggerType` too). `CheckTriggerExecutionIdentityAsync` — what an execution identity lacks for an action, nothing saved. |
| `webhooks` | 8 | Webhook integrations, destinations, tests, and module settings. |
| `wellKnown` | 2 | OAuth discovery documents under `/.well-known`. |

**Module on / off is `PUT`.** Every module switch — `Enable`/`Disable` for
Files, Email, SMS, Push, Payments, Logging, Code and Scheduler — is sent as
`PUT` with `env` in the body. Membership and Database are always on and have no
switch. Older SDK versions sent the
first nine as `GET`; the gateway still answers that `GET` for a while (it logs a
deprecation warning) and will drop it after 0.2, so update the package. Your
code does not change.

`GetDatabaseSchemasAsync` (Hub and Api) returns only the schemas of the request
environment (`norbix-env` header or `Env`, `PROD` when neither is set); each row
carries its `Env`. The paging cursors (`StartingAfter` / `EndingBefore`) are now
schema view ids (`sch_…`), so a cursor saved from an older gateway no longer
matches.

### Keyless cloud connections

The AWS (S3, SES, Lambda) and Azure (Blob, Communication Services, Functions)
save requests take `AuthMode` (`CloudAuthMode?`): leave it out for Keyless, or
set `CloudAuthMode.AccessKey`. Keyless stores no secret: call
`GetKeylessIntegrationSetupAsync` first, run the script it returns in your
cloud account, then save with the same `IntegrationId` and the role ARN (AWS)
or tenant + client id (Azure). A key mode needs `AcceptKeyRisk = true`, or the
save is refused (`CM-ERRORS-INTEGRATIONS-034`).
`setup.Templates` — templates: ready CloudFormation / Bicep / Terraform files for this integration (`Kind`, `FileName`, `Content`).

```csharp
var setup = await client.Integrations.GetKeylessIntegrationSetupAsync(
    new GetKeylessIntegrationSetup { Module = "files", Cloud = "aws" });
// run setup.Script in the AWS account, then:
await client.Files.SaveFilesIntegrationAsync(new SaveFilesIntegration
{
    Id = setup.IntegrationId,
    Integration = new AwsS3FilesIntegrationRequest
    {
        IntegrationName = "Invoices bucket",
        BucketName = "my-invoices",
        Region = "eu-central-1",
        RoleArn = "arn:aws:iam::123456789012:role/norbix-files", // keyless: no AuthMode
    },
});

// Key mode (less secure: Norbix stores the key) — say so explicitly:
await client.Files.SaveFilesIntegrationAsync(new SaveFilesIntegration
{
    Integration = new AwsS3FilesIntegrationRequest
    {
        IntegrationName = "Legacy bucket",
        BucketName = "my-legacy",
        Region = "eu-central-1",
        AuthMode = CloudAuthMode.AccessKey,
        AccessKey = "<access-key-id>",
        SecretKey = "<secret-access-key>",
        AcceptKeyRisk = true,
    },
});
```

### True-by-default switches are `bool?` — empty = true (gateway 2026-10-22)

A true/false field that defaults to **true** on the gateway is a `bool?`. Left
`null` it is not sent (the client writes JSON with `WhenWritingNull`) and the
gateway keeps the safe default; set it to `false` to switch it off.

| Field | Request | Empty (`null`) means |
| --- | --- | --- |
| `IsSandbox` | `MontonioPaymentIntegrationRequest` | sandbox, no live money |
| `DryRun` | `ImportUsersRequest`, `RepairLoginProjectIdsRequest`, `RepairContactRolesRequest`, `EndUserOwnRecordsReportRequest` | only check / count, write nothing |
| `Publish` | `ApplyDatabaseSchemaBundleRequest` | publish v1 |
| `IsEnabled` | `EmbeddingIntegrationRequest`, `EmailValidationIntegrationRequest`, `SaveWebhookDestinationRequest` | enabled |
| `GenerateRecoveryCodesAtSignup` | `SavePasskeySettings` | generated |
| `IncludeRawPayload` | `WebhookDeliverySettingsDto` | included |

### Database writes, triggers and taxonomies (gateway 2026-10-05)

**Update many / delete many need `AllRecords` to touch every record.** An empty
filter `{}` matches the whole collection, so the gateway refuses it unless the
request says so:

```csharp
// Api
await client.Database.UpdateManyAsync(new UpdateManyRequest
{
    CollectionName = "orders",
    Filter = "{}",
    AllRecords = true,                       // without it: CM-ERRORS-DATABASE-037
    Update = "{\"status\":\"archived\"}",
});

// Hub (dashboard)
await hub.Database.DeleteManyRecordsAsync(new DeleteManyRecords
{
    CollectionName = "orders",
    Filter = "{}",
    AllRecords = true,
});
```

A missing filter on update many counts as `{}`. Callers with only "own" rights
(create as user, update own, delete own) may now call insert / update / delete
many; those calls touch only the caller's own records.

**What else changed for callers:**

- `TaxonomyListProjection.DependencyNames` is gone. Read `DependencyRefs`
  instead: one `TaxonomyRef { Id, Name }` per entry of `Dependencies`, in the
  same order. A dependency that no longer exists keeps its place with
  `Name = null`.
- `RenameDatabaseSchemaRequest.RenameUniqueName` is gone. A rename to a name
  another schema in the same environment already uses is always refused
  (`CM-ERRORS-SCHEMA-002`).
- Schema triggers are per environment. `SchemaTriggerDto` and the
  `GetSchemaTriggersAsync` rows carry `Env`; the list shows only the request
  environment (`PROD` when none is sent); enable / disable / delete act on the
  copy in the request environment. `SchemaTriggerDto.SchemaId` now holds the
  owning schema id (`sch_…`) — it used to hold the trigger's own id.
- A saved aggregate (`MongoDbAggregateDto`) lists the collections its pipeline
  joins in `JoinedCollections`. Deleting a schema that a saved aggregate joins
  is refused (`CM-ERRORS-SCHEMA-018`, the blocking aggregates are in its
  metadata `BlockerAggregateNames`).
- `TestDatabaseAggregateAsync` (Hub) needs create or update rights on the
  aggregate, not only read.
- Update, replace and change-owner no longer match soft-deleted records: such a
  record is "not found", and update many skips it.
- `ChangeResponsibilityAsync` (Api) and `ChangeRecordResponsibilityAsync` (Hub) refuse a new owner who is not a user of the
  project in the request environment (`CM-ERRORS-MEMBERSHIP-USERS-012`).
- `GetDatabaseTaxonomyTreeAsync` with `IncludeTerms = true` now fails when the
  term read fails (it used to return the taxonomies without terms).

**Error codes you may now see** (they arrive on `NorbixException.ErrorCode`):

| Code | When |
| --- | --- |
| `CM-ERRORS-DATABASE-031` | `FindTermsAsync` / `FindTermsChildrenAsync` filter uses `$where`, `$function` or `$accumulator`. |
| `CM-ERRORS-DATABASE-035` | An update one / update many body contains `$` operators (`$inc`, `$set`, …). Send the fields to set; the server applies them with `$set`. |
| `CM-ERRORS-DATABASE-036` | Invalid record document on insert one / insert many / replace one (insert many says which `Index`). Before this it was `-005` "Invalid filter document". |
| `CM-ERRORS-DATABASE-037` | Empty filter `{}` on update many / delete many without `AllRecords = true`. |
| `CM-ERRORS-MEMBERSHIP-USERS-012` | Change owner to a user who is not in the project (request environment). |
| `CM-ERRORS-SCHEMA-002` | Rename to a name another schema in the same environment uses. |
| `CM-ERRORS-SCHEMA-017` | Delete a schema that a schema trigger uses (the blocking trigger ids are in the metadata). |
| `CM-ERRORS-SCHEMA-018` | Delete a schema that a saved aggregate starts on or joins. |
| `CM-ERRORS-TAXONOMIES-005` | A taxonomy name longer than 40 characters on a term read. |
| `CM-ERRORS-TAXONOMIES-010` | The taxonomy name is unknown (term tree, merged tree). |
| `CM-ERRORS-TAXONOMIES-011` | The term tree has more than 5000 terms (whole taxonomy, merged tree, `IncludeTerms`). |
| `CM-ERRORS-TRIGGERS-002` | Schema trigger not found in the request environment, or a save that moves an existing trigger id to another schema. |

### Schema delete drops the records; webhook `eventId` (gateway 2026-10-06)

**Deleting a schema also deletes its records.** `DeleteDatabaseSchemaAsync`
(Hub, `DELETE /{version}/database/schemas/{Id}`) now also drops the schema's
collection (its records and indexes) in the request environment, in every
active database integration of that environment. For a schema with AI embed
on, its records are removed from the AI knowledge too. There is no undo, so
export the records first if you need them. The delete is still refused while a
schema trigger (`CM-ERRORS-SCHEMA-017`) or a saved aggregate
(`CM-ERRORS-SCHEMA-018`) uses the schema; then nothing is dropped. A retry is
safe. The request and response did not change.

**Outbound webhooks carry `eventId`.** The JSON body Norbix POSTs to your
webhook destination is:

```json
{ "id": "…", "eventId": "…", "event": "…", "createdOn": "…",
  "accountId": "…", "projectId": "…", "triggerId": null, "data": { } }
```

This SDK has no type for it (it is not one of the generated DTOs); read it with
`System.Text.Json` in your receiver.

- `id` is one per delivery. A retry of the same delivery keeps its `id` — use
  it to drop retries.
- `eventId` is one per change. Every delivery made for ONE record change
  carries the same `eventId`: the plain webhook delivery and each schema
  Webhook-trigger delivery. A destination that is subscribed to the event AND
  targeted by a schema Webhook trigger gets two deliveries (one with
  `triggerId` null, one with `triggerId` set): two `id`s, one `eventId`.
- Where there is no shared event (Files, Membership, Payments, AI triggers),
  `eventId` equals `id`. Older gateways do not send `eventId`; fall back to
  `id`.

De-duplicate on `eventId`:

```csharp
using var doc = JsonDocument.Parse(rawBody);
var root = doc.RootElement;
var eventId = root.TryGetProperty("eventId", out var e) && e.ValueKind == JsonValueKind.String
    ? e.GetString()!
    : root.GetProperty("id").GetString()!;   // older gateway: no eventId
if (!processedEventIds.Add(eventId)) return Results.Ok();   // same change, already handled
```

### Nested forms, reference expansion, files by id (gateway campaign `audit/schema-content`, 2026-10-07)

> Ships with the gateway campaign branch `audit/schema-content`; the methods
> below answer only once that branch is on the gateway you call.

**A schema read is typed.** `GetDatabaseSchemaAsync` (Api and Hub) returns every
field as its own class — the gateway writes a `$fieldType` discriminator and
this SDK reads it:

```csharp
var schema = await client.Database.GetDatabaseSchemaAsync(new GetDatabaseSchemaRequest { Id = "sch_orders" });
foreach (var field in schema!.Item!.DataSchema.Fields)
{
    switch (field)
    {
        case StringFieldDto s:   Console.WriteLine($"{s.FieldName}: text, default {s.Default}, unique {s.Unique}"); break;
        case ObjectFieldDto o:   Console.WriteLine($"{o.FieldName}: nested form with {o.Properties.Count} members, required {string.Join(",", o.Required ?? [])}"); break;
        case ArrayFieldDto a:    Console.WriteLine($"{a.FieldName}: list of {a.Items.GetType().Name}, {a.MinItems}..{a.MaxItems}"); break;
        case JsonFieldDto j:     Console.WriteLine($"{j.FieldName}: free JSON object, max {j.MaxBytes} bytes"); break;
        case UnknownSchemaFieldDto u: Console.WriteLine($"{u.FieldName}: kind {u.FieldType} this SDK does not know yet"); break;
    }
}
```

The kinds: `StringFieldDto`, `DecimalFieldDto`, `IntegerFieldDto`, `DateFieldDto`,
`BooleanFieldDto`, `CurrencyFieldDto` (`MultipleOf`, `Minimum`, `Maximum`,
`Default: CurrencyDefaultDto { Value, Currency }`), `GeolocationFieldDto`,
`TagsFieldDto` (`MinItems`, `MaxItems`, `Default`), `FileFieldDto` (`MinItems`,
`MaxItems`, `AllowedFileType`, `MaxSizeMb`), `EnumSelectionFieldDto`,
`TaxonomySelectionFieldDto` / `CollectionSelectionFieldDto` /
`UserSelectionFieldDto` / `RoleSelectionFieldDto` (each with `DisplayField`,
the target property shown instead of the id), and the three new ones:
`ObjectFieldDto` (a nested form: `Properties`, `Required`), `ArrayFieldDto`
(`Items` of any kind, `MinItems`, `MaxItems`, `UniqueItems`) and `JsonFieldDto`
(a free-form object, `MaxBytes`). `Default` and `Unique` exist on the primitive
kinds. A kind this SDK does not know yet arrives as `UnknownSchemaFieldDto`
(name + raw `FieldType`), never as an exception. Nesting is recursive:
`ArrayFieldDto.Items` can be an `ObjectFieldDto` whose `Properties` hold another
`ArrayFieldDto`.

**Nested documents.** Records are extended-JSON strings, so a nested form or a
list of objects is just the JSON you write. Reads, filters, sorts and updates
reach into it with dotted paths:

```csharp
// insert a record with a nested form, a list of objects and a free JSON object
await client.Database.InsertOneAsync(new InsertOneRequest
{
    CollectionName = "orders",
    Document = """{"customer":"rec_7","address":{"city":"Vilnius"},"lines":[{"sku":"A-1","qty":2}],"settings":{"theme":"dark"}}""",
});

// filter on a nested member or inside a list; sort on a nested member (not on or through a list)
await client.Database.FindAsync(new FindRequest
{
    CollectionName = "orders",
    Filter = """{"address.city":"Vilnius","lines":{"$elemMatch":{"sku":"A-1","qty":{"$gte":2}}}}""",
    SortBy = "address.city",
});

// update a nested member, one element, every element, or the elements a filter matches
await client.Database.UpdateOneAsync(new UpdateOneRequest
{
    CollectionName = "orders",
    Id = "ord_1",
    Update = """{"address.city":"Kaunas","lines.0.qty":3,"lines.$[].checked":true,"lines.$[line].qty":4}""",
    ArrayFilters = """[{"line.sku":"A-1"}]""",   // one filter per $[name] in the update
});
```

`ArrayFilters` (new on `UpdateOneRequest` / `UpdateManyRequest`, Hub
`UpdateOneRecord` / `UpdateManyRecords`) is MongoDB's `arrayFilters`: a JSON
array with one filter document per `$[name]` identifier used in the update.
`$and` / `$or` / `$nor` are allowed inside a filter. A sort on a list or through
one (`lines.qty`, `tags.0`) is refused — a list cannot be paged on.

**Reference expansion.** A reference field (user, role, taxonomy term,
collection record, file) stores an id. Set `ExpandReferences = true` on
`FindAsync`, `FindOneAsync`, `FindOwnAsync` (Api) or `FindRecordsAsync`,
`FindOneRecordAsync` (Hub) and every reference comes back as `{ id, display }`,
where `display` is the target's display field per the schema (a user's e-mail,
a term's title or slug, a role's name, a record's named field, a file's path)
and `null` when the target is gone. `ReferenceValue` reads it out of the
record:

```csharp
var page = await client.Database.FindAsync(new FindRequest { CollectionName = "orders", ExpandReferences = true });
var record = (JsonElement)page!.List!.Items[0];

var customer = ReferenceValue.Read(record, "customer");            // { Id = "rec_7", Display = "Ann Example" }
var roles = ReferenceValue.ReadMany(record.GetProperty("visibleTo")); // a `multiple` field
var product = ReferenceValue.Read(record, "lines.0.product");      // inside a list of nested forms
```

Expansion needs read permission on every source the schema links to; a
caller without it is refused with `CM-ERRORS-DATABASE-056` (the message names
the source and the fields). Without the flag the read returns the stored ids,
as before. A `display` that is not a string (a term whose title is a language
map) lands in `ReferenceValue.RawDisplay`.

**A file by its stored id.** A file field stores file ids (`nbfl_…`, or the
bare UUID). Read the file behind an id without knowing its path:

```csharp
// Api: GET /{version}/files/{filesIntegrationId}/by-id/{id}
var file = await client.Files.GetFileByIdAsync(new GetFileByIdRequest { FilesIntegrationId = integrationId, Id = "nbfl_…" });
// Hub: GET /{version}/files/item/by-id?filesIntegrationId=…&id=…
var same = await hub.Files.GetFileByIdAsync(new GetFileById { FilesIntegrationId = integrationId, Id = "nbfl_…" });
Console.WriteLine($"{file!.File!.Path} public={file.IsPublic} url={file.PublicUrl}");
```

File ids are stable now (the same id on every listing, `info`, upload commit and
by-id read).

**The copies of a picture.** `images.resize` saves resized copies of a picture.
List them by the original's id — each copy has its file (id, path, size) and
`Variant` (which copy it is, e.g. `medium`). Read-only: deleting the file
deletes its copies.

```csharp
// Api: GET /{version}/files/{filesIntegrationId}/by-id/{id}/copies
var copies = await client.Files.GetFileCopiesAsync(new GetFileCopiesRequest { FilesIntegrationId = integrationId, Id = "nbfl_…" });
// Hub: GET /{version}/files/item/by-id/copies?filesIntegrationId=…&id=…
var same = await hub.Files.GetFileCopiesAsync(new GetFileCopies { FilesIntegrationId = integrationId, Id = "nbfl_…" });
foreach (var c in copies!.Copies) Console.WriteLine($"{c.Variant}: {c.File.Path}");
```

**Terms carry a slug.** `TermDto.Slug` / `TermTreeDto.Slug` is the URL-safe
name (`"Côte d'Ivoire"` → `cote-d-ivoire`), unique inside the taxonomy. The
server derives it from `name` on every save; a save may send an explicit
`"slug"` in the document (Hub `SaveDatabaseTaxonomyTermRequest.Document`,
`UpdateDatabaseTaxonomyTermRequest.Update`). A derived slug another term has
gets a `-2`, `-3`… suffix; an explicit one another term has is refused
(`CM-ERRORS-TAXONOMIES-012`). A taxonomy reference with `DisplayField = "slug"`
expands to the slug.

**What else changed for callers:**

- A record is checked against every rule of its schema on write, at any depth:
  `format` (email / uri), `pattern`, `multipleOf`, `minimum` / `maximum`,
  enum values, geolocation coordinates, `minItems` / `maxItems` on tags, files
  and lists, repeated entries where `uniqueItems`, the `{ value, currency }`
  shape, and — new — a nested form is closed (an undeclared member is refused),
  while the root stays open. The error names the full path
  (`customer.address.zip`, `lines[1].qty`).
- Every referenced user / role / term / record / file must exist in the
  declared target on write (`CM-ERRORS-DATABASE-050` … `-055`). A role
  reference stores the role **id**; a role name is refused (`-051`).
- A translatable string must be a `{ language: text }` object; a plain string
  is refused (`CM-ERRORS-DATABASE-049`).
- `SortBy` accepts a dotted path through nested forms (`address.city`); an
  array position or a path on / through a list is refused.
- Two update keys that overlap (`address` and `address.city`) are refused
  (`CM-ERRORS-DATABASE-014`) instead of failing in MongoDB.

**Error codes you may now see** (on `NorbixException.ErrorCode`; record errors
carry `FieldName` = the full path and `Keyword` in their metadata):

| Code | Keyword | When |
| --- | --- | --- |
| `CM-ERRORS-DATABASE-014` | — | `ArrayFilters` malformed or not paired with the `$[name]` identifiers of the update; two update paths overlap. Wrapped in `CM-ERRORS-PROPERTY-002` on the property. |
| `CM-ERRORS-DATABASE-039` | `type` | Wrong JSON type: a scalar on a list, a list on a single value, a non-object on a nested form / currency / geolocation / JSON field, an empty reference id. |
| `CM-ERRORS-DATABASE-040` | `length` | `minLength` / `maxLength`; `minItems` / `maxItems` on tags, files and lists; a JSON field above `maxBytes` (or a member write into a capped JSON field). |
| `CM-ERRORS-DATABASE-041` | `pattern` | The string does not match `pattern`. |
| `CM-ERRORS-DATABASE-042` | `format` | `format` email / uri; a file id that is not a UUID / `nbfl_…`; a currency code that is not three upper-case letters. |
| `CM-ERRORS-DATABASE-043` | `range` | `minimum` / `maximum` on integer, decimal, date and the currency amount. |
| `CM-ERRORS-DATABASE-044` | `multipleOf` | Decimal or currency amount not on the step. |
| `CM-ERRORS-DATABASE-045` | `enum` | Value outside the enum values, the allowed currencies, the allowed geometry types. |
| `CM-ERRORS-DATABASE-046` | `uniqueItems` | A repeated entry in tags, a multiple enum, file ids, multiple references, a list with `uniqueItems`. |
| `CM-ERRORS-DATABASE-047` | `properties` | A nested form, currency or geolocation object with an unknown member or a missing one. |
| `CM-ERRORS-DATABASE-048` | `coordinates` | Not a `[longitude, latitude]` pair (or list of pairs); longitude outside -180..180, latitude outside -90..90. |
| `CM-ERRORS-DATABASE-049` | `translateOptions` | A translatable string that is not a `{ language: text }` object. |
| `CM-ERRORS-DATABASE-050` … `-054` | `reference` | A referenced user (050), role (051), term (052), record (053) or file (054) does not exist in the declared target. `MissingId` in the metadata. |
| `CM-ERRORS-DATABASE-055` | `reference` | The declared target itself cannot be read (unknown taxonomy, collection without a repository, files integration that cannot open). |
| `CM-ERRORS-DATABASE-056` | — | `ExpandReferences = true` without read permission on a linked source (`SourceKind`, `Source`, `Fields`, `MissingPermissions` in the metadata). |
| `CM-ERRORS-SCHEMA-036` | — | A schema nests deeper than 5 levels. |
| `CM-ERRORS-SCHEMA-037` | — | A field `default` breaks the field's own rules. |
| `CM-ERRORS-SCHEMA-038` | — | A nested `required` names a member the form does not declare. |
| `CM-ERRORS-SCHEMA-039` | — | A collection reference's `displayField` is not a field of the target schema. |
| `CM-ERRORS-SCHEMA-040` | — | A draft or rename would remove a field another schema's collection reference shows (`displayField`). |
| `CM-ERRORS-SCHEMA-041` | — | A schema delete while another schema's collection reference points at it. |
| `CM-ERRORS-TAXONOMIES-012` | — | An explicit term slug another term of the taxonomy has. |
| `CM-ERRORS-TAXONOMIES-013` | — | An explicit term slug with no letter or digit left after slugifying. |


## Working with terms

A **taxonomy** is a named tree of **terms** (labels). A term can have one parent (a clean hierarchy) or several parents (the same item under many categories). Pick the call that matches what you want:

| I want to… | Call | Returns |
| --- | --- | --- |
| Get a taxonomy's terms as a flat list | `FindTermsAsync` | a paginated `List` of terms |
| Get only the children of one term | `FindTermsChildrenAsync` | a `List` of child terms (direct + multi-parent) |
| Get a taxonomy's terms as a ready-made tree | `FindTermTreeAsync` | a `Tree` of nested term nodes |
| Get the taxonomy structure (e.g. Countries → Cities) | `FindTaxonomyTreeAsync` | a `Tree` of taxonomy nodes |

The examples below all use one example `services` taxonomy shaped like this:

```text
Indoors
  └─ Air conditioning
       └─ Wall-mounted
Outdoors
  └─ Solar panels
```

### List a taxonomy's terms (flat)

**Goal:** show every term of `services` in a simple list, in display order.

```csharp
var result = await client.Database.FindTermsAsync(new FindTermsRequest
{
    TaxonomyName = "services",
});
```

```json
{
  "list": {
    "items": [
      { "id": "term_indoors",   "taxonomyName": "services", "parentId": null,           "order": 1, "name": "Indoors" },
      { "id": "term_air_con",   "taxonomyName": "services", "parentId": "term_indoors", "order": 1, "name": "Air conditioning" },
      { "id": "term_wall",      "taxonomyName": "services", "parentId": "term_air_con", "order": 1, "name": "Wall-mounted" },
      { "id": "term_outdoors",  "taxonomyName": "services", "parentId": null,           "order": 2, "name": "Outdoors" },
      { "id": "term_solar",     "taxonomyName": "services", "parentId": "term_outdoors","order": 1, "name": "Solar panels" }
    ],
    "hasMore": false, "hasPrevious": false, "startingAfter": null, "endingBefore": null
  },
  "responseStatus": { "isSuccess": true }
}
```

The list is flat — every term is one row, with its `parentId` telling you where it sits. The nesting is not built for you here (use `FindTermTreeAsync` for that).

### List only top-level terms (filtered)

**Goal:** show just the roots (no parent) — for the first level of a menu.

```csharp
var result = await client.Database.FindTermsAsync(new FindTermsRequest
{
    TaxonomyName = "services",
    Filter = "{ \"parentId\": null }",
});
```

```json
{
  "list": {
    "items": [
      { "id": "term_indoors",  "taxonomyName": "services", "parentId": null, "order": 1, "name": "Indoors" },
      { "id": "term_outdoors", "taxonomyName": "services", "parentId": null, "order": 2, "name": "Outdoors" }
    ],
    "hasMore": false, "hasPrevious": false, "startingAfter": null, "endingBefore": null
  },
  "responseStatus": { "isSuccess": true }
}
```

`Filter` is an optional MongoDB filter, ANDed with the taxonomy. Use it to fetch one level at a time (lazy tree loading) or to find terms by any field.

### Get a term's children

**Goal:** the user expanded *Indoors* — load what is directly under it.

```csharp
var children = await client.Database.FindTermsChildrenAsync(new FindTermsChildrenRequest
{
    TaxonomyName = "services",
    ParentId = "term_indoors",
});
```

```json
{
  "list": {
    "items": [
      {
        "id": "term_air_con",
        "taxonomyName": "services",
        "parentId": "term_indoors",
        "order": 1,
        "name": "Air conditioning",
        "multiParents": [
          { "taxonomyId": "tax_service_types", "parentId": "term_indoors",          "name": "Indoors" },
          { "taxonomyId": "tax_service_types", "parentId": "term_energy_efficient", "name": "Energy efficient" }
        ]
      }
    ],
    "hasMore": false, "hasPrevious": false
  },
  "responseStatus": { "isSuccess": true }
}
```

This returns **both** direct children (their `parentId` is `term_indoors`) **and** multi-parent children (terms that list `term_indoors` in `multiParents`). Parent names are already resolved, so no second lookup.

### Multi-parent: one product in several categories

**Goal:** in a `products` taxonomy, a *Relaxing massage oil* belongs to *For couples*, *Gift ideas*, **and** *Body care*. Listing the children of **any** of those categories returns it.

```csharp
var children = await client.Database.FindTermsChildrenAsync(new FindTermsChildrenRequest
{
    TaxonomyName = "products",
    ParentId = "term_gift_ideas",
});
```

```json
{
  "list": {
    "items": [
      {
        "id": "term_relaxing_oil",
        "taxonomyName": "products",
        "name": "Relaxing massage oil",
        "multiParents": [
          { "taxonomyId": "tax_categories", "parentId": "term_for_couples", "name": "For couples" },
          { "taxonomyId": "tax_categories", "parentId": "term_gift_ideas",  "name": "Gift ideas" },
          { "taxonomyId": "tax_categories", "parentId": "term_body_care",   "name": "Body care" }
        ]
      }
    ],
    "hasMore": false, "hasPrevious": false
  },
  "responseStatus": { "isSuccess": true }
}
```

One product, three category links — no duplicate listings. The same product would also come back from the children of `term_for_couples` and `term_body_care`.

### Get the whole term tree in one call

**Goal:** render the full `services` tree at once, already nested.

```csharp
var tree = await client.Database.FindTermTreeAsync(new FindTermTreeRequest
{
    TaxonomyName = "services",
});
```

```json
{
  "tree": [
    {
      "id": "term_indoors",
      "name": "Indoors",
      "order": 1,
      "children": [
        {
          "id": "term_air_con",
          "name": "Air conditioning",
          "order": 1,
          "children": [
            { "id": "term_wall", "name": "Wall-mounted", "order": 1, "children": null }
          ]
        }
      ]
    },
    {
      "id": "term_outdoors",
      "name": "Outdoors",
      "order": 2,
      "children": [
        { "id": "term_solar", "name": "Solar panels", "order": 1, "children": null }
      ]
    }
  ],
  "responseStatus": { "isSuccess": true }
}
```

Roots are in `Tree`; each node carries its own `Children`; a leaf has `children: null`. The tree arrives ready to render — no client-side tree building.

### Get only a sub-tree, capped by depth

**Goal:** start from *Indoors* and go at most 2 levels deep.

```csharp
var tree = await client.Database.FindTermTreeAsync(new FindTermTreeRequest
{
    TaxonomyName = "services",
    RootTermId = "term_indoors",
    Depth = 2,
});
```

```json
{
  "tree": [
    {
      "id": "term_indoors",
      "name": "Indoors",
      "order": 1,
      "children": [
        { "id": "term_air_con", "name": "Air conditioning", "order": 1, "children": null }
      ]
    }
  ],
  "responseStatus": { "isSuccess": true }
}
```

With `Depth = 2` you get *Indoors* (level 1) and *Air conditioning* (level 2); *Wall-mounted* (level 3) is cut off, so *Air conditioning* shows `children: null`.

### Get the taxonomy structure tree — without terms

**Goal:** see how taxonomies relate to each other (e.g. a `Cities` taxonomy whose parent is `Countries`), structure only.

```csharp
var taxonomyTree = await client.Database.FindTaxonomyTreeAsync(new FindTaxonomyTreeRequest());
```

```json
{
  "tree": [
    {
      "viewId": "txn_countries",
      "taxonomyName": "Countries",
      "taxonomySlug": "countries",
      "parentId": null,
      "children": [
        { "viewId": "txn_cities", "taxonomyName": "Cities", "taxonomySlug": "cities", "parentId": "txn_countries", "children": null, "terms": null }
      ],
      "terms": null
    }
  ],
  "responseStatus": { "isSuccess": true }
}
```

This is the **taxonomy** tree, not the term tree: nodes are taxonomies. Every `terms` is `null` because we did not ask for terms.

### Get the taxonomy structure tree — with terms

**Goal:** same structure, but also pull each taxonomy's terms in the same call.

```csharp
var taxonomyTree = await client.Database.FindTaxonomyTreeAsync(new FindTaxonomyTreeRequest
{
    IncludeTerms = true,
});
```

```json
{
  "tree": [
    {
      "viewId": "txn_countries",
      "taxonomyName": "Countries",
      "taxonomySlug": "countries",
      "parentId": null,
      "terms": [
        { "id": "term_lt", "name": "Lithuania", "order": 1, "children": null },
        { "id": "term_lv", "name": "Latvia",    "order": 2, "children": null }
      ],
      "children": [
        {
          "viewId": "txn_cities",
          "taxonomyName": "Cities",
          "taxonomySlug": "cities",
          "parentId": "txn_countries",
          "terms": [
            { "id": "term_vilnius", "name": "Vilnius", "order": 1, "children": null },
            { "id": "term_kaunas",  "name": "Kaunas",  "order": 2, "children": null }
          ],
          "children": null
        }
      ]
    }
  ],
  "responseStatus": { "isSuccess": true }
}
```

Now each taxonomy node's `Terms` holds that taxonomy's full term tree (same shape as `FindTermTreeAsync`) — *Countries* carries its countries, *Cities* carries its cities.

> Every term-reading request also accepts an optional `DatabaseIntegrationId` to target a non-default database.

## Cloud functions

When Norbix calls one of your functions on AWS Lambda, Azure Functions or
Google Cloud Functions, the function receives one JSON envelope: the event
name, the data of the source event, a short-lived bearer token for the
run-as service user and your own config. `CodeFunctionEvent` (in
`Norbix.Hub`) parses it and hands out typed views; `CreateClientOptions()`
turns the token and the deployment urls into the options either client
takes. Your function is a separate project that references `Norbix.Hub`
(the envelope) and, when it writes project data, `Norbix.Api`.

```csharp
using System.Text.Json;
using Amazon.Lambda.Core;
using Norbix.Sdk;
using Norbix.Sdk.Types.Api;

public record Order(string _id, string status, decimal total);

public class Function
{
    public async Task<object> Handler(JsonElement raw, ILambdaContext _)
    {
        var evt = CodeFunctionEvent.Parse(raw);                       // or Parse(string json); throws NorbixException on a foreign body
        if (evt.Event != "database.record.updated") return new { ok = true };

        var change = evt.AsDatabaseRecordChange<Order>();             // Old / New read as Order, null when absent
        if (change.Old?.status != change.New?.status && change.New?.status == "processing")
        {
            using var api = new NorbixApiClient(evt.CreateClientOptions()); // bearer = context.runAs.accessToken (15 min), urls from the envelope
            await api.Database.InsertOneAsync(new InsertOneRequest
            {
                CollectionName = "order_events",
                Document = JsonSerializer.Serialize(new { orderId = change.New!._id, status = "processing", eventId = evt.EventId }),
            });
        }
        return new { ok = true };
    }
}
```

| View | Source | Returns |
| --- | --- | --- |
| `AsDatabaseRecordChange<T>()` | `database` | `Collection`, `SchemaId`, `SchemaVersion`, `RecordId`, `Old` / `New` as `T`, `Truncated`, `OldRef` / `NewRef` (documents above 200 KB are left out; fetch them with the refs) |
| `AsUserChange()` / `AsUserChange<T>()` | `membership` | `UserId`, `Old` / `New` |
| `AsFileChange()` / `AsFileChange<T>()` | `files` | `Old` / `New`, `Path` |
| `AsPayment()` | `payments` | the webhook fact (`Provider`, `EventName`, `Status`, `AmountMinor`, `Currency`, `ExternalIds`, …); on a `payments.order.*` event, the callback that changed the order |
| `AsPaymentOrder()` | `payments` (`payments.order.paid`, `.partially_refunded`, `.refunded`, `.reversed`, `.expired`) | `OrderEventId` (the de-duplication key), `Event`, `From` / `To`, `Reason`, the stored `Order` after the change, the `Payment` fact |
| `AsAiUsage()` | `ai` | `Payload`, `TargetUserId` |
| `AsScheduledTask()` | `scheduler` | `TaskId`, `Name`, `FiredAt` |
| `Payload<T>()` | `manual`, `scheduler` | the caller's JSON object as `T`, `null` when none |
| `ConfigAs<T>()` | any | your config, bound at fire time, as `T`; `null` when the action has none |

A view of another source throws `InvalidOperationException` naming the slot
and the event. `Parse` refuses a body that is not an envelope
(`NORBIX_FUNCTION_EVENT_INVALID`) or whose `specVersion` is newer than `1`
(`NORBIX_FUNCTION_EVENT_UNSUPPORTED`). The raw slots stay on `evt.Data`,
the whole body on `evt.Raw`.

From your backend, with `Norbix.Hub` — the functions an integration may
call, their aliases and versions, a call by hand, a sample envelope for a
local run and the last runs of a trigger:

```csharp
var functions = await hub.Code.GetCodeFunctionsAsync(new GetCodeFunctions { IntegrationId = "int_1", Prefix = "orders-" });
var qualifiers = await hub.Code.GetCodeFunctionQualifiersAsync(new GetCodeFunctionQualifiers { IntegrationId = "int_1", FunctionId = "orders-on-update" });
var result = await hub.Code.InvokeCodeFunctionAsync(new InvokeCodeFunction
{
    FunctionRef = new FunctionRefDto { IntegrationId = "int_1", FunctionId = "orders-on-update", Qualifier = "prod" },
    Payload = new Dictionary<string, object> { ["orderId"] = "6ac54a59212c29912eaddd81", ["dryRun"] = true },
    InvocationType = CodeInvocationType.Sync,
});
var sample = await hub.Code.GetCodeFunctionEventSampleAsync(new GetCodeFunctionEventSample { Source = CodeFunctionSource.Database, Event = "database.record.updated" });
var runs = await hub.Code.GetCodeFunctionRunsAsync(new GetCodeFunctionRuns { TriggerId = "trg_1", Limit = 20 });
```

A run through the Fake provider (a dry run) also carries `Input` — the
envelope the function received, as JSON, with `context.runAs.accessToken`
masked to `***` and the text cut at 64 KB. It is `null` for every real
provider (the payload is the project's data) and when the function was not
called. There is no default Code integration: every call names the
integration it means (`IntegrationId`), as the examples above do.

## Marketplace function runs

Each call of a marketplace function is one run row: an invoke (user, API
key, AI), a trigger run or a scheduler fire.
`Code.GetMarketplaceFunctionRunsAsync` lists them — set exactly one of
`FunctionId` (every source, newest first, up to 50), `TriggerId` or
`TaskId`. A row carries `Status` (`ok` / `failed` / `skipped`, `null` on
rows written before the field existed), `DurationMs`, `Source`, `Event`,
`CorrelationId` and `HasDetails`.

The input, steps and response of a run are written to the project log under
the row's `CorrelationId`, only while the environment's Norbix Logging is on
— then `HasDetails` is `true`. `GetMarketplaceFunctionRunDetailsAsync` (in
`Norbix.Hub`, a hand-written helper over `Logs.GetLogsByCorrelationIdAsync`,
`GET /{version}/logs/audit?targetCorrelationId=…`) reads them:

```csharp
var runs = await hub.Code.GetMarketplaceFunctionRunsAsync(
    new GetMarketplaceFunctionRuns { FunctionId = "func_…", Limit = 10 });

foreach (var run in runs?.Runs ?? [])
{
    if (!run.HasDetails || run.CorrelationId is null) continue; // logs were off
    var details = await hub.GetMarketplaceFunctionRunDetailsAsync(run.CorrelationId);
    // details.Items: marketplace:run:started → marketplace:run:step … → completed | failed | skipped
}
```

## Workflows (beta)

Workflows are in beta; bugs may occur. Every workflow route is a generated
method on `hub.Code` (save, validate, publish, invoke, runs, logs, waiting
inbox, resume, retry, cancel, …); the project API (`Norbix.Api`) has the
waiting inbox, `ResumeCodeWorkflowRunAsync` and the signed resume links.
The signed links (`OpenCodeWorkflowResumeLinkAsync`,
`UseCodeWorkflowResumeLinkAsync`) work on a client with no API key — the
token in the link is the key; a key is sent only when there is one.
`GetCodeWorkflowsAsync` lists newest first and takes `Search`;
`GetCodeWorkflowRunsAsync` takes `WorkflowVersion` to show the runs of one
published version.

Two hand-written helpers in `Norbix.Hub`:

- `hub.WaitForWorkflowRunAsync(runId, options)` reads the run
  (`GET /{version}/code/workflows/runs/{RunId}`) every `PollInterval`
  (default 1 s) and returns it once its `Status` is `succeeded`, `failed`,
  `cancelled` or `waiting`. Still `running` after `Timeout` (default 60 s) →
  `WorkflowRunTimeoutException` with `LastRun`.
- `run.StepOutput<T>(stepId)` reads the output of the step's latest
  succeeded execution (highest `Pass`, then highest `Attempt`); `default`
  when the step never succeeded.

```csharp
var started = await hub.Code.InvokeCodeWorkflowAsync(
    new InvokeCodeWorkflow { Id = "wf_…", Payload = new Dictionary<string, object> { ["orderId"] = "ord_1" } });

var run = await hub.WaitForWorkflowRunAsync(
    started!.RunId!,
    new WaitForWorkflowRunOptions { Timeout = TimeSpan.FromSeconds(30) });

if (run.Status == "succeeded")
{
    var invoice = run.StepOutput<Invoice>("create-invoice");
}
else if (run.Status == "waiting")
{
    // run.WaitingOn: the approval / event / delay the run is parked on
}
```

Group approval (a wait step with `"require": "all"` or a number): a resume
records the caller's answer and answers the run still `waiting` until enough
people answered. Read `run.WaitingOn[].Require` (how many must approve) and
`run.WaitingOn[].Answers` (`UserId`, `Decision`, `At`). A second answer by the
same person is `CM-ERRORS-WORKFLOWS-016`.

## Marketplace MCP connections — tool catalog

An MCP connection (a Marketplace connection whose listing uses the MCP
transport) stores its server's tool catalog when it is validated.
`Code.GetMarketplaceIntegrationToolsAsync` reads it
(`GET /{version}/code/marketplace/integrations/{IntegrationViewId}/tools`):
each tool has `Name`, `Title`, `Description`, `InputSchema` (JSON Schema as
text), `ReadOnlyHint` and `DestructiveHint`; the response also carries
`ListedAt`, `CatalogHash` and `Truncated`. A connection that was never
validated answers `CM-ERRORS-MARKETPLACE-020`. A function on a tool is saved
with `SaveMarketplaceFunction` (`Function.FunctionKey` = the tool name).

```csharp
var catalog = await hub.Code.GetMarketplaceIntegrationToolsAsync(
    new GetMarketplaceIntegrationTools { IntegrationViewId = "int_…" });

foreach (var tool in catalog?.Tools ?? [])
    Console.WriteLine($"{tool.Name} {(tool.ReadOnlyHint == true ? "read-only" : "writes")}");
```

## Marketplace listings — tools before you connect

`Code.GetMarketplaceListingToolsAsync`
(`GET /{version}/code/marketplace/listings/{ListingViewId}/tools`) pages a
listing's tools before any connection exists: a Composio listing's toolkit
tools or another listing's functions, sorted by `Key`. `PageSize` is 1 to 100
(default 25), `StartingAfter` takes the last key of the previous page and
`Prefix` narrows by key or name (any case). The answer carries `Tools` (`Key`,
`Name`, `Description`, `ReadOnly`), `Total` and `HasMore`.

```csharp
string? after = null;
do
{
    var page = await hub.Code.GetMarketplaceListingToolsAsync(new GetMarketplaceListingTools
    {
        ListingViewId = "ml_composio_gmail", Prefix = "GMAIL_FETCH", PageSize = 50, StartingAfter = after,
    });
    foreach (var tool in page?.Tools ?? []) Console.WriteLine($"{tool.Key} {tool.Name}");
    after = page?.HasMore == true ? page.Tools[^1].Key : null;
} while (after is not null);
```

## Marketplace connections — access

Who may use a connection is set per role with generated access packages
(`MarketplaceAccessLevel`: `None`, `Viewer`, `FunctionsOnly`, `ReadOnly`,
`FullAccess`, plus the `Manage` flag):

| Method | Call |
| --- | --- |
| `Code.GetMarketplaceIntegrationAccessAsync` | `GET /{version}/code/marketplace/integrations/{IntegrationViewId}/access` — the matrix: `Roles` (package, `IsCustom`, `Manage`, `Custom` policies, `DefaultNotApplied`), `Packages`, `Tools` (`ReadOnly`, `Grantable`), `Functions` |
| `Code.SetMarketplaceIntegrationRoleAccessAsync` | `PUT …/access/roles` — `RoleId`, `Package`, `Manage`; returns the role id |
| `Code.SaveMarketplaceIntegrationCustomAccessAsync` | `POST …/access/roles/custom` — `RoleId`, `BasePackage`, `Tools`, `Functions`, `Manage`, `NewPolicyForThisRoleOnly`; returns `PolicyId`, `Created`, `UsedByRoles` |

`Code.StartMarketplaceIntegrationSignInAsync`
(`POST /{version}/code/marketplace/integrations/{IntegrationViewId}/oauth/start`)
starts the OAuth sign-in of an MCP connection: open `AuthorizeUrl` in a browser
(`RedirectUrl` is the callback the vendor app must allow, `ExpiresAt` ends the
attempt). A signed-in connection shows `SignedIn`, `SignedInBy`, `SignedInAt`
and `TokenExpiresAt`; a listing shows `ConnectSteps` and `OAuthRedirectUrl`.

`Code.SignOutMarketplaceIntegrationAsync`
(`POST /{version}/code/marketplace/integrations/{IntegrationViewId}/oauth/sign-out`)
signs an MCP connection out: `WasSignedIn` says whether it was, `Revoke` what
happened to the vendor token (`Revoked`, `NoRevocationEndpoint`, `Failed` or
null).

`TestMarketplaceIntegrationAsync` also returns `AccessChanges`
(`ReadOnlyAdded`, `ReadOnlyRemoved`, `NotGrantable`) and each step's
`ErrorCode`.

```csharp
await hub.Code.SetMarketplaceIntegrationRoleAccessAsync(new SetMarketplaceIntegrationRoleAccess
{
    IntegrationViewId = "int_…",
    RoleId = "acc_…_nr_…",
    Package = MarketplaceAccessLevel.ReadOnly,
});
```

## Composio listings and discovery

Every Composio toolkit (Gmail, HubSpot, Jira …) is a Marketplace listing with
`Source = MarketplaceListingSource.Composio` and `SourceRef { Toolkit, Version,
ToolsCount }`. Its tools run with **your own** Composio key. Norbix works fully
without Composio.

| Method | Route |
|---|---|
| `Code.GetMarketplaceCategoriesAsync` | `GET /{version}/code/marketplace/categories` — `TotalListings` and `Categories` (`Key`, `Title`, `Listings`, `Connected`) |
| `Code.DiscoverMarketplaceAsync` | `GET /{version}/code/marketplace/discover` — `Category` **or** `Vendor`, `PageSize`, `StartingAfter`; answers `Ready`, `OnConnection`, `NotConnected`, `HasMore`, `StartingAfter` |

```csharp
// 1. What is there, by category
var categories = await hub.Code.GetMarketplaceCategoriesAsync(new GetMarketplaceCategories());

// 2. Everything for one need, grouped by how close it is to running
var found = await hub.Code.DiscoverMarketplaceAsync(new DiscoverMarketplace { Category = "email", PageSize = 20 });
// next page of every group: StartingAfter = found.StartingAfter

// 3. Browse only Composio listings
var listings = await hub.Code.GetMarketplaceListingsAsync(new GetMarketplaceListings
{
    Sources = new HashSet<MarketplaceListingSource> { MarketplaceListingSource.Composio },
});

// 4. Enable a Composio listing with a new key (write-only; never logged or returned)
await hub.Code.SaveMarketplaceIntegrationAsync(new SaveMarketplaceIntegration
{
    Integration = new MarketplaceIntegrationDto { ListingViewId = "ml_composio_gmail_v1" },
    ComposioApiKey = "<your Composio key>",
    ComposioIntegrationName = "Composio",
});

// 5. Tools of a connection, a page at a time
var catalog = await hub.Code.GetMarketplaceFunctionCatalogAsync(new GetMarketplaceFunctionCatalog
{
    IntegrationViewId = "int_…", PageSize = 25, Prefix = "GMAIL_FETCH",
});
```

The Composio key can also live in a Code integration of its own:
`SaveCodeIntegrationAsync` with `new ComposioCodeIntegrationRequest { Provider =
CodeProvider.Composio, IntegrationName = "Composio", ApiKey = "<your Composio key>" }`,
then pass its id as `config.composioIntegrationId` on Enable. Read the key from
configuration or a secret store, never from source code.

## End-user AI chat stream

`StartEndUserChatTurnAsync` answers at once with a turn id; the answer arrives
as server-sent events on the signed-in user's own channel. `AiChatAsync`
(`Norbix.Api` only; the twin of TypeScript `norbix.aiChat`) opens
`GET /event-stream?channels=ai-chat:{projectId}:{authId}` on the API host with
the client's token and yields each `AiChatEvent` (`EventName`, `Payload` with
the `turnId` and, for `ai.chat.turn.token`, the `text`, and the SSE `FrameId`).
Heartbeats and notices are skipped.

- Stop by leaving the `await foreach` or cancelling the token (the enumeration
  then ends with an `OperationCanceledException`).
- A dropped stream is reopened with backoff and `Last-Event-Id`, as in
  TypeScript (`AiChatStreamOptions`: `Reconnect`, `BaseDelay` 500 ms, `MaxDelay`
  10 s). The gateway does not replay what was missed: read the entries
  (`GetEndUserChatEntriesAsync`) after a gap.
- Another user's channel is refused with HTTP 403 and code
  `AiChatChannelRefused` before the stream starts: `NorbixException` is thrown
  at once and never retried.
- `AiChatChannel.Of(projectId, authId)` builds the channel name.

```csharp
var turn = await client.Ai.StartEndUserChatTurnAsync(new StartEndUserChatTurnRequest
{
    SessionId = sessionId,
    Message = "Where is my order?",
});
await foreach (var e in client.AiChatAsync(authId, cancellationToken: ct))
{
    if (e.EventName == "ai.chat.turn.token") Console.Write(e.Payload?.GetProperty("text").GetString());
    if (e.EventName is "ai.chat.turn.completed" or "ai.chat.turn.failed") break;
}
```

Tests: `tests/Norbix.Sdk.Tests/AiChatStreamTests.cs` (fake SSE server: the
request, frame parsing, reconnect, refusal, cancellation).

## Coverage Notes

Generated coverage tracks the API and Hub DTO contract files. Some flows are not generated automatically:

| Area | Status |
| --- | --- |
| File upload/download bytes | Out of scope for the generated endpoint client; file metadata flows through normal DTOs. A file that arrives as raw bytes (download, public link) is returned as `byte[]`. |
| Server Events / SSE | Requires a hand-written streaming module once the public stream contract is finalized. |

## Public File Links

A file, or a whole folder, can be made readable by anyone holding a link — no
sign-in, no project id, no account. Norbix keeps a record and mints an
unguessable id that looks like `nbpf_7hK2…`; the link is then
`https://<your api host>/v3/files/public/nbpf_7hK2…/invoice.pdf`.

```csharp
// Publishing is a dashboard operation, on the Hub side.
var published = await hub.Files.MakeFilePublicAsync(new MakeFilePublicRequest
{
    FilesIntegrationId = integrationId,
    Path = "invoices/invoice.pdf",
});
string publicId = published!.Id!;          // "nbpf_7hK2abc"

// Reading the link is on the API side — and carries no session at all.
byte[]? pdf = await api.Files.GetPublicFileAsync(new GetPublicFileRequest
{
    PublicId = publicId,
    Name = "invoice.pdf",
});

// Take it back:
await hub.Files.MakeFilePrivateAsync(new MakeFilePrivateRequest
{
    FilesIntegrationId = integrationId,
    Path = "invoices/invoice.pdf",
});
```

`GetPublicFileAsync` is the SDK's first endpoint outside `/auth` that sends
**no** `Authorization` header, whatever the client is holding — its request
carries `INorbixUnauthenticated`. That is what public means: the link has to
work in an e-mail or in a browser on a stranger's phone, and the unguessable id
in the URL is the whole credential. It works on a client with no API key at
all.

Folders work the same way through `MakeFolderPublicAsync` /
`MakeFolderPrivateAsync`. A published folder is **one** record however many
files sit under it, and a file inside it is read with the path inside the
folder as `Name` (`"2026/q1/report.pdf"` — the slashes stay slashes).

Four rules worth knowing:

- Asking twice gives the same id back — the first link is already in somebody's
  hands.
- A file cannot be made private on its own while a folder above it is public
  (`CM-ERRORS-FILES-021`); switch the folder off instead.
- The root cannot be published, and a folder link with nothing after it is a
  `404` — publishing a prefix must not publish its listing.
- Every miss is the same plain `404`: unknown id, wrong name, made private
  again, gone from storage. A more precise answer would tell a stranger that
  the file is there.

After publishing, `ListFilesAsync` and `GetFileInfoAsync` report `IsPublic` and
`PublicUrl` on each file, and a listing carries `PublicFolders`.

## Testing a Files Integration

`TestFilesIntegrationAsync` on the API client runs a live probe against a files
integration — it uploads a small file, reads it, lists the folder and deletes
the file again — and answers one result per step. It needs the `files:create`
permission, because the probe writes to the storage.

```csharp
var probe = await api.Files.TestFilesIntegrationAsync(new TestFilesIntegrationRequest
{
    FilesIntegrationId = integrationId,   // POST /{version}/files/{filesIntegrationId}/test
});

foreach (var step in probe!.Items!)
    Console.WriteLine($"{step.Operation}: {step.Result} {string.Join("; ", step.Errors ?? [])}");
```

The steps are `UploadFile`, `GetFile`, `GetAllFiles` and `DeleteFile`, in that
order. A step that fails does not throw — it comes back with `Result = "FAILED"`
and its `Errors`, and the steps after it come back `"NOT_TESTED"`. Only a refused request (unknown integration, missing permission)
throws `NorbixException`. The Hub client keeps its own
`TestFilesIntegrationAsync` (`POST /{version}/files/integrations/test`, id in
the body) for the dashboard.

## Payment orders and checkout

A payment order is the server's record of what a buyer pays for: lines priced
in minor units, a total, a status, and every checkout attempt. The Api client
creates it, starts a checkout at a payment integration (Montonio today) and
reads it back; the status moves when the provider calls back, never from the
browser.

```csharp
var created = await api.Payments.CreatePaymentOrderAsync(new CreatePaymentOrderRequest
{
    BuyerUserId = userId,                   // usr_…
    MerchantReference = "ad-1042-promo-1",  // unique per project and environment
    IdempotencyKey = "ad-1042-promo-1-v1",  // 8–128 chars: same key + same body = the same order
    Currency = "EUR",
    PriceVersion = "v1",
    Lines = [new PaymentOrderLineInput { Sku = "star-day", Title = "Star × day", Quantity = 21, UnitAmountMinor = 30 }],
    Metadata = new Dictionary<string, string> { ["adId"] = "ad_1042" },
});
string orderId = created!.Id!;              // ord_…

var started = await api.Payments.StartPaymentCheckoutAsync(new StartPaymentCheckoutRequest
{
    Id = orderId,                           // POST /{version}/payments/orders/{Id}/checkout
    IntegrationId = montonioIntegrationId,
    ReturnUrl = "https://shop.example/orders/ad-1042",
});
// send the buyer to started!.Checkout!.PaymentUrl; Reused is true when an open attempt was handed back

var order = (await api.Payments.GetPaymentOrderAsync(new GetPaymentOrderRequest { Id = orderId }))!.Item!;
var mine = await api.Payments.GetPaymentOrdersAsync(new GetPaymentOrdersRequest { BuyerUserId = userId, Status = "Paid" });
```

Sending the same body with the same `IdempotencyKey` again answers the same
id; the same key with another body is refused (`409`). React to the outcome in
a cloud function on a `payments.order.*` trigger with
[`AsPaymentOrder()`](#cloud-functions), and de-duplicate on its `OrderEventId`.

## Error Handling

```csharp
try
{
    await client.Database.FindAsync(new FindRequest { CollectionName = "orders" });
}
catch (NorbixException ex)
{
    // HttpStatus / ErrorCode / Errors are the names every Norbix SDK uses.
    // StatusCode / Code / FieldErrors are the same values, kept for older code.
    Console.WriteLine($"{ex.HttpStatus} {ex.ErrorCode}: {ex.Message}");

    foreach (var error in ex.Errors)
    {
        Console.WriteLine($"{error.ErrorCode} {error.FieldName}: {error.Message}");
    }
}
```

`Message` and `ErrorCode` are the gateway's own. The gateway puts them inside
`responseStatus.errors[]`, so `NorbixException` reads that list first, takes the
first entry for `Message` / `ErrorCode`, and keeps every entry in `Errors`. Only
when the body has no `responseStatus` are the top-level `message` and
`errorCode` read. `Request failed (HTTP <status>)` is the last fallback, used
when the body says nothing (for example a 500 page that is not JSON).

`RetryAfterSeconds` (`int?`) is the answer's `Retry-After` header in whole
seconds — the number itself, or the seconds until the HTTP date it names (never
below 0). It is `null` when the header is absent or unreadable. A 429 carries
it, for example `CM-ERRORS-LOGGING-003` from `WriteLogsAsync` when the project's
per-minute log quota is used up:

```csharp
catch (NorbixException ex) when (ex.HttpStatus == 429)
{
    await Task.Delay(TimeSpan.FromSeconds(ex.RetryAfterSeconds ?? 60));
    // send the entries again
}
```

| Code | Meaning |
| --- | --- |
| `NORBIX_NOT_AUTHENTICATED` | No `ApiKey`, `BearerToken`, or env var, and `LoginAsync` was not called. |
| `NORBIX_ACCOUNT_SCOPE_REQUIRED` | Account-scoped endpoint called without `AccountId`. |
| `NORBIX_MISSING_PATH_PARAM` | A `{token}` in the route was not provided on the request DTO. |
| `NORBIX_NETWORK_ERROR` | HTTP failed (timeout, connection reset, DNS). |

### Breaking change — a refused call now throws

The gateway answers a business refusal (an unknown id, a rule that says no)
with **HTTP 200** and `responseStatus.isSuccess = false`. The SDK used to hand
that answer back as a normal value, so code carried on as if the call had
worked. It now throws a `NorbixException` with `HttpStatus = 200` and the
gateway's message and error code.

If your code checked `res.ResponseStatus.IsSuccess` itself, move that check into
a `try / catch`. Endpoints that answer with raw bytes rather than a document
(file download, the public file link) are not JSON and are unchanged.

## How It Stays in Sync With the Backend

The source of truth is `src/Norbix.Sdk.Types/Generated/Api.dtos.cs` and `src/Norbix.Sdk.Types/Generated/Hub.dtos.cs`. They are regenerated from a running gateway with `python3 scripts/sync-types.py --api <api url> --hub <hub url>` (see [CONTRIBUTING.md](./CONTRIBUTING.md#regenerate-the-dto-files)); a non-empty `git diff` after a run is a real contract change.

A Roslyn source generator walks every `[NorbixRoute]` DTO and emits:

- flat modules on the client (`client.Database`, `client.Membership`, ...)
- one module class per endpoint group
- one strongly typed async method per endpoint
- an internal endpoint catalog used by the coverage tests

CI fails if request/response snapshots drift, so stale DTOs or broken generated endpoints are caught during tests.

## Development

```bash
dotnet restore
dotnet build
dotnet test
```

Conventional commits are required. The `release-preview` workflow comments on every PR with the next version it would cut.

## NuGet configuration (.nuget)

This repo contains two NuGet configuration files:

- `nuget.config`: restore sources + package source mapping (CI and local restore)
- `.nuget/NuGet.config`: sets `defaultPushSource` to help avoid accidentally pushing to the wrong feed when running `dotnet nuget push` locally

## Releases

Pushes to `main` are released to NuGet by [semantic-release](https://github.com/semantic-release/semantic-release) with `@semantic-release/exec` calling `dotnet pack` and `dotnet nuget push`. `next` and `beta` branches publish prereleases.

## License

MIT — see [LICENSE](./LICENSE).
