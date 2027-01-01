using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Altinn.Studio.Designer.Enums;
using Altinn.Studio.Designer.Infrastructure.GitRepository;
using Altinn.Studio.Designer.Models;
using Altinn.Studio.Designer.Models.Checkouts;
using Altinn.Studio.Designer.Services.Interfaces.Checkouts;
using Designer.Tests.Utils;

namespace Designer.Tests.Mocks;

/// <summary>
/// Copies folders between the checkouts and the remote repositories in the test data, instead of using git.
/// </summary>
public class IRepoCheckoutMock : IRepoCheckout
{
    public Task Reset(AltinnAuthenticatedRepoEditingContext repo, CancellationToken cancellationToken = default) =>
        ResetTo(repo, repo, cancellationToken);

    public async Task ResetTo(
        AltinnAuthenticatedRepoEditingContext repo,
        AltinnAuthenticatedRepoEditingContext source,
        CancellationToken cancellationToken = default
    )
    {
        await Delete(repo, cancellationToken);
        string path = PathOf(repo);
        Directory.CreateDirectory(path);
        await TestDataHelper.CopyDirectory(RemotePathOf(source), path, true);
    }

    public async Task<ShareResult> Share(
        AltinnAuthenticatedRepoEditingContext repo,
        string message,
        CancellationToken cancellationToken = default
    )
    {
        await TestDataHelper.CopyDirectory(PathOf(repo), RemotePathOf(repo), true);
        return new ShareResult.Shared([]);
    }

    public Task<IRepoEdit<TFiles>> Edit<TFiles>(
        AltinnRepoEditingContext repo,
        CancellationToken cancellationToken = default
    )
        where TFiles : class, IRepoFiles => Task.FromResult(TestFiles.Edit(TestFiles.Open<TFiles>(repo)));

    public Task Delete(AltinnRepoEditingContext repo, CancellationToken cancellationToken = default)
    {
        if (Directory.Exists(PathOf(repo)))
        {
            TestDataHelper.DeleteDirectory(PathOf(repo));
        }

        return Task.CompletedTask;
    }

    public Task<RepoStatus> Status(
        AltinnAuthenticatedRepoEditingContext repo,
        CancellationToken cancellationToken = default
    ) => throw new NotImplementedException();

    public Task<Dictionary<string, string>> Diff(
        AltinnAuthenticatedRepoEditingContext repo,
        CancellationToken cancellationToken = default
    ) => throw new NotImplementedException();

    public Task<List<RepositoryContent>> ChangedFiles(
        AltinnRepoEditingContext repo,
        CancellationToken cancellationToken = default
    ) => throw new NotImplementedException();

    public CurrentBranchInfo CurrentBranch(AltinnRepoEditingContext repo) => throw new NotImplementedException();

    public Task<RepoStatus> Pull(
        AltinnAuthenticatedRepoEditingContext repo,
        CancellationToken cancellationToken = default
    ) => throw new NotImplementedException();

    public Task<SwitchResult> SwitchBranch(
        AltinnAuthenticatedRepoEditingContext repo,
        string branchName,
        CancellationToken cancellationToken = default
    ) => throw new NotImplementedException();

    public Task<DeleteBranchResult> DeleteBranch(
        AltinnAuthenticatedRepoEditingContext repo,
        string branchName,
        CancellationToken cancellationToken = default
    ) => throw new NotImplementedException();

    public Task<RepoStatus> DiscardChanges(
        AltinnRepoEditingContext repo,
        CancellationToken cancellationToken = default
    ) => throw new NotImplementedException();

    private static string PathOf(AltinnRepoEditingContext repo) =>
        TestDataHelper.GetTestDataRepositoryDirectory(repo.Org, repo.Repo, repo.Developer);

    private static string RemotePathOf(AltinnRepoContext repo) =>
        TestDataHelper.GetTestDataRemoteRepository(repo.Org, repo.Repo);
}
