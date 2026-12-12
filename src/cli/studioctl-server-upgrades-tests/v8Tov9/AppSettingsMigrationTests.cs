using System.Text;
using System.Text.Json;
using Altinn.Studio.StudioctlServer.Upgrades.Migrations.v8Tov9;

namespace Altinn.Studio.StudioctlServer.Upgrades.Tests.v8Tov9;

public sealed class AppSettingsMigrationTests
{
    internal static async Task<MigrationResult> Apply(TempAppFolder app, string step)
    {
        var plan = await AppSettingsMigration.Plan(Path.Join(app.Root, "App"), TestContext.Current.CancellationToken);
        DocumentEdit.ApplyAll(plan.Edits);
        return Assert.Single(plan.Steps, s => s.Name == step).Result;
    }

    [Fact]
    public void ASharedEditKeepsTheIndividualDecisionsAndUnchangedChecksInOrder()
    {
        const string settings = """
            {
              "GeneralSettings": {
                "HostName": "example.org",
                "Keep": 1
              }
            }
            """;
        var result = AppSettingsMigration
            .Plan([("appsettings.json", Encoding.UTF8.GetBytes(settings))], TestContext.Current.CancellationToken)
            .AsResult();

        Assert.Single(result.Edits);
        Assert.Equal([true, false, true, true], result.Parts.Select(step => step.IsUnchanged));
        var changed = result.Parts[1];
        Assert.Equal("GeneralSettings host name", changed.Name);
        Assert.Equal(UpgradeMessageStatus.Warning, Assert.Single(changed.Messages).Status);
        Assert.All(
            result.Parts.Where(step => step.IsUnchanged),
            step => Assert.Equal(UpgradeMessageStatus.Skip, Assert.Single(step.Messages).Status)
        );
    }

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
        var plan = AppSettingsMigration.Plan([("appsettings.json", bytes)], TestContext.Current.CancellationToken);
        var edit = Assert.Single(plan.Edits);
        Assert.Equal(Encode(before), edit.Expected);
        Assert.Equal(Encode(before), bytes);
        Assert.Equal(Encode(after), edit.Proposed);
        Assert.All(plan.Steps, step => Assert.Single(step.Result.Findings));
        Assert.Equal(
            [
                "Removed AppSettings keys",
                "GeneralSettings host name",
                "JsonObjectInDataResponse feature flag",
                "EnforceDataTypeTaskId setting",
            ],
            plan.Steps.Select(s => s.Name)
        );
        var saved = JsonSerializer.Serialize(plan.Steps.SelectMany(s => s.Result.Findings));
        Assert.DoesNotContain("secret-host", saved);
        Assert.DoesNotContain("custom-path", saved);

