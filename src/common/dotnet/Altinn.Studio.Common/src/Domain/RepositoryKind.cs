namespace Altinn.Studio.Common.Domain;

/// <summary>
/// What a repository in Altinn Studio holds. Its owner and name decide it, see <see cref="RepositoryIdentifier.Kind"/>.
/// </summary>
#if ALTINN_STUDIO_COMMON_PUBLIC
public
#else
internal
#endif
enum RepositoryKind
{
    /// <summary>One app.</summary>
    App,

    /// <summary>The data models an owner shares between its apps, in <c>&lt;owner&gt;-datamodels</c>.</summary>
    DataModels,

    /// <summary>
    /// The code lists, texts and templates an owner shares between its apps, in <c>&lt;owner&gt;-content</c>.
    /// </summary>
    Content,

    /// <summary>The owner's resources in the resource registry, in <c>&lt;owner&gt;-resources</c>.</summary>
    Resources,
}
