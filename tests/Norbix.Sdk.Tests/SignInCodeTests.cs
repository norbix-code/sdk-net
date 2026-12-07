using System.Net;

using Norbix.Sdk;
using Norbix.Sdk.Auth;
using Norbix.Sdk.Tests.Helpers;

using NUnit.Framework;

namespace Norbix.Sdk.Tests;

/// <summary>
/// The second sign-in step of a project that asks for an e-mailed code after
/// the password (project setting <c>RequireSignInEmailCode</c>). No new routes:
/// the password sign-in answers HTTP 401 <c>CM-ERRORS-MEMBERSHIP-USERS-055</c>,
/// and the same request is sent again with <c>meta.signInCode</c>. The 055 body
/// below is the gateway's real answer. Nothing leaves the process.
/// </summary>
[TestFixture]
public sealed class SignInCodeTests
{
    private const string CodeNeededBody =
        """{"responseStatus":{"errorCode":"CM-ERRORS-MEMBERSHIP-USERS-055","message":"A sign-in code was sent to to•••@bookclub.example. Enter it to finish signing in.","stackTrace":"\n","meta":{"method":"EmailCode","sentTo":"to•••@bookclub.example"}}}""";

    private static NorbixTestFixture Fixture() =>
        NorbixTestFixture.Create(o =>
        {
            o.ApiKey = null;
            o.ProjectId = "p1";
        });

    private static LoginCredentials TomBaker(string? signInCode = null) => new()
    {
        UserName = "tom.baker@bookclub.example",
        Password = "pw",
        SignInCode = signInCode,
    };

    [Test]
    public void A_right_password_without_a_code_is_code_needed_with_the_method_and_the_masked_address()
    {
        using var fixture = Fixture();
        fixture.RespondText("/auth", CodeNeededBody, HttpStatusCode.Unauthorized, "application/json");

        // Caught as the SDK's existing error type: an older catch keeps working.
        var error = Assert.ThrowsAsync(
            Is.InstanceOf<NorbixException>(),
            () => fixture.Client.LoginAsync(TomBaker()));

        Assert.That(error, Is.TypeOf<NorbixSignInCodeException>());
        Assert.That(NorbixErrorCodes.IsSignInCode(error), Is.True);
        var stopped = (NorbixSignInCodeException)error!;
        Assert.Multiple(() =>
        {
            Assert.That(stopped.Kind, Is.EqualTo(NorbixSignInCodeKind.CodeNeeded));
            Assert.That(stopped.Method, Is.EqualTo("EmailCode"));
            Assert.That(stopped.SentTo, Is.EqualTo("to•••@bookclub.example"));
            Assert.That(stopped.Code, Is.EqualTo(NorbixErrorCodes.SignInCodeNeeded));
            Assert.That(stopped.ErrorCode, Is.EqualTo("CM-ERRORS-MEMBERSHIP-USERS-055"));
            Assert.That(stopped.StatusCode, Is.EqualTo(401));
            Assert.That(stopped.HttpStatus, Is.EqualTo(401));
            Assert.That(
                stopped.Message,
                Is.EqualTo("A sign-in code was sent to to•••@bookclub.example. Enter it to finish signing in."));
            Assert.That(stopped.IsEmailNotVerified, Is.False);
            Assert.That(fixture.Client.IsAuthenticated, Is.False);
            // One request: a 401 on the sign-in is never retried (a retry would send a second code).
            Assert.That(fixture.RecordedRequests, Has.Count.EqualTo(1));
            Assert.That(fixture.LastRequest!.Headers.ContainsKey("Authorization"), Is.False);
        });
    }

