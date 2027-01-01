using Altinn.Studio.Common.Domain;

namespace Altinn.Studio.Designer.Helpers;

/// <summary>
/// The names of the repositories an owner shares across its apps, for the code that takes names as text.
/// <see cref="RepositoryIdentifier"/> has the rule.
/// </summary>
internal static class RepositoryNames
{
    public static string Content(string owner) => RepositoryIdentifier.Content(RepositoryOwner.Parse(owner)).Name.Value;

    public static string Resources(string owner) =>
        RepositoryIdentifier.Resources(RepositoryOwner.Parse(owner)).Name.Value;
}
