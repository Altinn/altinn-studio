using System.Collections.Immutable;
using System.Text.Json;
using Altinn.App.Core.Models;
using Altinn.App.Core.Models.Layout;
using Altinn.App.Core.Models.Layout.Components;
using Immutable = Altinn.App.Core.Models.Immutable;

namespace Altinn.App.Core.Internal.App;

/// <summary>
/// Parses the layouts in <c>ui/</c> once per <see cref="AppFiles"/> snapshot. The parsed layouts cannot change, so
/// every request shares them.
/// </summary>
internal static class LayoutParser
{
    private static readonly JsonSerializerOptions _jsonSerializerOptions = AppFileJson.CreateSerializerOptions(
        new() { PropertyNameCaseInsensitive = true }
    );

    /// <summary>
    /// Parses every folder in <c>ui/</c> that has a <c>Settings.json</c>, in folder order.
    /// </summary>
    /// <remarks>
    /// The default data type of a folder must be in <c>config/applicationmetadata.json</c> as it is in the files, not
    /// as an app's own <see cref="IAppMetadata"/> may change it: the file is what is registered in Storage when the app
    /// is deployed, so its data types cannot change while the app runs.
    /// </remarks>
    /// <param name="files">The snapshot</param>
    /// <param name="applicationMetadata">The application metadata of <paramref name="files"/></param>
    /// <param name="problems">Where a file that cannot be parsed is reported</param>
    /// <returns>The folders that could be parsed</returns>
    public static ImmutableArray<UiFolderComponent> Parse(
        AppFiles files,
        Immutable.ApplicationMetadata applicationMetadata,
        AppFileProblems problems
    )
    {
        var folders = ImmutableArray.CreateBuilder<UiFolderComponent>();
        foreach (var folderId in files.Ui.GetFolderIds())
        {
            if (files.Ui.GetFolder(folderId) is not { Settings: { } settingsBytes } folderFiles)
            {
                continue;
            }

            if (
                ParseFolder(folderId, folderFiles, settingsBytes, applicationMetadata.DataTypes, problems) is { } folder
            )
            {
                folders.Add(folder);
            }
        }

        return folders.ToImmutable();
    }

    private static UiFolderComponent? ParseFolder(
        string folderId,
        UiFolderFiles folderFiles,
        ReadOnlyMemory<byte> settingsBytes,
        Immutable.ImmutableOrderedDictionary<string, Immutable.DataType> dataTypes,
        AppFileProblems problems
    )
    {
        var settingsPath = $"ui/{folderId}/Settings.json";
        LayoutSettings? settings;
        try
        {
            settings = JsonSerializer.Deserialize<LayoutSettings>(settingsBytes.Span, _jsonSerializerOptions);
        }
        catch (JsonException e)
        {
            problems.Error(settingsPath, e.Message);
            return null;
        }

        var simplePageOrder = settings?.Pages?.Order;
        var groupPageOrder = settings?.Pages?.Groups?.SelectMany(g => g.Order).ToList();
        if (simplePageOrder is not null && groupPageOrder is not null)
        {
            problems.Error(settingsPath, "Both pages.order and pages.groups are set.");
            return null;
        }
        if ((simplePageOrder ?? groupPageOrder) is not { } order)
        {
            problems.Error(settingsPath, "Neither pages.order nor pages.groups is set.");
            return null;
        }

        // Without a defaultDataType that exists, the first data type with app logic
        var defaultDataTypeId = settings?.DefaultDataType;
        var defaultDataType =
            (defaultDataTypeId is not null ? dataTypes.GetValueOrDefault(defaultDataTypeId) : null)
            ?? dataTypes.Values.FirstOrDefault(d => d.AppLogic?.ClassRef is not null);
        if (defaultDataType is null)
        {
            problems.Error(
                settingsPath,
                defaultDataTypeId is null
                    ? "No defaultDataType is set, and config/applicationmetadata.json has no data type with appLogic."
                    : $"The defaultDataType '{defaultDataTypeId}' is not a data type in config/applicationmetadata.json, which has no data type with appLogic either."
            );
        }

        var failed = defaultDataType is null;
        var pages = ImmutableArray.CreateBuilder<PageComponent>(order.Count);
        var listed = new HashSet<string>(StringComparer.Ordinal);
        foreach (var page in order)
        {
            if (!listed.Add(page))
            {
                problems.Error(settingsPath, $"The page '{page}' is listed more than once.");
                failed = true;
                continue;
            }
            if (folderFiles.GetLayout(page) is not { } pageBytes)
            {
                problems.Error(
                    settingsPath,
                    $"The page '{page}' is listed, but ui/{folderId}/layouts/{page}.json does not exist."
                );
                failed = true;
                continue;
            }

            try
            {
                using var document = JsonDocument.Parse(pageBytes, AppFileJson.DocumentOptions);
                pages.Add(PageComponent.Parse(document.RootElement, page, folderId));
            }
            catch (Exception e) when (IsReportable(e))
            {
                problems.Error($"ui/{folderId}/layouts/{page}.json", Describe(e));
                failed = true;
            }
        }

        if (failed || defaultDataType?.Id is not { } dataTypeId)
        {
            return null;
        }

        try
        {
            return new UiFolderComponent(pages.ToImmutable(), folderId, dataTypeId);
        }
        catch (Exception e) when (IsReportable(e))
        {
            problems.Error(settingsPath, Describe(e));
            return null;
        }
    }

    // Any problem in the files is reported with the file it is in, also one the parsers don't expect, so that one load
    // reports every problem
    private static bool IsReportable(Exception e) => e is not (OutOfMemoryException or OperationCanceledException);

    private static string Describe(Exception e) => e is JsonException ? e.Message : $"{e.GetType().Name}: {e.Message}";
}
