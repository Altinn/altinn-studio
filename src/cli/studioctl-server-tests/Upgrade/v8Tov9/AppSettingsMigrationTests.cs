using System.Text;
using System.Text.Json;
using Altinn.Studio.Cli.Upgrade;
using Altinn.Studio.Cli.Upgrade.v8Tov9;
using Altinn.Studio.Common.Domain.App;

namespace Studioctl.Tests.Upgrade.v8Tov9;

public sealed class AppSettingsMigrationTests
{
    internal static async Task<MigrationResult> Apply(TempAppFolder app) =>
        app.Apply(await AppSettingsMigration.Plan(app.App, TestContext.Current.CancellationToken));

    [Fact]
    public void Independent_rules_share_one_edit_and_retain_unowned_bytes()
    {
        const string before = """
            {
              "AppSettings": {
                "UiFolder": "custom-path/",
                "EnforceDataTypeTaskId": "False"
              },
              // mælk
              "generalSettings": {
                "HostName": "secret-host",
                "Other": { "HostName": "keep" }
              },
              "FeatureManagement": {
                "JsonObjectInDataResponse": false, // obsolete
              }
            }
            """;
        const string after = """
            {
              "AppSettings": {
                "UiFolder": "custom-path/"
              },
              // mælk
              "generalSettings": {
                "Other": { "HostName": "keep" }
              },
              "FeatureManagement": {
              }
            }
            """;
        static byte[] Encode(string text) =>
            [.. Encoding.UTF8.Preamble, .. Encoding.UTF8.GetBytes(text.ReplaceLineEndings("\r\n"))];

        var bytes = Encode(before);
        var plan = AppSettingsMigration.Plan(
            [(AppPath.Parse("appsettings.json"), bytes)],
            TestContext.Current.CancellationToken
        );
        var edit = Assert.IsType<WorkspaceEdit.WriteFile>(Assert.Single(plan.Edits));
        Assert.Equal(Encode(before), edit.Expected);
        Assert.Equal(Encode(before), bytes);
        Assert.Equal(Encode(after), edit.Proposed);
        Assert.Equal(5, plan.Findings.Count);
        var hostName = plan.Findings[2];
        Assert.Equal("settings.removed", hostName.Code);
        Assert.Equal(UpgradeFindingKind.Warning, hostName.Kind);
        Assert.Equal(AppSettingsMigration.HostName, Assert.Single(hostName.Evidence).Symbol);

        var dataResponse = plan.Findings[3];
        Assert.Equal("settings.review", dataResponse.Code);
        Assert.Equal(UpgradeFindingKind.Warning, dataResponse.Kind);
        Assert.Contains($"{AppSettingsMigration.DataResponse} = false", dataResponse.Message, StringComparison.Ordinal);

        var enforceTaskId = plan.Findings[4];
        Assert.Equal("settings.review", enforceTaskId.Code);
        Assert.Equal(UpgradeFindingKind.Warning, enforceTaskId.Kind);
        Assert.Contains(
            $"{AppSettingsMigration.EnforceTaskId} = \"False\"",
            enforceTaskId.Message,
            StringComparison.Ordinal
        );
        Assert.DoesNotContain("secret-host", JsonSerializer.Serialize(plan.Findings));

        var repeat = AppSettingsMigration.Plan(
            [(AppPath.Parse("appsettings.json"), edit.Proposed)],
            TestContext.Current.CancellationToken
        );
        Assert.Empty(repeat.Edits);
        Assert.Equal(["settings.obsoletePaths", "settings.customPaths"], repeat.Findings.Select(f => f.Code));
    }

    [Fact]
    public void Group_by_action_across_files_without_hiding_manual_work()
    {
        var automatic =
            """
            {
              "GeneralSettings": {
                "HostName": "example"
              }
            }
            """u8.ToArray();
        var manual = """{"GeneralSettings":{"HostName":"example"}}"""u8.ToArray();
        var plan = AppSettingsMigration.Plan(
            [
                (AppPath.Parse("appsettings.Z.json"), automatic),
                (AppPath.Parse("appsettings.Shared.json"), manual),
                (AppPath.Parse("appsettings.A.json"), automatic),
            ],
            TestContext.Current.CancellationToken
        );

        Assert.Equal(["appsettings.A.json", "appsettings.Z.json"], plan.Edits.Select(e => e.Path.Value));
        var changed = plan.Findings.Where(f => f.Code == "settings.removed").ToArray();
        Assert.All(changed, f => Assert.Equal(UpgradeFindingKind.Warning, f.Kind));
        Assert.Equal(
            ["App/appsettings.A.json", "App/appsettings.Z.json"],
            changed.Select(f => Assert.Single(f.Evidence).Path.Value)
        );
        var blocked = Assert.Single(plan.Findings, f => f.Kind == UpgradeFindingKind.Manual);
        var blockedSite = Assert.Single(blocked.Evidence);
        Assert.Equal("App/appsettings.Shared.json", blockedSite.Path.Value);
        Assert.Equal("GeneralSettings:HostName", blockedSite.Symbol);
    }

