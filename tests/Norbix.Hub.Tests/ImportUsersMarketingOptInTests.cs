using System.Text.Json;
using Norbix.Sdk.Tests.Helpers;
using Norbix.Sdk.Types.Hub;
using NUnit.Framework;

namespace Norbix.Hub.Tests;

/// <summary>
/// A user import row carries the person's marketing choice
/// (<c>marketingOptIn</c>). Leave it out and the person starts with marketing
/// off: the field is then not in the row. Nothing leaves the process.
/// </summary>
[TestFixture]
public sealed class ImportUsersMarketingOptInTests
{
    [Test]
    public async Task Import_rows_send_the_choice_only_when_set()
    {
        using var fixture = NorbixTestFixture.Create(o => o.BearerToken = "test-bearer");
        fixture.RespondNext(new { result = new { dryRun = true, received = 2 } });

        await fixture.Client.Membership.ImportUsersAsync(
            new ImportUsersRequest
            {
                DryRun = true,
                Users =
                [
                    new ImportUserRowDto { Email = "ada@example.test", MarketingOptIn = true },
                    new ImportUserRowDto { Email = "grace@example.test" },
                ],
            }
        );

        var sent = fixture.LastRequest!;
        Assert.That(sent.Method, Is.EqualTo("POST"));
        Assert.That(sent.Path, Is.EqualTo("/v2/membership/users/import"));
        var users = JsonSerializer.SerializeToElement(sent.Body).GetProperty("users");
        Assert.That(users[0].GetProperty("marketingOptIn").GetBoolean(), Is.True);
        Assert.That(users[1].TryGetProperty("marketingOptIn", out _), Is.False);
    }
}
