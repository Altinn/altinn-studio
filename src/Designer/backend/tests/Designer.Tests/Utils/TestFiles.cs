using System.Threading.Tasks;
using Altinn.Studio.Designer.Factories;
using Altinn.Studio.Designer.Infrastructure.GitRepository;
using Altinn.Studio.Designer.Models;
using Altinn.Studio.Designer.Services.Interfaces.Checkouts;

namespace Designer.Tests.Utils;

/// <summary>
/// Opens the files of checkouts in the test data for tests that call services directly, without the checkout's lock.
/// </summary>
internal static class TestFiles
{
    public static TFiles Open<TFiles>(AltinnRepoEditingContext repo)
        where TFiles : class, IRepoFiles =>
        (TFiles)
            (IRepoFiles)
                new AltinnGitRepositoryFactory(TestDataHelper.GetTestDataRepositoriesRootDirectory()).Open(repo);

    public static TFiles Open<TFiles>(string org, string repo, string developer)
        where TFiles : class, IRepoFiles =>
        Open<TFiles>(AltinnRepoEditingContext.FromOrgRepoDeveloper(org, repo, developer));

    /// <summary>
    /// An edit that holds no lock.
    /// </summary>
    public static IRepoEdit<TFiles> Edit<TFiles>(TFiles files)
        where TFiles : class, IRepoFiles => new UnlockedEdit<TFiles>(files);

    private sealed class UnlockedEdit<TFiles>(TFiles files) : IRepoEdit<TFiles>
        where TFiles : class, IRepoFiles
    {
        public TFiles Files => files;

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
