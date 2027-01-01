using System.Collections.Immutable;
using Altinn.App.Core.Models;
using Altinn.App.Core.Models.Layout;
using Microsoft.Extensions.Logging;
using Immutable = Altinn.App.Core.Models.Immutable;

namespace Altinn.App.Core.Internal.App;

/// <summary>
/// The models parsed from one <see cref="AppFiles"/> snapshot, built by <see cref="AppFilesAccessor"/> whenever a
/// snapshot is set, so a snapshot a reader can see is valid and fully parsed. Readers take
/// <see cref="AppFilesAccessor.Parsed"/> once per operation.
/// </summary>
internal sealed class ParsedAppFiles
{
    /// <summary>
    /// The snapshot the models were parsed from.
    /// </summary>
    public AppFiles Files { get; }

    /// <summary>
    /// <c>config/applicationmetadata.json</c> in <see cref="Files"/>, with the runtime values the app adds (the
    /// feature flags and the external API ids) and the default <c>onEntry</c>, served by
    /// <see cref="IAppFiles.ApplicationMetadata"/>. Every reader of the snapshot shares it, so it is immutable; a
    /// reader that needs the public type takes a copy of its own with
    /// <see cref="Immutable.ApplicationMetadata.ToLegacy"/>.
    /// </summary>
    public Immutable.ApplicationMetadata ApplicationMetadata { get; }

    /// <summary>
    /// Problems that do not stop the app, sorted by path, then message. Logged when the snapshot is set.
    /// </summary>
    public ImmutableArray<AppFileDiagnostic> Diagnostics { get; }

    /// <summary>
    /// The folders in <c>ui/</c> that have a <c>Settings.json</c> with a <c>defaultDataType</c>, with their layouts, in
    /// folder order.
    /// </summary>
    public ImmutableArray<UiFolderComponent> UiFolders { get; }

    /// <summary>
    /// Used by <see cref="Parse"/>, and by tests that need diagnostics no parser produces yet.
    /// </summary>
    internal ParsedAppFiles(
        AppFiles files,
        Immutable.ApplicationMetadata applicationMetadata,
        ImmutableArray<AppFileDiagnostic> diagnostics,
        ImmutableArray<UiFolderComponent> uiFolders = default
    )
    {
        Files = files;
        ApplicationMetadata = applicationMetadata;
        Diagnostics = diagnostics;
        UiFolders = uiFolders.IsDefault ? [] : uiFolders;
    }

    /// <summary>
    /// Runs every parser on the snapshot.
    /// </summary>
    /// <exception cref="ApplicationConfigException">With every error found, in the format of
    /// <see cref="AppFilesLoader"/>, when the snapshot cannot be used.</exception>
    /// <param name="files">The snapshot</param>
    /// <param name="runtimeValues">What the application metadata gets from the app rather than from its files, or
    /// none, before the app's services exist</param>
    public static ParsedAppFiles Parse(AppFiles files, AppRuntimeValues? runtimeValues = null)
    {
        ArgumentNullException.ThrowIfNull(files);
        runtimeValues ??= AppRuntimeValues.None;
        var problems = new AppFileProblems();

        // Parsers go here, in plain code and in dependency order: a parser that needs another one's result takes it
        // as an argument. Every parser runs even after an error, so one load reports every problem.
        Immutable.ApplicationMetadata? applicationMetadata = null;
        try
        {
            applicationMetadata = ParseApplicationMetadata(files, runtimeValues);
        }
        catch (ApplicationConfigException e)
        {
            problems.Error(AppFilesLoader.ApplicationMetadataPath, e.Message);
        }

        // The layouts need the data types of the application metadata
        var uiFolders = applicationMetadata is null
            ? []
            : LayoutParser.Parse(files, applicationMetadata, runtimeValues, problems);
        LayoutChecks.CheckValidationFiles(files, problems);

        if (problems.HasErrors || applicationMetadata is null)
        {
            throw problems.ToException();
        }

        return new ParsedAppFiles(files, applicationMetadata, problems.Diagnostics, uiFolders);
    }

    /// <summary>
    /// The application metadata of the files, with the runtime values and the defaults the app adds.
    /// </summary>
    private static Immutable.ApplicationMetadata ParseApplicationMetadata(
        AppFiles files,
        AppRuntimeValues runtimeValues
    )
    {
        var application = ApplicationMetadataParser.Parse(files);
        application.Features = new Dictionary<string, bool>(runtimeValues.Features, StringComparer.Ordinal);
        application.ExternalApiIds = [.. runtimeValues.ExternalApiIds];
        application.OnEntry ??= new OnEntry { Show = "new-instance" };
        application.OnEntry.Show ??= "new-instance";
        return Immutable.ApplicationMetadata.From(application);
    }
}

/// <summary>
/// What the application metadata gets from the app at runtime rather than from its files.
/// </summary>
/// <param name="Features">The feature flags the frontend reads, from the FeatureManagement configuration</param>
/// <param name="ExternalApiIds">The ids of the external APIs the app registers</param>
/// <param name="RequiredValidation">Whether <c>AppSettings.RequiredValidation</c> is on, which makes the backend
/// evaluate <c>required</c> in the layouts</param>
internal sealed record AppRuntimeValues(
    IReadOnlyDictionary<string, bool> Features,
    ImmutableArray<string> ExternalApiIds,
    bool RequiredValidation = false
)
{
    /// <summary>
    /// No feature flags and no external APIs, as before the app's services exist.
    /// </summary>
    public static AppRuntimeValues None { get; } = new(new Dictionary<string, bool>(), []);
}

/// <summary>
/// A problem in an app file: a diagnostic that does not stop the app, or, at <see cref="LogLevel.Error"/>, one of
/// the <see cref="ApplicationConfigException.Problems"/> that stop it.
/// </summary>
/// <param name="Level">The level it is logged at</param>
/// <param name="Path">Path relative to the app folder with '/' separators</param>
/// <param name="Message">What is wrong</param>
internal sealed record AppFileDiagnostic(LogLevel Level, string Path, string Message);

/// <summary>
/// Collects what the parsers in <see cref="ParsedAppFiles.Parse"/> report. An error rejects the snapshot; a
/// diagnostic is logged and the app runs.
/// </summary>
internal sealed class AppFileProblems
{
    private readonly List<AppFileDiagnostic> _errors = [];
    private readonly List<AppFileDiagnostic> _diagnostics = [];

    /// <summary>
    /// Reports a problem that rejects the snapshot.
    /// </summary>
    public void Error(string path, string message) => _errors.Add(new AppFileDiagnostic(LogLevel.Error, path, message));

    /// <summary>
    /// Reports a problem that is logged at <paramref name="level"/>, while the app runs.
    /// </summary>
    public void Diagnostic(LogLevel level, string path, string message) =>
        _diagnostics.Add(new AppFileDiagnostic(level, path, message));

    /// <summary>
    /// Whether any error was reported.
    /// </summary>
    public bool HasErrors => _errors.Count > 0;

    /// <summary>
    /// The exception listing every error, sorted, in the format of <see cref="AppFilesLoader"/>.
    /// </summary>
    public ApplicationConfigException ToException() => AppFilesLoader.CannotLoad(_errors);

    /// <summary>
    /// The diagnostics reported, sorted by path, then message.
    /// </summary>
    public ImmutableArray<AppFileDiagnostic> Diagnostics =>
        [.. _diagnostics.OrderBy(d => d.Path, StringComparer.Ordinal).ThenBy(d => d.Message, StringComparer.Ordinal)];
}
