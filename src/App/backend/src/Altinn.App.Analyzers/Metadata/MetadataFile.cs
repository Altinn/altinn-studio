using Altinn.App.Analyzers.Utils;
using Altinn.Studio.Common.Serialization;

namespace Altinn.App.Analyzers.Metadata;

/// <summary>
/// Reads <c>config/applicationmetadata.json</c> the way the app runtime deserializes it: with
/// <c>System.Text.Json</c> and <c>PropertyNameCaseInsensitive</c> (see <c>ApplicationMetadataParser</c> in
/// Altinn.App.Core), so property names are matched ignoring case and values as written.
/// </summary>
internal static class MetadataFile
{
    /// <summary>
    /// The app's metadata file. None or more than one is reported by the FormDataWrapperAnalyzer (ALTINNAPP0002),
    /// so callers stay quiet then.
    /// </summary>
    internal static AdditionalText? FindSingle(ImmutableArray<AdditionalText> additionalFiles) =>
        AdditionalFiles.Single(additionalFiles, FormDataWrapperUtils.IsApplicationMetadataFile);

    /// <summary>
    /// The file's content, or null when it cannot be read, is not valid JSON or has no <c>dataTypes</c> array. The
    /// app does not start then. The FormDataWrapperAnalyzer (ALTINNAPP0002) reports most of these cases.
    /// </summary>
    internal static MetadataContent? TryRead(AdditionalText file, CancellationToken token)
    {
        var content = file.GetText(token)?.ToString();
        if (content is null)
        {
            return null;
        }

        using var reader = AppFileJson.CreateReader();
        if (!reader.TryRead(content, out var metadata, out _))
        {
            return null;
        }

        var dataTypes = metadata.GetPropertyIgnoreCase("dataTypes");
        if (dataTypes.Type != NanoJsonType.Array)
        {
            return null;
        }

        var all = new List<MetadataDataType>();
        foreach (var dataType in dataTypes.EnumerateArray())
        {
            if (dataType.GetPropertyIgnoreCase("id").TryGetString(out var id))
            {
                all.Add(ReadDataType(id, dataType));
            }
        }

        // Like HomeController.IsStatelessApp, every onEntry.show but the instance-backed ones names a folder.
        // AppMetadata defaults a missing show to "new-instance".
        var show = metadata.GetPropertyIgnoreCase("onEntry").GetPropertyIgnoreCase("show").TryGetString(out var value)
            ? value
            : null;
        var statelessFolder = show is null or "new-instance" or "select-instance" ? null : show;

        return new MetadataContent(new MetadataDataTypes(all), statelessFolder);
    }

    private static MetadataDataType ReadDataType(string id, NanoJsonValue dataType)
    {
        // InstanceDataUnitOfWork.AddBinaryDataElement rejects any classRef that is not null, an empty one included.
        var hasClassRef =
            dataType.GetPropertyIgnoreCase("appLogic").GetPropertyIgnoreCase("classRef").Type == NanoJsonType.String;

        // The misspelled allowedContributers is reported by ALTINNAPP0605, and the app does not start with it
        var misspelledContributors = dataType.GetPropertyIgnoreCase("allowedContributers")
            is { Type: not NanoJsonType.Undefined } misspelled
            ? new MetadataSpan(misspelled.Start, misspelled.End)
            : null;

        // CommonTaskFinalization removes shadow fields only when they have a prefix.
        var hasShadowFields =
            dataType
                .GetPropertyIgnoreCase("appLogic")
                .GetPropertyIgnoreCase("shadowFields")
                .GetPropertyIgnoreCase("prefix")
                .Type == NanoJsonType.String;

        var taskId = dataType.GetPropertyIgnoreCase("taskId") is { Type: NanoJsonType.String } value
            ? new MetadataTaskId(value.GetString(), value.Start, value.End)
            : null;
        return new MetadataDataType(
            id,
            hasClassRef,
            ReadStringList(dataType.GetPropertyIgnoreCase("allowedContentTypes")),
            ReadStringList(dataType.GetPropertyIgnoreCase("allowedContributors")),
            misspelledContributors,
            taskId,
            ReadTaskIds(dataType.GetPropertyIgnoreCase("taskIds")),
            ReadMinCount(dataType.GetPropertyIgnoreCase("minCount")),
            ReadAction(dataType.GetPropertyIgnoreCase("actionRequiredToRead")),
            ReadAction(dataType.GetPropertyIgnoreCase("actionRequiredToWrite")),
            dataType.GetPropertyIgnoreCase("appLogic").Type == NanoJsonType.Object,
            hasShadowFields
        );
    }

    /// <summary>The action Storage requires, or null: it skips the check for a value that is null or blank.</summary>
    private static string? ReadAction(NanoJsonValue value) =>
        value.TryGetString(out var action) && !string.IsNullOrWhiteSpace(action) ? action : null;

    /// <summary>
    /// <c>minCount</c> as the runtime's <c>int</c> holds it: 0 when it is absent, and null for a value the app cannot
    /// read as one, such as <c>1.0</c>, <c>1e0</c> or a string.
    /// </summary>
    private static int? ReadMinCount(NanoJsonValue value)
    {
        if (value.Type == NanoJsonType.Undefined)
        {
            return 0;
        }

        return value.TryGetInt32(out var count) ? count : null;
    }

