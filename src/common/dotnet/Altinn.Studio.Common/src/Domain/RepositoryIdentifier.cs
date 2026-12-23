using System;
using Altinn.Studio.Common.Domain.App;

namespace Altinn.Studio.Common.Domain;

/// <summary>
/// Identifies a repository in Altinn Studio as <c>&lt;owner&gt;/&lt;name&gt;</c>, such as <c>ttd/apps-test</c>. Most hold
/// an app. An owner also has up to three that its apps share: <c>&lt;owner&gt;-datamodels</c>,
/// <c>&lt;owner&gt;-content</c> and <c>&lt;owner&gt;-resources</c>.
/// </summary>
/// <param name="Owner">The organization or user that owns the repository.</param>
/// <param name="Name">The repository's name.</param>
/// <remarks>
/// It is a struct, so <c>default</c> is an instance that no parsing produced. Reading the values of its parts throws.
/// </remarks>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
readonly record struct RepositoryIdentifier(RepositoryOwner Owner, RepositoryName Name)
{
    private const string DataModelsSuffix = "-datamodels";
    private const string ContentSuffix = "-content";
    private const string ResourcesSuffix = "-resources";

    /// <summary>
    /// What the names of the shared repositories add to the owner's name. A name that ends in one need not be a shared
    /// repository's: only <see cref="Kind"/> says, from the full name.
    /// </summary>
    public static ValueList<string> SharedSuffixes { get; } = [DataModelsSuffix, ContentSuffix, ResourcesSuffix];

    /// <summary>What the repository holds.</summary>
    public RepositoryKind Kind => KindOf(Owner.Value, Name.Value);

    /// <summary>The repository with the data models that <paramref name="owner"/> shares between its apps.</summary>
    public static RepositoryIdentifier DataModels(RepositoryOwner owner) => Shared(owner, DataModelsSuffix);

    /// <summary>
    /// The repository with the code lists, texts and templates that <paramref name="owner"/> shares between its apps.
    /// </summary>
    public static RepositoryIdentifier Content(RepositoryOwner owner) => Shared(owner, ContentSuffix);

    /// <summary>The repository with the resources of <paramref name="owner"/> in the resource registry.</summary>
    public static RepositoryIdentifier Resources(RepositoryOwner owner) => Shared(owner, ResourcesSuffix);

    /// <summary>Parses the owner and the name of a repository.</summary>
    public static bool TryParse(string? owner, string? name, out RepositoryIdentifier identifier)
    {
        bool parsed =
            RepositoryOwner.TryParse(owner, out RepositoryOwner parsedOwner)
            & RepositoryName.TryParse(name, out RepositoryName parsedName);
        identifier = parsed ? new RepositoryIdentifier(parsedOwner, parsedName) : default;
        return parsed;
    }

    /// <summary>Parses the owner and the name of a repository, or throws when one is not valid.</summary>
    /// <exception cref="ArgumentException">The owner or the name is not valid.</exception>
    public static RepositoryIdentifier Parse(string owner, string name) =>
        new(RepositoryOwner.Parse(owner), RepositoryName.Parse(name));

    /// <summary>
    /// The app the repository holds, when its owner can be a service owner and its name can be an app's. It is
    /// <c>false</c> for every other <see cref="Kind"/> than <see cref="RepositoryKind.App"/>, and for the app
    /// repositories that Studio opens but that no environment can run, such as those a user owns.
    /// </summary>
    public bool TryGetApp(out AppIdentifier app) => AppIdentifier.TryParse(Owner.Value, Name.Value, out app);

    /// <summary>Returns <c>owner/name</c>.</summary>
    public override string ToString() => $"{Owner}/{Name}";

    private static RepositoryIdentifier Shared(RepositoryOwner owner, string suffix) =>
        new(owner, RepositoryName.OfShared(owner, suffix));

    /// <summary>
    /// What a repository holds, for an owner and a name that need not follow the rules for them, such as in a list from
    /// Gitea. Gitea compares names without regard to case.
    /// </summary>
    public static RepositoryKind KindOf(string owner, string name)
    {
        if (!name.StartsWith(owner, StringComparison.OrdinalIgnoreCase))
        {
            return RepositoryKind.App;
        }

        ReadOnlySpan<char> rest = name.AsSpan(owner.Length);
        return rest.Equals(DataModelsSuffix.AsSpan(), StringComparison.OrdinalIgnoreCase) ? RepositoryKind.DataModels
            : rest.Equals(ContentSuffix.AsSpan(), StringComparison.OrdinalIgnoreCase) ? RepositoryKind.Content
            : rest.Equals(ResourcesSuffix.AsSpan(), StringComparison.OrdinalIgnoreCase) ? RepositoryKind.Resources
            : RepositoryKind.App;
    }
}
