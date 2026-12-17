using Norbix.Sdk.Tests.Helpers;
using Norbix.Sdk.Types.Hub;
using NUnit.Framework;
using VerifyNUnit;

namespace Norbix.Hub.Tests;

/// <summary>
/// Project home: the support case list takes a project (<c>pr_…</c>) and a "needs you"
/// filter as query values, and a case row says who wrote last. Nothing leaves the process.
/// </summary>
[TestFixture]
public sealed class SupportCaseFiltersTests
{
    [Test]
    public async Task Get_support_cases_sends_the_project_and_needs_you_filters()
    {
        using var fixture = NorbixTestFixture.Create();
        fixture.RespondNext(
            new
            {
                list = new
                {
                    items = new[]
                    {
                        new
                        {
                            viewId = "sup_2KXqEEG3gA3rXiSnJjmYJR",
                            projectId = "pr_3dmq99Q8Qqk93jitChgNGW",
                            status = "WaitingOnCustomer",
                            lastMessageAuthorKind = "Staff",
                        },
                    },
                    hasMore = false,
                },
            }
        );

        var response = await fixture.Client.Support.GetSupportCasesAsync(
            new GetSupportCases { ProjectId = "pr_3dmq99Q8Qqk93jitChgNGW", NeedsCustomer = true }
        );

        var settings = VerifyConfig.VerifySettings;
        settings.UseFileName("SupportCaseFiltersTests.GetSupportCasesFiltered");
        await Verifier.Verify(
            new
            {
                Sent = fixture.LastRequest,
                LastMessageAuthorKind = response!.List!.Items[0].LastMessageAuthorKind,
            },
            settings
        );
    }
}
