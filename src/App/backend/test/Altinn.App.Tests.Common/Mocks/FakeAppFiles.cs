using System.Collections.Immutable;
using System.Text.Json.Nodes;
using Altinn.App.Core.Internal.App;
using Altinn.App.Core.Models;
using Altinn.App.Core.Models.Layout;
using Immutable = Altinn.App.Core.Models.Immutable;

namespace Altinn.App.Tests.Common.Mocks;

/// <summary>
/// An <see cref="IAppFiles"/> that serves an application metadata a test builds, for tests that do not load an app
/// folder.
/// </summary>
/// <remarks>
/// The fake is the app's own <see cref="IAppFiles"/> over a snapshot of files in memory: the application metadata is
/// serialized to <c>config/applicationmetadata.json</c> and parsed like the app parses the file, with its feature
/// flags and external API ids as the runtime values, and with the defaults the app adds. A metadata without an org
/// gets the org of its id, as every real file has one. The snapshot is built when
/// the fake is first read, so a test can change its object until then, and again after
/// <see cref="SetApplicationMetadata(ApplicationMetadata)"/>.
/// </remarks>
public sealed class FakeAppFiles : IAppFiles
{
    private readonly object _lock = new();
    private Func<ApplicationMetadata> _applicationMetadata;
    private string? _policy;
    private string? _processDefinition;
    private AppFilesService? _service;

    /// <summary>
    /// A fake whose application metadata a test sets with <see cref="SetApplicationMetadata(ApplicationMetadata)"/>
    /// before it is read.
    /// </summary>
    public FakeAppFiles()
        : this(() =>
            throw new InvalidOperationException("The test has not set the application metadata of FakeAppFiles")
        ) { }

    /// <param name="applicationMetadata">The application metadata to serve</param>
    public FakeAppFiles(ApplicationMetadata applicationMetadata)
        : this(() => applicationMetadata) { }

    /// <param name="applicationMetadata">Gives the application metadata to serve, when the fake is first read</param>
    public FakeAppFiles(Func<ApplicationMetadata> applicationMetadata)
    {
        _applicationMetadata = applicationMetadata;
    }

    /// <summary>
    /// Serves another application metadata from the next read.
    /// </summary>
    public void SetApplicationMetadata(ApplicationMetadata applicationMetadata) =>
        SetApplicationMetadata(() => applicationMetadata);

    /// <summary>
    /// Serves the application metadata <paramref name="applicationMetadata"/> gives on the next read, from the next
    /// read.
    /// </summary>
    public void SetApplicationMetadata(Func<ApplicationMetadata> applicationMetadata)
    {
        lock (_lock)
        {
            _applicationMetadata = applicationMetadata;
            _service = null;
        }
    }

    /// <summary>
    /// A fake with an application metadata that has only an id, and no data types.
    /// </summary>
    public static FakeAppFiles WithId(string id) => new(new ApplicationMetadata(id));

    /// <inheritdoc />
    public Immutable.ApplicationMetadata ApplicationMetadata => Service.ApplicationMetadata;

    /// <summary>
    /// The policy, or null for an app without one.
    /// </summary>
    public string? Policy
    {
        get => _policy;
        init => _policy = value;
    }

    /// <summary>
    /// The process definition, or null for an app without one.
    /// </summary>
    public string? ProcessDefinition
    {
        get => _processDefinition;
        init => _processDefinition = value;
    }

    /// <inheritdoc />
    public string PolicyAsString => Service.PolicyAsString;

    /// <inheritdoc />
    public string ProcessDefinitionAsString => Service.ProcessDefinitionAsString;

    /// <inheritdoc />
    /// <remarks>
    /// The folders a test gives, which need not be in the snapshot, or the parsed folders of the snapshot, which has
    /// none.
    /// </remarks>
    public ImmutableArray<UiFolderComponent> UiFolders
    {
        get => field.IsDefault ? Service.UiFolders : field;
        init;
    }

    private AppFilesService Service
    {
        get
        {
            lock (_lock)
            {
                return _service ??= Build();
            }
        }
    }

    private AppFilesService Build()
    {
        var applicationMetadata = _applicationMetadata();
        var app = TestApp.Files().WithApplicationMetadata(applicationMetadata);
        if (applicationMetadata.Org is null)
        {
            // A test that builds the metadata in code often leaves out the org, which a real file always has
            var file = JsonNode.Parse(app[AppFilesLoader.ApplicationMetadataPath]!.Value.Span)!.AsObject();
            file["org"] = applicationMetadata.AppIdentifier.Org;
            app = app.With(AppFilesLoader.ApplicationMetadataPath, file.ToJsonString());
        }
        if (_policy is not null)
        {
            app = app.With(AppFilesLoader.XacmlPolicyPath, _policy);
        }
        if (_processDefinition is not null)
        {
            app = app.With(AppFilesLoader.ProcessDefinitionPath, _processDefinition);
        }

        var runtimeValues = new AppRuntimeValues(
            applicationMetadata.Features ?? new Dictionary<string, bool>(),
            [.. applicationMetadata.ExternalApiIds ?? []]
        );
        return new AppFilesService(app.Accessor(runtimeValues));
    }
}
