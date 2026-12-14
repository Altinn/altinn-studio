using System.Text.Json;
using System.Text.Json.Nodes;

namespace Altinn.Studio.Cli.Upgrade.v8Tov9;

internal sealed record OptionSourceMigrationResult(int FilesChanged, int PropertiesRemoved, MigrationResult Messages);

/// <summary>
/// Leaves each component one source of options: the one app-frontend uses. app-frontend has always taken
/// <c>source</c> first, then <c>optionsId</c> when it is not empty, then <c>options</c>, and it sends
/// <c>secure</c> only with <c>optionsId</c>. v8 never read the others. v9 reads the layout in the backend each
/// time a form opens (<c>RequiredValidation</c> and <c>ExpressionValidation</c> are on by default, and the form
/// bootstrap reads it too), and the backend's layout parser throws for a component with more than one source,
/// or with <c>secure: true</c> beside <c>source</c> or <c>options</c>. The form then fails to open, in production
/// too.
/// </summary>
/// <remarks>
/// A property set to <c>null</c> counts as left out, as it does for the parser. Where a removed property held
/// something, such as a code list that <c>source</c> overrode, the step says so, so that a developer can check
/// that the source app-frontend used is the one they meant.
/// </remarks>
internal static class OptionSourceMigration
{
    private const string Source = "source";
    private const string OptionsId = "optionsId";
    private const string Options = "options";
    private const string Secure = "secure";

    public static async Task<OptionSourceMigrationResult> Migrate(string projectFolder)
    {
        var workspace = await LayoutMigrationWorkspace.Load(projectFolder);
        if (workspace is null)
            return new OptionSourceMigrationResult(0, 0, new MigrationResult());

        var result = Apply(workspace);
        await workspace.Save();
        return result;
    }

    internal static OptionSourceMigrationResult Apply(LayoutMigrationWorkspace workspace)
    {
        var messages = new List<UpgradeMessage>();
        var result = workspace.ApplyDocuments(document =>
        {
            var file = Path.GetRelativePath(workspace.UiDirectory, document.FilePath).Replace('\\', '/');
            return document.Root["data"]?["layout"] is JsonArray components
                ? components.OfType<JsonObject>().Sum(component => KeepOneSource(component, file, messages))
                : 0;
        });
        return new OptionSourceMigrationResult(result.FilesChanged, result.Changes, new MigrationResult(messages));
    }

    private static int KeepOneSource(JsonObject component, string file, List<UpgradeMessage> messages)
    {
        var used = UsedSource(component);
        if (used is null)
            return 0;

        var removed = 0;
        foreach (var name in new[] { Source, OptionsId, Options })
        {
            if (name == used || component[name] is null)
                continue;

            if (HoldsSomething(component[name]))
            {
                messages.Warn(
                    $"{file}: {Id(component)} had both {used} and {name}. app-frontend used {used}, so the upgrade "
                        + $"removed {name} ({component[name]?.ToJsonString()}). Check that {used} is the source you meant."
                );
            }

            component.Remove(name);
            removed++;
        }

        if (used != OptionsId && IsTrue(component[Secure]))
        {
            component.Remove(Secure);
            removed++;
        }

        return removed;
    }

    /// <summary>The source app-frontend reads options from, or null where the component names none.</summary>
    private static string? UsedSource(JsonObject component)
    {
        if (component[Source] is not null)
            return Source;
        if (component[OptionsId] is { } optionsId && !IsEmptyString(optionsId))
            return OptionsId;
        if (component[Options] is not null)
            return Options;
        return component[OptionsId] is not null ? OptionsId : null;
    }

    private static bool HoldsSomething(JsonNode? node) =>
        node switch
        {
            null => false,
            JsonArray array => array.Count > 0,
            JsonValue value => !IsEmptyString(value),
            _ => true,
        };

    private static bool IsEmptyString(JsonNode node) =>
        node is JsonValue value && value.GetValueKind() == JsonValueKind.String && value.GetValue<string>() == "";

    private static bool IsTrue(JsonNode? node) => node is JsonValue value && value.GetValueKind() == JsonValueKind.True;

    private static string Id(JsonObject component) =>
        component["id"] is JsonValue id && id.GetValueKind() == JsonValueKind.String
            ? id.GetValue<string>()
            : "A component";
}