    /// <summary>
    /// The string and null entries of a <c>taskIds</c> array, or null when it is not an array. The app cannot read
    /// applicationmetadata.json with any other entry in <c>taskIds</c>, so those are left out.
    /// </summary>
    private static List<MetadataTaskId>? ReadTaskIds(NanoJsonValue value)
    {
        if (value.Type != NanoJsonType.Array)
        {
            return null;
        }

        var list = new List<MetadataTaskId>();
        foreach (var item in value.EnumerateArray())
        {
            if (item.Type == NanoJsonType.String)
            {
                list.Add(new MetadataTaskId(item.GetString(), item.Start, item.End));
            }
            else if (item.Type == NanoJsonType.Null)
            {
                list.Add(new MetadataTaskId(null, item.Start, item.End));
            }
        }

        return list;
    }

    /// <summary>
    /// A JSON array as the runtime's <c>List&lt;string&gt;</c> holds it, with null for entries that are not strings.
    /// </summary>
    private static List<string?>? ReadStringList(NanoJsonValue value)
    {
        if (value.Type != NanoJsonType.Array)
        {
            return null;
        }

        var list = new List<string?>();
        foreach (var item in value.EnumerateArray())
        {
            list.Add(item.TryGetString(out var text) ? text : null);
        }

        return list;
    }
}

/// <summary>What the analyzers read from <c>applicationmetadata.json</c>.</summary>
/// <param name="DataTypes">The declared data types.</param>
/// <param name="StatelessFolder">
/// The layout folder a stateless app shows (<c>onEntry.show</c>), or null when the app starts users in an instance.
/// </param>
internal sealed record MetadataContent(MetadataDataTypes DataTypes, string? StatelessFolder);

/// <summary>The data types declared in <c>applicationmetadata.json</c>.</summary>
/// <param name="All">Every entry with a string id, in file order.</param>
internal sealed record MetadataDataTypes(List<MetadataDataType> All)
{
    /// <summary>
    /// The data type the runtime finds for an id: it matches exactly, and with List.Find the first entry wins.
    /// </summary>
    internal MetadataDataType? Find(string id) =>
        All.Find(dataType => string.Equals(dataType.Id, id, StringComparison.Ordinal));

    /// <summary>The first data type whose id matches ignoring case, for the readers that ignore case.</summary>
    internal MetadataDataType? FindIgnoringCase(string id) =>
        All.Find(dataType => string.Equals(dataType.Id, id, StringComparison.OrdinalIgnoreCase));
}

/// <param name="Id">The data type's id.</param>
/// <param name="HasClassRef">Whether <c>appLogic.classRef</c> is set, which makes it a form data model.</param>
/// <param name="AllowedContentTypes">
/// <c>allowedContentTypes</c>, or null when absent. Entries that are not strings are null.
/// </param>
/// <param name="AllowedContributors">
/// <c>allowedContributors</c>, or null when it is not an array.
/// </param>
/// <param name="MisspelledAllowedContributors">
/// Where the value of the misspelled <c>allowedContributers</c> is, whatever it is, or null when it is absent.
/// </param>
/// <param name="TaskId">
/// The v8 <c>taskId</c>, which v9 does not read, or null when absent or not a string.
/// </param>
/// <param name="TaskIds">
/// The string and null entries of <c>taskIds</c>, or null when it is absent or not an array. Null or empty binds the
/// data type to no task.
/// </param>
/// <param name="MinCount">
/// <c>minCount</c>: 0 when it is absent, and null when it is not written as a whole number.
/// </param>
/// <param name="ActionRequiredToRead">
/// <c>actionRequiredToRead</c>, or null when it is absent, blank or not a string.
/// </param>
/// <param name="ActionRequiredToWrite">
/// <c>actionRequiredToWrite</c>, or null when it is absent, blank or not a string.
/// </param>
/// <param name="HasAppLogic">Whether <c>appLogic</c> is an object, with or without a <c>classRef</c>.</param>
/// <param name="HasShadowFields">Whether <c>appLogic.shadowFields.prefix</c> is set.</param>
internal sealed record MetadataDataType(
    string Id,
    bool HasClassRef,
    List<string?>? AllowedContentTypes,
    List<string?>? AllowedContributors,
    MetadataSpan? MisspelledAllowedContributors,
    MetadataTaskId? TaskId,
    List<MetadataTaskId>? TaskIds,
    int? MinCount,
    string? ActionRequiredToRead,
    string? ActionRequiredToWrite,
    bool HasAppLogic,
    bool HasShadowFields
);

/// <summary>
/// A task id in <c>taskId</c> or <c>taskIds</c>.
/// </summary>
/// <param name="Value">The task id, or null for a null entry in <c>taskIds</c>.</param>
/// <param name="Start">Where the value starts in the file.</param>
/// <param name="End">Where the value ends in the file.</param>
internal sealed record MetadataTaskId(string? Value, int Start, int End);

/// <summary>
/// Where a value is in the file.
/// </summary>
/// <param name="Start">The offset of its first character.</param>
/// <param name="End">The offset after its last character.</param>
internal sealed record MetadataSpan(int Start, int End);
