using System.IO;
using Altinn.Studio.Designer.Constants;
using Altinn.Studio.Designer.Models;
using Altinn.Studio.Designer.Services.Interfaces.GitOps;
using Designer.Tests.Utils;

namespace Designer.Tests.Mocks;

/// <summary>
/// Copies folders between the clones and the remote repositories in the test data, instead of using git.
/// </summary>
public class IGitOpsCloneMock : IGitOpsClone
{
    public void Clone(AltinnAuthenticatedRepoEditingContext repo, string path)
    {
        Directory.CreateDirectory(path);
        TestDataHelper.CopyDirectory(RemotePathOf(repo), path, true).Wait();
    }

    public void ResetToRemote(AltinnAuthenticatedRepoEditingContext repo, string path)
    {
        if (!Directory.Exists(RemotePathOf(repo)))
        {
            // As fetching from a remote that does not exist fails.
            throw new LibGit2Sharp.LibGit2SharpException($"Remote repository not found: {RemotePathOf(repo)}");
        }

        // A reset keeps the clone's .git folder and replaces the rest with the remote's content.
        foreach (string entry in Directory.EnumerateFileSystemEntries(path))
        {
            if (Path.GetFileName(entry) == ".git")
            {
                continue;
            }

            if (Directory.Exists(entry))
            {
                Directory.Delete(entry, true);
            }
            else
            {
                File.Delete(entry);
            }
        }

        Clone(repo, path);
    }

    public void CommitAndPush(AltinnAuthenticatedRepoEditingContext repo, string path, string message) =>
        TestDataHelper.CopyDirectory(path, $"{RemotePathOf(repo)}_branch_{General.DefaultBranch}", true).Wait();

    private static string RemotePathOf(AltinnRepoContext repo) =>
        TestDataHelper.GetTestDataRemoteRepository(repo.Org, repo.Repo);
}
