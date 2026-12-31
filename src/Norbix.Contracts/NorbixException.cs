using Norbix.Sdk.Types;

namespace Norbix.Sdk;

/// <summary>
/// Exception thrown by the SDK for both server- and client-side failures.
/// Mirrors the TypeScript SDK's <c>NorbixError</c>: a <see cref="StatusCode"/>
/// (or 0 for client-only failures), a structured <see cref="Code"/>, and the
/// raw response payload when available.
/// </summary>
public class NorbixException : Exception
{
    /// <summary>HTTP status from the gateway. <c>0</c> when the failure was client-side.</summary>
    public int StatusCode { get; }

    /// <summary>Structured error code. Either a ServiceStack error code from the gateway
    /// or one of the SDK's well-known <c>NORBIX_*</c> codes.</summary>
    public string? Code { get; }

    /// <summary>Per-field validation errors when present.</summary>
    public IReadOnlyList<ResponseError> FieldErrors { get; }

    /// <summary>The URL the SDK was about to call (or did call) when the error happened.</summary>
    public string? Url { get; }

    /// <summary>Raw response body, parsed as JSON when possible.</summary>
    public object? RawBody { get; }

    /// <summary>Same value as <see cref="StatusCode"/>. The name every Norbix SDK uses for it.</summary>
    public int HttpStatus => StatusCode;

    /// <summary>Same value as <see cref="Code"/>. The name every Norbix SDK uses for it.</summary>
    public string? ErrorCode => Code;

    /// <summary>Same list as <see cref="FieldErrors"/>. The name every Norbix SDK uses for it.</summary>
    public IReadOnlyList<ResponseError> Errors => FieldErrors;

    /// <summary>Same value as <see cref="RawBody"/> — the answer as it arrived.</summary>
    public object? Body => RawBody;

    /// <summary>
    /// Seconds to wait before sending again, from the answer's <c>Retry-After</c>
    /// header: the number itself, or the seconds until the HTTP date it names
    /// (never below 0). <c>null</c> when the header is absent or unreadable.
    /// A 429 <c>CM-ERRORS-LOGGING-003</c> from <c>WriteLogsAsync</c> carries it.
    /// </summary>
    public int? RetryAfterSeconds { get; }

    public NorbixException(
        string message,
        int statusCode = 0,
        string? code = null,
        IReadOnlyList<ResponseError>? fieldErrors = null,
        string? url = null,
        object? rawBody = null,
        Exception? innerException = null,
        int? retryAfterSeconds = null)
        : base(message, innerException)
    {
        StatusCode = statusCode;
        Code = code;
        FieldErrors = fieldErrors ?? Array.Empty<ResponseError>();
        Url = url;
        RawBody = rawBody;
        RetryAfterSeconds = retryAfterSeconds;
    }

    /// <summary>
    /// True when this is the "e-mail not verified" sign-in refusal
    /// (<see cref="NorbixErrorCodes.EmailNotVerified"/>): the password was right,
    /// but the project blocks sign-in until the user opened the verification link.
    /// Show "check your inbox" and offer
    /// <c>Membership.ResendEmailAddressVerificationAsync</c>.
    /// </summary>
    public bool IsEmailNotVerified =>
        Code == NorbixErrorCodes.EmailNotVerified
        || FieldErrors.Any(e => e.ErrorCode == NorbixErrorCodes.EmailNotVerified);
}

/// <summary>Stable string codes the SDK uses for client-side errors.</summary>
public static class NorbixErrorCodes
{
    public const string NotAuthenticated = "NORBIX_NOT_AUTHENTICATED";
    public const string AccountScopeRequired = "NORBIX_ACCOUNT_SCOPE_REQUIRED";
    public const string MissingPathParam = "NORBIX_MISSING_PATH_PARAM";
    public const string NetworkError = "NORBIX_NETWORK_ERROR";

    /// <summary>A cloud function received a body that is not a Norbix code function envelope.</summary>
    public const string InvalidFunctionEvent = "NORBIX_FUNCTION_EVENT_INVALID";

    /// <summary>A cloud function received an envelope with a <c>specVersion</c> this SDK does not read.</summary>
    public const string UnsupportedFunctionEvent = "NORBIX_FUNCTION_EVENT_UNSUPPORTED";

