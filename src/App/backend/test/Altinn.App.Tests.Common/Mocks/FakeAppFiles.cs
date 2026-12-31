using System.Collections.Immutable;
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
/// The application metadata is copied on every read, so a test that changes its object after building the fake is
/// seen by the next read. Unlike the app, it adds no runtime values and no defaults.
/// </remarks>
public sealed class FakeAppFiles : IAppFiles
{
    private Func<ApplicationMetadata> _applicationMetadata;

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

    /// <param name="applicationMetadata">Gives the application metadata to serve on every read</param>
    public FakeAppFiles(Func<ApplicationMetadata> applicationMetadata)
    {
        _applicationMetadata = applicationMetadata;
    }

    /// <summary>
    /// Serves another application metadata from the next read.
    /// </summary>
    public void SetApplicationMetadata(ApplicationMetadata applicationMetadata) =>
        _applicationMetadata = () => applicationMetadata;

    /// <summary>
    /// Serves the application metadata <paramref name="applicationMetadata"/> gives, from the next read.
    /// </summary>
    public void SetApplicationMetadata(Func<ApplicationMetadata> applicationMetadata) =>
        _applicationMetadata = applicationMetadata;

    /// <summary>
    /// A fake with an application metadata that has only an id, and no data types.
    /// </summary>
    public static FakeAppFiles WithId(string id) => new(new ApplicationMetadata(id));

    /// <inheritdoc />
    public Immutable.ApplicationMetadata ApplicationMetadata =>
        Immutable.ApplicationMetadata.From(_applicationMetadata());

    /// <summary>
    /// The policy, or null for an app without one.
    /// </summary>
    public string? Policy { get; init; }

    /// <summary>
    /// The process definition, or null for an app without one.
    /// </summary>
    public string? ProcessDefinition { get; init; }

    /// <inheritdoc />
    public string PolicyAsString =>
        Policy ?? throw new FileNotFoundException("XACML file (config/authorization/policy.xml) not found");

    /// <inheritdoc />
    public string ProcessDefinitionAsString =>
        ProcessDefinition
        ?? throw new ApplicationConfigException(
            "Unable to locate application process file (config/process/process.bpmn)"
        );

    /// <inheritdoc />
    public ImmutableArray<UiFolderComponent> UiFolders { get; init; } = [];
}
