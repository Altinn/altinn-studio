using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Cli.Upgrade;

/// <summary>
/// Unified handle to the app during an upgrade run: combines the pure read-side domain description,
/// revision-checked workspace file access, and lazy Roslyn/MSBuild hydration for source and target phases.
/// </summary>
internal sealed class UpgradeApp
{
    private readonly Lazy<AppDescription> _description;
    private readonly Lazy<AppCSharp> _csharp;

    private UpgradeApp(string root, CheckoutPaths paths, Lazy<AppDescription> description)
    {
        Root = root;
        Paths = paths;
        ProjectFile = Path.Combine(root, AppPaths.Project);
        Files = new AppFiles(root);
        _description = description;
        _csharp = new Lazy<AppCSharp>(() => new AppCSharp(root, ProjectFile));
    }

    internal static UpgradeApp From(UpgradeWorkspace workspace) =>
        new(workspace.Root, workspace.Paths, new Lazy<AppDescription>(() => workspace.Source.Description));

    internal static UpgradeApp Open(string root) =>
        new(
            root,
            new CheckoutPaths(root, root),
            new Lazy<AppDescription>(() => UpgradeWorkspace.ReadDescription(root))
        );

    internal string Root { get; }
    internal string ProjectFile { get; }
    internal CheckoutPaths Paths { get; }
    internal AppFiles Files { get; }
    internal AppDescription Description => _description.Value;
    internal AppCSharp CSharp => _csharp.Value;

    internal Task<AppFile?> Read(string relativePath, CancellationToken token) => Files.Read(relativePath, token);

    internal AppFile? Read(string relativePath) => Files.Read(relativePath);

    internal DocumentEdit Create(string relativePath, byte[] content) => Files.Create(relativePath, content);

    internal DocumentEdit Create(string relativePath, string content) => Files.Create(relativePath, content);

    internal Task<MetadataRevision?> ReadMetadata(CancellationToken token) => Files.ReadMetadata(token);

    internal MetadataRevision? ReadMetadata() => Files.ReadMetadata();

    internal LayoutSetRevision? ReadLayoutSets() => Files.ReadLayoutSets();

    internal V9UiBindings ReadBindings() => Files.ReadBindings();
}
