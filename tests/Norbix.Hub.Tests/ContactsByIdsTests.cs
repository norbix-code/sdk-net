using Norbix.Sdk.Tests.Helpers;
using Norbix.Sdk.Types.Hub;
using NUnit.Framework;
using VerifyNUnit;

namespace Norbix.Hub.Tests;

/// <summary>
/// Review batch 6: the contacts list looks contacts up by exact ids — contact ids
/// (<c>ct_…</c>) or login ids (<c>usr_…</c>), at most 200 — so a screen can name the
/// <c>usr_…</c> ids it shows in one call. Each id is its own query entry. Nothing leaves
/// the process.
/// </summary>
[TestFixture]
public sealed class ContactsByIdsTests
{
    [Test]
    public async Task Get_all_contacts_sends_each_id_as_its_own_query_entry()
    {
        using var fixture = NorbixTestFixture.Create();
        fixture.RespondNext(new { items = Array.Empty<object>() });

        await fixture.Client.Membership.GetAllContactsAsync(
            new GetAllContacts
            {
                Ids = ["ct_3dmq99Q8Qqk93jitChgNGW", "usr_2R5So1Lbfc7MNr5lkY522S"],
                PageSize = 2,
            }
        );

        var settings = VerifyConfig.VerifySettings;
        settings.UseFileName("ContactsByIdsTests.GetAllContactsByIds");
        await Verifier.Verify(new { Sent = fixture.LastRequest }, settings);
    }
}
