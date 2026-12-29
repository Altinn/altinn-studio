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
    // The frontend shows the built-in receipt instead of a custom receipt without a data type
    private const string CustomReceiptFolder = "CustomReceipt";

    private static readonly JsonSerializerOptions _jsonSerializerOptions = AppFileJson.CreateSerializerOptions(
        new() { PropertyNameCaseInsensitive = true }
    );

    /// <summary>
    /// Parses every folder in <c>ui/</c> that has a <c>Settings.json</c> with a <c>defaultDataType</c>, in folder order.
    /// A folder with pages or a PDF layout must have one, except the custom receipt.
    /// </summary>
    /// <remarks>
    /// The default data type of a folder must be in <c>config/applicationmetadata.json</c> as it is in the files, not
    /// as an app's own <see cref="IAppMetadata"/> may change it: the file is what is registered in Storage when the app
    /// is deployed, so its data types cannot change while the app runs.
    /// </remarks>
    /// <param name="files">The snapshot</param>
    /// <param name="applicationMetadata">The application metadata of <paramref name="files"/></param>
    /// <param name="runtimeValues">What the backend evaluates of the layouts, for the checks</param>
    /// <param name="problems">Where a file that cannot be parsed is reported</param>
    /// <returns>The folders that could be parsed</returns>
    public static ImmutableArray<UiFolderComponent> Parse(
        AppFiles files,
        Immutable.ApplicationMetadata applicationMetadata,
        AppRuntimeValues runtimeValues,
        AppFileProblems problems
    )
    {
        var dataTypeIds = applicationMetadata.DataTypes.Keys.ToHashSet(StringComparer.Ordinal);
        var foldersWithSettings = new HashSet<string>(StringComparer.Ordinal);
        var folders = ImmutableArray.CreateBuilder<UiFolderComponent>();
        foreach (var folderId in files.Ui.GetFolderIds())
        {
            if (files.Ui.GetFolder(folderId) is not { } folderFiles)
            {
                continue;
            }
            if (folderFiles.Settings is not { } settingsBytes)
            {
                problems.Diagnostic(
                    Microsoft.Extensions.Logging.LogLevel.Warning,
                    $"ui/{folderId}/Settings.json",
                    "The folder has layouts but no Settings.json, so the app ignores it."
                );
                continue;
            }

            foldersWithSettings.Add(folderId);
            var folder = ParseFolder(
                folderId,
                folderFiles,
                settingsBytes,
                applicationMetadata.DataTypes,
                dataTypeIds,
                runtimeValues,
                problems
            );
            if (folder is not null)
            {
                folders.Add(folder);
            }
        }

        var parsed = folders.ToImmutable();
        LayoutChecks.CheckSubforms(parsed, foldersWithSettings, problems);
        return parsed;
    }

    private static UiFolderComponent? ParseFolder(
        string folderId,
        UiFolderFiles folderFiles,
        ReadOnlyMemory<byte> settingsBytes,
        Immutable.ImmutableOrderedDictionary<string, Immutable.DataType> dataTypes,
        IReadOnlySet<string> dataTypeIds,
        AppRuntimeValues runtimeValues,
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

        // The frontend shows a folder with pages as a form, and its PDF layout in the PDF, whose bindings without a
        // dataType are in the defaultDataType as it is written
        var pdfLayout = settings?.Pages?.PdfLayoutName;
        Immutable.DataType? defaultDataType = null;
        if (settings?.DefaultDataType is not { } defaultDataTypeId)
        {
            if ((order.Count > 0 || pdfLayout is not null) && folderId != CustomReceiptFolder)
            {
                problems.Error(
                    settingsPath,
                    "No defaultDataType is set. The pages need it for the bindings that name no dataType."
                );
            }
            else
            {
                if (order.Count > 0)
                {
                    problems.Diagnostic(
                        Microsoft.Extensions.Logging.LogLevel.Warning,
                        settingsPath,
                        "No defaultDataType is set, so the custom receipt is never shown; the built-in receipt is "
                            + "shown instead."
                    );
                }

                // Nothing in the folder is shown, so it has no layout model
                return null;
            }
        }
        else
        {
            defaultDataType = dataTypes.GetValueOrDefault(defaultDataTypeId);
            if (defaultDataType is null)
            {
                var sameIgnoringCase = dataTypes.Values.FirstOrDefault(d =>
                    string.Equals(d.Id, defaultDataTypeId, StringComparison.OrdinalIgnoreCase)
                );
                problems.Error(
                    settingsPath,
                    $"The defaultDataType '{defaultDataTypeId}' is not a data type in config/applicationmetadata.json."
                        + (sameIgnoringCase is null ? "" : $" Did you mean '{sameIgnoringCase.Id}'?")
                );
            }
        }

        // The pages are parsed also when the defaultDataType is wrong, so that one load reports their problems too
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

        // The PDF layout is shown only in the PDF, so it is checked but is not one of the pages of the folder
        if (pdfLayout is not null && !listed.Contains(pdfLayout))
        {
            if (folderFiles.GetLayout(pdfLayout) is not { } pdfBytes)
            {
                problems.Error(
                    settingsPath,
                    $"The pdfLayoutName '{pdfLayout}' is set, but ui/{folderId}/layouts/{pdfLayout}.json does not exist."
                );
                failed = true;
            }
            else
            {
                try
                {
                    using var document = JsonDocument.Parse(pdfBytes, AppFileJson.DocumentOptions);
                    PageComponent.Parse(document.RootElement, pdfLayout, folderId);
                }
                catch (Exception e) when (IsReportable(e))
                {
                    problems.Error($"ui/{folderId}/layouts/{pdfLayout}.json", Describe(e));
                    failed = true;
                }
            }
        }

        if (failed || defaultDataType?.Id is not { } dataTypeId)
        {
            return null;
        }

        UiFolderComponent folder;
        try
        {
            folder = new UiFolderComponent(pages.ToImmutable(), folderId, dataTypeId);
        }
        catch (Exception e) when (IsReportable(e))
        {
            problems.Error(settingsPath, Describe(e));
            return null;
        }

        LayoutChecks.CheckFolder(folder, folderFiles, pdfLayout, dataTypeIds, runtimeValues, problems);
        return folder;
    }

    // Any problem in the files is reported with the file it is in, also one the parsers don't expect, so that one load
    // reports every problem
    private static bool IsReportable(Exception e) => e is not (OutOfMemoryException or OperationCanceledException);

    private static string Describe(Exception e) => e is JsonException ? e.Message : $"{e.GetType().Name}: {e.Message}";
}