    /// <summary>
    /// Gateway code of the password sign-in refusal (HTTP 401) while the
    /// project requires a verified e-mail address and this user's address is not
    /// verified yet. Test for it with <see cref="IsEmailNotVerified"/>.
    /// </summary>
    public const string EmailNotVerified = "CM-ERRORS-MEMBERSHIP-USERS-052";

    /// <summary>
    /// Gateway code of a password sign-in (HTTP 401) that stopped at the second
    /// step: the password was right, a 6-digit code was e-mailed, nobody is
    /// signed in yet. Raised as <see cref="NorbixSignInCodeException"/>,
    /// <see cref="NorbixSignInCodeKind.CodeNeeded"/>.
    /// </summary>
    public const string SignInCodeNeeded = "CM-ERRORS-MEMBERSHIP-USERS-055";

    /// <summary>The sign-in code is wrong, used or older than 10 minutes (HTTP 401). <see cref="NorbixSignInCodeKind.WrongCode"/>.</summary>
    public const string SignInCodeWrong = "CM-ERRORS-MEMBERSHIP-USERS-056";

    /// <summary>Five wrong sign-in codes: code sign-in is locked for 30 minutes (HTTP 401). <see cref="NorbixSignInCodeKind.Locked"/>.</summary>
    public const string SignInCodeLocked = "CM-ERRORS-MEMBERSHIP-USERS-057";

    /// <summary>Five sign-in codes were sent within 30 minutes (HTTP 401). <see cref="NorbixSignInCodeKind.TooManyCodes"/>.</summary>
    public const string SignInCodeTooMany = "CM-ERRORS-MEMBERSHIP-USERS-058";

    /// <summary>The project cannot send the sign-in code e-mail right now (HTTP 401). <see cref="NorbixSignInCodeKind.CannotSend"/>.</summary>
    public const string SignInCodeCannotSend = "CM-ERRORS-MEMBERSHIP-USERS-059";

    /// <summary>
    /// Gateway code of a social sign-in (the ID-token call or the code
    /// exchange, HTTP 409) that stopped because a password account already has
    /// the e-mail: <c>Context</c> carries <c>Reason</c> <c>merge_required</c>,
    /// the <c>Ticket</c>, <c>Provider</c>, the masked <c>Email</c> and
    /// <c>NextStep</c>. Read it with <c>NorbixSocialMergeRequired.FromError</c>;
    /// finish with <c>MergeSocialSignInAsync</c>.
    /// </summary>
    public const string SocialMergeRequired = "CM-ERRORS-MEMBERSHIP-068";

    /// <summary>The merge step was refused: wrong password (HTTP 401). <c>Context["AttemptsLeft"]</c> counts down from 4; at 0 the ticket is spent.</summary>
    public const string SocialMergeWrongPassword = "CM-ERRORS-MEMBERSHIP-069";

    /// <summary>The merge ticket is unknown, used up, expired, of another provider, or the PKCE verifier is wrong or missing (HTTP 400): start the sign-in again.</summary>
    public const string SocialMergeTicketInvalid = "CM-ERRORS-MEMBERSHIP-070";

    /// <summary>True when <paramref name="error"/> is the "e-mail not verified" sign-in refusal (<see cref="EmailNotVerified"/>).</summary>
    public static bool IsEmailNotVerified(Exception? error) =>
        error is NorbixException { IsEmailNotVerified: true };

    /// <summary>
    /// True when <paramref name="error"/> is an answer of the second sign-in step
    /// (<see cref="NorbixSignInCodeException"/>). The same as <c>error is NorbixSignInCodeException</c>.
    /// </summary>
    public static bool IsSignInCode(Exception? error) => error is NorbixSignInCodeException;

    /// <summary>
    /// The <see cref="NorbixSignInCodeKind"/> of a gateway error code, or
    /// <c>null</c> when the code is not one of the five sign-in code answers.
    /// </summary>
    public static NorbixSignInCodeKind? SignInCodeKindOf(string? code) => code switch
    {
        SignInCodeNeeded => NorbixSignInCodeKind.CodeNeeded,
        SignInCodeWrong => NorbixSignInCodeKind.WrongCode,
        SignInCodeLocked => NorbixSignInCodeKind.Locked,
        SignInCodeTooMany => NorbixSignInCodeKind.TooManyCodes,
        SignInCodeCannotSend => NorbixSignInCodeKind.CannotSend,
        _ => null,
    };
}
