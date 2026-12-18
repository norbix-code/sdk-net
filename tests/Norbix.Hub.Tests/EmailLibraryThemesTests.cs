using Norbix.Sdk.Tests.Helpers;
using Norbix.Sdk.Types.Hub;
using NUnit.Framework;
using VerifyNUnit;

namespace Norbix.Hub.Tests;

/// <summary>
/// Email Templates Library restyle: system templates come in five themes — Modern and
/// Midnight next to Text, Branded and Creative. The SDK reads enums strictly, so a list
/// row with a theme it does not know would fail the whole call. Nothing leaves the process.
/// </summary>
[TestFixture]
public sealed class EmailLibraryThemesTests
{
    [Test]
    public async Task System_template_list_reads_modern_and_midnight_rows()
    {
        using var fixture = NorbixTestFixture.Create();
        fixture.RespondNext(new
        {
            list = new
            {
                items = new object[]
                {
                    new { id = "tpl_modern", displayName = "Receipt", theme = "Modern" },
                    new { id = "tpl_midnight", displayName = "Black Friday", theme = "Midnight" },
                },
                hasMore = false,
                hasPrevious = false,
            },
        });

        var response = await fixture.Client.Notifications.GetSystemEmailTemplatesAsync(
            new GetSystemEmailTemplates()
        );

        var settings = VerifyConfig.VerifySettings;
        settings.UseFileName("EmailLibraryThemesTests.SystemTemplateListThemes");
        await Verifier.Verify(
            new
            {
                Read = response!.List!.Items!.Select(t => new { t.Id, t.Theme }),
                Values = Enum.GetNames<SystemEmailTemplateTheme>(),
            },
            settings
        );
    }
}