    [Theory]
    [InlineData("\"HOSTNAME\": \"first\",\n\"HostName\": \"second\"")]
    [InlineData("\"HostName\": [1, 2]")]
    [InlineData("\"HostName\": { \"unowned\": 1 }")]
    public void Ambiguous_or_non_scalar_values_remain_for_manual_review(string properties)
    {
        var bytes = Encoding.UTF8.GetBytes("{\"GeneralSettings\": {\n" + properties + "\n}}");
        var plan = AppSettingsMigration.Plan(
            [(AppPath.Parse("appsettings.json"), bytes)],
            TestContext.Current.CancellationToken
        );
        Assert.Empty(plan.Edits);
        Assert.True(Assert.Single(plan.Findings).RequiresManualWork);
    }

    [Fact]
    public void Two_rules_in_one_section_compose_in_either_order()
    {
        var input =
            """
            {
              "Section": {
                "Keep": "æ", // unchanged
                "One": false,
                // independent comment
                "Two": "escaped \"quote\""
              }
            }
            """u8.ToArray();
        var expected =
            """
            {
              "Section": {
                "Keep": "æ" // unchanged
                // independent comment
              }
            }
            """u8.ToArray();

        static byte[] Remove(byte[] bytes, params string[] keys)
        {
            var document = Assert.IsType<AppSettingsDocument>(AppSettingsDocument.Read(bytes));
            var result = document.Remove(new HashSet<string>(keys, StringComparer.OrdinalIgnoreCase));
            Assert.Equal(keys.Length, result.Decisions.Count);
            Assert.All(result.Decisions, d => Assert.True(d.Removed));
            return Assert.IsType<byte[]>(result.Replacement);
        }

        const string first = "section:one";
        const string second = "Section:Two";
        Assert.Equal(expected, Remove(input, first, second));
        Assert.Equal(expected, Remove(input, second, first));
        Assert.Equal(expected, Remove(Remove(input, first), second));
        Assert.Equal(expected, Remove(Remove(input, second), first));
    }

    [Fact]
    public void A_conflicting_flattened_key_does_not_block_an_independent_change()
    {
        var input =
            """
            {
              "GeneralSettings:HostName": "other",
              "GeneralSettings": {
                "HostName": "example"
              },
              "FeatureManagement": {
                "JsonObjectInDataResponse": true
              }
            }
            """u8.ToArray();
        var result = AppSettingsMigration.Plan(
            [(AppPath.Parse("appsettings.json"), input)],
            TestContext.Current.CancellationToken
        );
        var edit = Assert.IsType<WorkspaceEdit.WriteFile>(Assert.Single(result.Edits));
        var bytes = edit.Proposed;
        var text = Encoding.UTF8.GetString(bytes);
        Assert.Contains("example", text);
        Assert.Contains("other", text);
        Assert.DoesNotContain("JsonObjectInDataResponse", text);
        var finding = Assert.Single(result.Findings, f => f.RequiresManualWork);
        Assert.Equal("GeneralSettings:HostName", Assert.Single(finding.Evidence).Symbol);
        var repeat = AppSettingsMigration.Plan(
            [(AppPath.Parse("appsettings.json"), bytes)],
            TestContext.Current.CancellationToken
        );
        Assert.Empty(repeat.Edits);
        Assert.Equal(finding.Code, Assert.Single(repeat.Findings).Code);
    }

    [Fact]
    public void Invalid_input_is_reported_without_editing_or_disclosing_contents()
    {
        var plan = AppSettingsMigration.Plan(
            [
                (AppPath.Parse("appsettings.A.json"), [0xFF, 0xFE]),
                (AppPath.Parse("appsettings.B.json"), "{\"AppSettings\":{\"EnforceDataTypeTaskId\":false"u8.ToArray()),
                (AppPath.Parse("appsettings.C.json"), "[{},{}]"u8.ToArray()),
                (
                    AppPath.Parse("appsettings.D.json"),
                    """{"GeneralSettings":{"HostName":"a","HostName":"b"}}"""u8.ToArray()
                ),
            ],
            TestContext.Current.CancellationToken
        );
        Assert.Empty(plan.Edits);
        var uncheckedFiles = Assert.Single(plan.Findings);
        Assert.Equal(UpgradeFindingKind.Warning, uncheckedFiles.Kind);
        Assert.Equal("settings.unreadable", uncheckedFiles.Code);
        Assert.Equal(4, uncheckedFiles.Evidence.Count);
        Assert.DoesNotContain("HostName", JsonSerializer.Serialize(uncheckedFiles));
    }

    [Fact]
    public async Task Planning_is_read_only_and_stale_documents_prevent_the_whole_batch()
    {
        using var app = new TempAppFolder();
        const string content = "{\"GeneralSettings\": {\n\"HostName\": \"example\"\n}}";
        app.Write("appsettings.A.json", content);
        app.Write("appsettings.Z.json", content);
        app.Write("nested/appsettings.json", content);
        var relativePath = Path.GetRelativePath(Directory.GetCurrentDirectory(), app.Root);
        var plan = await AppSettingsMigration.Plan(
            UpgradeApp.Open(relativePath),
            TestContext.Current.CancellationToken
        );
        Assert.Equal(2, plan.Edits.Count);
        Assert.Equal(AppPath.Parse("App/appsettings.A.json"), plan.Edits[0].Path);
        Assert.Equal(content, app.Read("appsettings.A.json"));

        app.Write("appsettings.Z.json", "{}");
        Assert.Throws<IOException>(() => app.Apply(plan));
        Assert.Equal(content, app.Read("appsettings.A.json"));
        Assert.Equal("{}", app.Read("appsettings.Z.json"));
    }
}
