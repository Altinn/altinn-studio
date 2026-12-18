using Altinn.Studio.Cli.Upgrade;
using Altinn.Studio.Common.Domain.App;

namespace Studioctl.Tests.Upgrade;

public sealed class EnclosingCheckoutTests
{
    [Fact]
    public void TheSnapshotOfAnAppOnTheLibrariesSourceDescribesTheRuntimeVersionTheSourceDeclares()
    {
        using var checkout = new LibrarySourceCheckout();

        var snapshot = new Checkout(checkout.App).Read(TestContext.Current.CancellationToken);

        var app = Assert.IsType<AppDescription.FormsApp.LibrarySource>(snapshot.Description);
        Assert.Equal(9, app.RuntimeVersion.Number);
        Assert.Equal(
            [
                "../../../App/backend/src/Altinn.App.Api/Altinn.App.Api.csproj",
                "../../../App/backend/src/Altinn.App.Core/Altinn.App.Core.csproj",
            ],
            app.LibraryProjects
        );
        // The files outside the app are not part of what the upgrade can change.
        Assert.Equal(["App/App.csproj", "Dockerfile"], snapshot.Paths.Select(path => path.Value));
    }

    [Fact]
    public void ASnapshotKeepsTheCheckoutAfterAChange()
    {
        using var checkout = new LibrarySourceCheckout();
        var snapshot = new Checkout(checkout.App).Read(TestContext.Current.CancellationToken);

        var changed = snapshot.With(
            AppPath.Parse(AppSpec.FilePath),
            new AppFileContent(
                Altinn.Studio.Common.Domain.TextContent.From("apiVersion: altinn.studio/v1\nkind: App\n")
            )
        );

        Assert.IsType<AppDescription.FormsApp.LibrarySource>(changed.Description);
    }

    [Fact]
    public void AnAppOutsideARepositoryReadsOnlyItsOwnFiles()
    {
        using var checkout = new LibrarySourceCheckout(repository: false);

        Assert.Null(EnclosingCheckout.Find(checkout.App));
        var snapshot = new Checkout(checkout.App).Read(TestContext.Current.CancellationToken);
        Assert.IsType<AppDescription.Unrecognized>(snapshot.Description);
    }

    [Fact]
    public void AnAppThatIsARepositoryOfItsOwnHasNoCheckoutAboveIt()
    {
        using var checkout = new LibrarySourceCheckout();
        LibGit2Sharp.Repository.Init(checkout.App);

        Assert.Null(EnclosingCheckout.Find(checkout.App));
    }

    [Fact]
    public void TheCheckoutGoesUpToTheRepositorysRoot()
    {
        using var checkout = new LibrarySourceCheckout();

        var found = EnclosingCheckout.Find(checkout.App);

        Assert.NotNull(found);
        Assert.Equal(4, found.FoldersAbove);
    }

    [Fact]
    public void AFileOutsideTheCheckoutIsNotRead()
    {
        using var checkout = new LibrarySourceCheckout();
        var found = EnclosingCheckout.Find(checkout.App, Path.Combine(checkout.Root, "src", "test"));
        Assert.NotNull(found);
        var reader = new AppDescriptionReader(found.FoldersAbove);
        var above = reader.NeedsOutside();

        Assert.Equal(["../Directory.Build.props", "../../Directory.Build.props"], above.Select(path => path.Value));
        Assert.NotNull(found.Read(above[0]));
        Assert.Null(found.Read(above[1]));
    }
}
