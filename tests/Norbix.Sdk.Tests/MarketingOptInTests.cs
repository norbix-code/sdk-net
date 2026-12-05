using System.Text.Json;
using Norbix.Sdk.Tests.Helpers;
using Norbix.Sdk.Types.Api;
using NUnit.Framework;

namespace Norbix.Sdk.Tests;

/// <summary>
/// The person's marketing choice on sign-up and on finishing an invitation
/// (<c>MarketingOptIn</c>). true = they agreed to news and offers. Leave it out
/// and the person starts with marketing off: the field is then not in the body
/// at all. Each test pins the verb, the full path and the body field.
/// </summary>
[TestFixture]
public sealed class MarketingOptInTests
{
    private static JsonElement Body(RecordedRequest? request) =>
        JsonSerializer.SerializeToElement(request!.Body);

    private static void AssertSent(RecordedRequest? sent, string path, bool? expected)
    {
        Assert.That(sent, Is.Not.Null);
        Assert.That(sent!.Method, Is.EqualTo("POST"));
        Assert.That(sent.Path, Is.EqualTo(path));
        var body = Body(sent);
        if (expected is null)
        {
            Assert.That(body.TryGetProperty("marketingOptIn", out _), Is.False);
        }
        else
        {
            Assert.That(body.GetProperty("marketingOptIn").GetBoolean(), Is.EqualTo(expected.Value));
        }
    }

    [TestCase(true)]
    [TestCase(false)]
    [TestCase(null)]
    public async Task Email_sign_up_sends_the_choice_only_when_set(bool? optIn)
    {
        using var fixture = NorbixTestFixture.Create(o => o.ApiKey = null);
        fixture.RespondNext(new { id = "usr_1" });

        await fixture.Client.Membership.SaveEmailUserAsync(
            new SaveEmailUser { Email = "ada@example.test", Password = "pw-1", MarketingOptIn = optIn });

        AssertSent(fixture.LastRequest, "/v2/membership/auth/register/email", optIn);
    }

    [TestCase(true)]
    [TestCase(null)]
    public async Task User_name_sign_up_sends_the_choice_only_when_set(bool? optIn)
    {
        using var fixture = NorbixTestFixture.Create(o => o.ApiKey = null);
        fixture.RespondNext(new { id = "usr_2" });

        await fixture.Client.Membership.SaveUserNameUserAsync(
            new SaveUserNameUser { UserName = "ada", Password = "pw-1", MarketingOptIn = optIn });

        AssertSent(fixture.LastRequest, "/v2/membership/auth/register/user-name", optIn);
    }

    [TestCase(true)]
    [TestCase(null)]
    public async Task Phone_sign_up_sends_the_choice_only_when_set(bool? optIn)
    {
        using var fixture = NorbixTestFixture.Create();
        fixture.RespondNext(new { id = "usr_3" });

        await fixture.Client.Membership.SavePhoneUserAsync(
            new SavePhoneUser { Phone = "+15550100", MarketingOptIn = optIn });

        AssertSent(fixture.LastRequest, "/v2/membership/auth/register/phone", optIn);
    }

    [TestCase(true)]
    [TestCase(null)]
    public async Task Finish_invitation_sends_the_choice_only_when_set(bool? optIn)
    {
        using var fixture = NorbixTestFixture.Create();
        fixture.RespondNext(new { });

        await fixture.Client.Membership.FinishInvitationAsync(
            new FinishInvitationRequest { Token = "inv-1", Password = "pw-1", MarketingOptIn = optIn });

        AssertSent(fixture.LastRequest, "/v2/membership/auth/invitation/finish", optIn);
    }

    [Test]
    public void The_choice_is_on_every_sign_up_request_but_not_on_update()
    {
        Assert.That(typeof(SaveNewUser).IsAssignableFrom(typeof(SaveEmailUser)), Is.True);
        Assert.That(typeof(SaveNewUser).IsAssignableFrom(typeof(SaveUserNameUser)), Is.True);
        Assert.That(typeof(SaveNewUser).IsAssignableFrom(typeof(SavePhoneUser)), Is.True);
        Assert.That(typeof(SaveNewUser).IsAssignableFrom(typeof(SaveGuestUser)), Is.True);
        Assert.That(typeof(SaveNewUser).IsAssignableFrom(typeof(SaveUserWithRolesBase)), Is.True);
        Assert.That(typeof(UpdateUserRequest).GetProperty(nameof(SaveNewUser.MarketingOptIn)), Is.Null);
    }
}
