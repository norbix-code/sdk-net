using Norbix.Sdk.Types;

namespace Norbix.Sdk;

/// <summary>
/// What the second sign-in step said, for a project that asks for an e-mailed
/// code after the password (project setting <c>RequireSignInEmailCode</c>).
/// </summary>
public enum NorbixSignInCodeKind
{
    /// <summary>
    /// The password was right, a 6-digit code was e-mailed, nobody is signed in
    /// yet. Ask for the code and send the same user name and password again with
    /// <c>SignInCode</c>. The same request without a code sends a new one (not
    /// within 30 seconds of the last). Gateway code <see cref="NorbixErrorCodes.SignInCodeNeeded"/>.
    /// </summary>
    CodeNeeded,

    /// <summary>The code is wrong, used or older than 10 minutes. Let the user type again. <see cref="NorbixErrorCodes.SignInCodeWrong"/>.</summary>
    WrongCode,

    /// <summary>Five wrong codes: code sign-in is locked for 30 minutes. <see cref="NorbixErrorCodes.SignInCodeLocked"/>.</summary>
    Locked,

    /// <summary>Five codes were sent within 30 minutes; wait before asking for another. <see cref="NorbixErrorCodes.SignInCodeTooMany"/>.</summary>
    TooManyCodes,

    /// <summary>The project cannot send the e-mail right now; nobody can sign in with a password. <see cref="NorbixErrorCodes.SignInCodeCannotSend"/>.</summary>
    CannotSend,
}

/// <summary>
/// A password sign-in (<c>LoginAsync</c>) stopped at the second step: the
/// gateway answered HTTP 401 with one of the codes
/// <c>CM-ERRORS-MEMBERSHIP-USERS-055</c> … <c>-059</c>. It is still a
/// <see cref="NorbixException"/>, so an older <c>catch (NorbixException)</c>
/// keeps working; <see cref="Kind"/> says which answer it is. For
/// <see cref="NorbixSignInCodeKind.CodeNeeded"/>, <see cref="Method"/> is how
/// the code travels (<c>EmailCode</c>) and <see cref="SentTo"/> is the masked
/// address (<c>to•••@example.com</c>) to show the user.
/// </summary>
/// <remarks>
/// The SDK never keeps the password: the app holds it in memory until the code
/// is typed, then calls <c>LoginAsync</c> again with <c>SignInCode</c>.
/// </remarks>
public sealed class NorbixSignInCodeException : NorbixException
{
    /// <summary>Which answer of the second sign-in step this is.</summary>
    public NorbixSignInCodeKind Kind { get; }

    /// <summary>How the code travels. <c>EmailCode</c> today. Set for <see cref="NorbixSignInCodeKind.CodeNeeded"/>.</summary>
    public string? Method { get; }

    /// <summary>The masked address the code went to. Set for <see cref="NorbixSignInCodeKind.CodeNeeded"/>.</summary>
    public string? SentTo { get; }

    public NorbixSignInCodeException(
        string message,
        NorbixSignInCodeKind kind,
        string? method = null,
        string? sentTo = null,
        int statusCode = 401,
        string? code = null,
        IReadOnlyList<ResponseError>? fieldErrors = null,
        string? url = null,
        object? rawBody = null,
        Exception? innerException = null,
        int? retryAfterSeconds = null)
        : base(message, statusCode, code, fieldErrors, url, rawBody, innerException, retryAfterSeconds)
    {
        Kind = kind;
        Method = string.IsNullOrEmpty(method) ? null : method;
        SentTo = string.IsNullOrEmpty(sentTo) ? null : sentTo;
    }
}