    [TestCase("056", NorbixSignInCodeKind.WrongCode)]
    [TestCase("057", NorbixSignInCodeKind.Locked)]
    [TestCase("058", NorbixSignInCodeKind.TooManyCodes)]
    [TestCase("059", NorbixSignInCodeKind.CannotSend)]
    public void The_other_answers_carry_their_kind(string number, NorbixSignInCodeKind kind)
    {
        using var fixture = Fixture();
        fixture.RespondNext(
            new
            {
                responseStatus = new
                {
                    errorCode = "CM-ERRORS-MEMBERSHIP-USERS-" + number,
                    message = "The gateway says why.",
                    stackTrace = "\n",
                },
            },
            HttpStatusCode.Unauthorized);

        var error = Assert.ThrowsAsync<NorbixSignInCodeException>(
            () => fixture.Client.LoginAsync(TomBaker("123456")));

        Assert.Multiple(() =>
        {
            Assert.That(error!.Kind, Is.EqualTo(kind));
            Assert.That(error.Method, Is.Null);
            Assert.That(error.SentTo, Is.Null);
            Assert.That(error.Message, Is.EqualTo("The gateway says why."));
            Assert.That(error.Code, Is.EqualTo("CM-ERRORS-MEMBERSHIP-USERS-" + number));
            Assert.That(error.StatusCode, Is.EqualTo(401));
            Assert.That(NorbixErrorCodes.SignInCodeKindOf(error.Code), Is.EqualTo(kind));
            Assert.That(fixture.RecordedRequests, Has.Count.EqualTo(1));
        });
    }

    [Test]
    public void The_code_is_read_from_the_errors_list_too()
    {
        using var fixture = Fixture();
        fixture.RespondNext(
            new
            {
                responseStatus = new
                {
                    errorCode = "Unauthorized",
                    message = "A sign-in code was sent.",
                    errors = new object[]
                    {
                        new
                        {
                            errorCode = "CM-ERRORS-MEMBERSHIP-USERS-055",
                            message = "A sign-in code was sent.",
                            meta = new { method = "EmailCode", sentTo = "an•••@bookclub.example" },
                        },
                    },
                },
            },
            HttpStatusCode.Unauthorized);

        var error = Assert.ThrowsAsync<NorbixSignInCodeException>(
            () => fixture.Client.LoginAsync(TomBaker()));

        Assert.Multiple(() =>
        {
            Assert.That(error!.Kind, Is.EqualTo(NorbixSignInCodeKind.CodeNeeded));
            Assert.That(error.Code, Is.EqualTo(NorbixErrorCodes.SignInCodeNeeded));
            Assert.That(error.Method, Is.EqualTo("EmailCode"));
            Assert.That(error.SentTo, Is.EqualTo("an•••@bookclub.example"));
        });
    }

    [Test]
    public void A_wrong_password_stays_the_plain_error()
    {
        using var fixture = Fixture();
        fixture.RespondNext(
            new { responseStatus = new { errorCode = "Unauthorized", message = "Invalid Username or Password" } },
            HttpStatusCode.Unauthorized);

        var error = Assert.ThrowsAsync<NorbixException>(
            () => fixture.Client.LoginAsync(new LoginCredentials { UserName = "tom", Password = "nope" }));

        Assert.Multiple(() =>
        {
            Assert.That(error, Is.TypeOf<NorbixException>());
            Assert.That(NorbixErrorCodes.IsSignInCode(error), Is.False);
            Assert.That(error!.Code, Is.EqualTo("Unauthorized"));
            Assert.That(error.StatusCode, Is.EqualTo(401));
            Assert.That(fixture.RecordedRequests, Has.Count.EqualTo(1));
        });
    }

    [Test]
    public void The_same_code_on_another_status_is_not_a_sign_in_code_answer()
    {
        using var fixture = Fixture();
        fixture.RespondNext(
            new { responseStatus = new { errorCode = "CM-ERRORS-MEMBERSHIP-USERS-055", message = "No." } },
            HttpStatusCode.BadRequest);

        var error = Assert.ThrowsAsync<NorbixException>(() => fixture.Client.LoginAsync(TomBaker()));

        Assert.That(error, Is.TypeOf<NorbixException>());
    }

