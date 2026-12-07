namespace Norbix.Sdk.Auth;

/// <summary>
/// Credentials accepted by the SDK login helper. Mirrors the
/// gateway's <c>Authenticate</c> request DTO but without the ServiceStack
/// types in its public surface.
/// </summary>
public sealed class LoginCredentials
{
    /// <summary>Auth provider, e.g. <c>"credentials"</c>. Defaults to <c>"credentials"</c>.</summary>
    public string Provider { get; set; } = "credentials";

    public string? UserName { get; set; }
    public string? Password { get; set; }
    /// <summary>
    /// Keep the user signed in for longer. <c>false</c> (the default, sent
    /// when empty): the sign-in lasts 12 hours, sliding. <c>true</c>: 30 days,
    /// sliding. Never more than 90 days from the sign-in.
    /// </summary>
    public bool? RememberMe { get; set; }

    /// <summary>OAuth-style access token + secret, used for federated providers.</summary>
    public string? AccessToken { get; set; }
    public string? AccessTokenSecret { get; set; }

    /// <summary>
    /// The 6-digit code of the second sign-in step, for a project that asks for
    /// an e-mailed code after the password. The first call (no code) throws
    /// <see cref="NorbixSignInCodeException"/> (<see cref="NorbixSignInCodeKind.CodeNeeded"/>);
    /// send the same user name and password again with the code. Sent as
    /// <c>meta.signInCode</c>, next to anything in <see cref="Meta"/>; never as
    /// a field of its own.
    /// </summary>
    public string? SignInCode { get; set; }

    public Dictionary<string, string>? Meta { get; set; }
}

/// <summary>Result returned by the SDK login helper.</summary>
public sealed class LoginResponse
{
    public string? BearerToken { get; set; }
    public string? RefreshToken { get; set; }
    public string? UserId { get; set; }
    public string? UserName { get; set; }
    public string? DisplayName { get; set; }
    public string? SessionId { get; set; }

    /// <summary>
    /// Extra values the gateway attaches to the sign-in answer, e.g.
    /// <c>credentialVersion</c> — the version of the credential that was used
    /// (it changes when the password is changed or reset).
    /// </summary>
    public Dictionary<string, string>? Meta { get; set; }

    /// <summary>
    /// True when the typed password breaks the project's current password rules
    /// (the rules got stricter after the password was set): the gateway answers
    /// <c>meta.passwordChangeRequired = "true"</c>. The sign-in still succeeded;
    /// send the user to change their password. False when the key is absent.
    /// </summary>
    public bool PasswordChangeRequired =>
        Meta is not null
        && Meta.TryGetValue("passwordChangeRequired", out var value)
        && value == "true";

    public Dictionary<string, object?>? Extras { get; set; }
}
