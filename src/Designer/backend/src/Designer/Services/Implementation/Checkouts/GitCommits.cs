using System;
using Altinn.Studio.Designer.Constants;
using Altinn.Studio.Designer.Services.Implementation.Assistant;
using LibGit2Sharp;
using GitRepository = LibGit2Sharp.Repository;

namespace Altinn.Studio.Designer.Services.Implementation.Checkouts;

/// <summary>
/// How Studio commits on behalf of a developer.
/// </summary>
internal static class GitCommits
{
    public static Identity IdentityOf(string developer) =>
        new(developer, $"{developer}@{General.StudioCommitEmailDomain}");

    public static Signature SignatureOf(string developer) => new(IdentityOf(developer), DateTime.Now);

    /// <summary>
    /// Commits every change in the working directory. If it has changes from the assistant, the message names the
    /// assistant as co-author.
    /// </summary>
    public static Commit CommitAll(GitRepository git, string developer, string? message)
    {
        Commands.Stage(git, "*");
        Signature signature = SignatureOf(developer);
        Commit commit = git.Commit(
            AssistantAttribution.WithTrailer(git.Info.Path, message ?? string.Empty),
            signature,
            signature
        );
        AssistantAttribution.Clear(git.Info.Path);
        return commit;
    }
}