    [Test]
    public void The_five_codes_and_their_kinds()
    {
        Assert.Multiple(() =>
        {
            Assert.That(NorbixErrorCodes.SignInCodeNeeded, Is.EqualTo("CM-ERRORS-MEMBERSHIP-USERS-055"));
            Assert.That(NorbixErrorCodes.SignInCodeWrong, Is.EqualTo("CM-ERRORS-MEMBERSHIP-USERS-056"));
            Assert.That(NorbixErrorCodes.SignInCodeLocked, Is.EqualTo("CM-ERRORS-MEMBERSHIP-USERS-057"));
            Assert.That(NorbixErrorCodes.SignInCodeTooMany, Is.EqualTo("CM-ERRORS-MEMBERSHIP-USERS-058"));
            Assert.That(NorbixErrorCodes.SignInCodeCannotSend, Is.EqualTo("CM-ERRORS-MEMBERSHIP-USERS-059"));
            Assert.That(NorbixErrorCodes.SignInCodeKindOf("CM-ERRORS-MEMBERSHIP-USERS-052"), Is.Null);
            Assert.That(NorbixErrorCodes.SignInCodeKindOf(null), Is.Null);
            Assert.That(NorbixErrorCodes.IsSignInCode(null), Is.False);
            Assert.That(NorbixErrorCodes.IsSignInCode(new InvalidOperationException()), Is.False);
        });
    }

    [Test]
    public async Task The_second_request_sends_the_code_in_meta_and_keeps_the_callers_own_meta()
    {
        using var fixture = Fixture();
        fixture.Respond("/auth", new { bearerToken = "header.payload.signature", sessionId = "sess-1", userId = "usr_1" });
        var credentials = new LoginCredentials
        {
            UserName = "tom",
            Password = "pw",
            SignInCode = "123456",
            Meta = new Dictionary<string, string> { ["device"] = "phone" },
        };

        var session = await fixture.Client.LoginAsync(credentials);

        Assert.Multiple(() =>
        {
            Assert.That(session.BearerToken, Is.EqualTo("header.payload.signature"));
            Assert.That(
                fixture.LastRequest!.Body,
                Is.EqualTo(new Dictionary<string, object?>
                {
                    ["provider"] = "credentials",
                    ["userName"] = "tom",
                    ["password"] = "pw",
                    ["rememberMe"] = false,
                    ["meta"] = new Dictionary<string, object?> { ["device"] = "phone", ["signInCode"] = "123456" },
                }));
            // The caller's own dictionary is left as it was.
            Assert.That(credentials.Meta, Is.EqualTo(new Dictionary<string, string> { ["device"] = "phone" }));
            Assert.That(fixture.RecordedRequests, Has.Count.EqualTo(1));
        });
    }

    [Test]
    public async Task The_code_alone_makes_the_meta()
    {
        using var fixture = Fixture();
        fixture.Respond("/auth", new { bearerToken = "jwt" });

        await fixture.Client.LoginAsync(TomBaker("123456"));

        Assert.That(
            fixture.LastRequest!.Body,
            Is.EqualTo(new Dictionary<string, object?>
            {
                ["provider"] = "credentials",
                ["userName"] = "tom.baker@bookclub.example",
                ["password"] = "pw",
                ["rememberMe"] = false,
                ["meta"] = new Dictionary<string, object?> { ["signInCode"] = "123456" },
            }));
    }

    [TestCase(null)]
    [TestCase("")]
    public async Task No_code_sends_the_body_as_before(string? signInCode)
    {
        using var fixture = Fixture();
        fixture.Respond("/auth", new { bearerToken = "jwt" });

        await fixture.Client.LoginAsync(TomBaker(signInCode));

        Assert.That(
            fixture.LastRequest!.Body,
            Is.EqualTo(new Dictionary<string, object?>
            {
                ["provider"] = "credentials",
                ["userName"] = "tom.baker@bookclub.example",
                ["password"] = "pw",
                ["rememberMe"] = false,
            }));
    }

    [Test]
    public async Task No_code_keeps_the_callers_meta_as_it_is()
    {
        using var fixture = Fixture();
        fixture.Respond("/auth", new { bearerToken = "jwt" });

        await fixture.Client.LoginAsync(new LoginCredentials
        {
            UserName = "tom",
            Password = "pw",
            Meta = new Dictionary<string, string> { ["device"] = "phone" },
        });

        Assert.That(
            fixture.LastRequest!.Body,
            Is.EqualTo(new Dictionary<string, object?>
            {
                ["provider"] = "credentials",
                ["userName"] = "tom",
                ["password"] = "pw",
                ["rememberMe"] = false,
                ["meta"] = new Dictionary<string, object?> { ["device"] = "phone" },
            }));
    }
}