        var repeat = AppSettingsMigration.Plan(
            [("appsettings.json", Assert.IsType<byte[]>(edit.Proposed))],
            TestContext.Current.CancellationToken
        );
        Assert.Empty(repeat.Edits);
        Assert.Equal("v9.settings.customPaths", Assert.Single(repeat.Steps.SelectMany(s => s.Result.Findings)).Code);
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
            [("appsettings.Z.json", automatic), ("appsettings.Shared.json", manual), ("appsettings.A.json", automatic)],
            TestContext.Current.CancellationToken
        );

        var step = Assert.Single(plan.Steps, s => s.Result.RequiresManualFollowUp);
        Assert.Equal(["appsettings.A.json", "appsettings.Z.json"], plan.Edits.Select(e => e.Path));
        var changed = Assert.Single(step.Result.Findings, f => f.Severity == UpgradeSeverity.Info);
        Assert.Equal(["App/appsettings.A.json", "App/appsettings.Z.json"], changed.Evidence.Select(e => e.Path));
        var blocked = Assert.Single(step.Result.Findings, f => f.Severity == UpgradeSeverity.Manual);
        Assert.Equal("GeneralSettings:HostName", blocked.Subject);
        Assert.Equal("App/appsettings.Shared.json", Assert.Single(blocked.Evidence).Path);
    }

    [Theory]
    [InlineData("\"HOSTNAME\": \"first\",\n\"HostName\": \"second\"")]
    [InlineData("\"HostName\": [1, 2]")]
    [InlineData("\"HostName\": { \"unowned\": 1 }")]
    public void Ambiguous_or_non_scalar_values_remain_for_manual_review(string properties)
    {
        var bytes = Encoding.UTF8.GetBytes("{\"GeneralSettings\": {\n" + properties + "\n}}");
        var plan = AppSettingsMigration.Plan([("appsettings.json", bytes)], TestContext.Current.CancellationToken);
        Assert.Empty(plan.Edits);
        var manual = Assert.Single(plan.Steps, step => step.Result.RequiresManualFollowUp);
        Assert.Single(manual.Result.Findings);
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
        var result = AppSettingsMigration.Plan([("appsettings.json", input)], TestContext.Current.CancellationToken);
        var edit = Assert.Single(result.Edits);
        var bytes = Assert.IsType<byte[]>(edit.Proposed);
        var text = Encoding.UTF8.GetString(bytes);
        Assert.Contains("example", text);
        Assert.Contains("other", text);
        Assert.DoesNotContain("JsonObjectInDataResponse", text);
        var unresolved = Assert.Single(result.Steps, step => step.Result.RequiresManualFollowUp);
        var finding = Assert.Single(unresolved.Result.Findings);
        Assert.Equal("GeneralSettings:HostName", finding.Subject);
        var repeat = AppSettingsMigration.Plan([("appsettings.json", bytes)], TestContext.Current.CancellationToken);
        Assert.Empty(repeat.Edits);
        Assert.Equal(finding.Code, Assert.Single(repeat.Steps.SelectMany(s => s.Result.Findings)).Code);
    }

    [Fact]
    public void Invalid_input_is_reported_without_editing_or_disclosing_contents()
    {
        var plan = AppSettingsMigration.Plan(
            [
                ("appsettings.A.json", [0xFF, 0xFE]),
                ("appsettings.B.json", "{\"AppSettings\":{\"EnforceDataTypeTaskId\":false"u8.ToArray()),
                ("appsettings.C.json", "[{},{}]"u8.ToArray()),
                ("appsettings.D.json", """{"GeneralSettings":{"HostName":"a","HostName":"b"}}"""u8.ToArray()),
            ],
            TestContext.Current.CancellationToken
        );
        Assert.Empty(plan.Edits);
        var uncheckedFiles = Assert.Single(plan.Steps.SelectMany(step => step.Result.Findings));
        Assert.Equal(UpgradeSeverity.Review, uncheckedFiles.Severity);
        Assert.Equal("v9.settings.unreadable", uncheckedFiles.Code);
        Assert.Equal(4, uncheckedFiles.Evidence.Count);
        Assert.DoesNotContain("HostName", JsonSerializer.Serialize(uncheckedFiles));
    }

    [Fact]
    public async Task Planning_is_read_only_and_stale_documents_prevent_the_whole_batch()
    {
        using var app = new TempAppFolder();
        const string content = "{\"GeneralSettings\": {\n\"HostName\": \"example\"\n}}";
        var first = app.Write("appsettings.A.json", content);
        app.Write("appsettings.Z.json", content);
        app.Write("nested/appsettings.json", content);
        var relativePath = Path.GetRelativePath(Directory.GetCurrentDirectory(), Path.Join(app.Root, "App"));
        var plan = await AppSettingsMigration.Plan(relativePath, TestContext.Current.CancellationToken);
        Assert.Equal(2, plan.Edits.Count);
        Assert.Equal(first, plan.Edits[0].Path);
        Assert.Equal(content, app.Read("appsettings.A.json"));

        app.Write("appsettings.Z.json", "{}");
        Assert.Throws<IOException>(() => DocumentEdit.ApplyAll(plan.Edits));
        Assert.Equal(content, app.Read("appsettings.A.json"));
        Assert.Equal("{}", app.Read("appsettings.Z.json"));
    }
}
