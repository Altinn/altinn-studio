using System;
using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;
using Altinn.Studio.Common.Domain;
using Altinn.Studio.Common.Domain.App;
using Xunit;

namespace Altinn.Studio.Common.Tests.Domain;

// Altinn.Studio.Common has an Assert of its own, which the enclosing namespace would find first.
using Assert = Xunit.Assert;

public sealed partial class RepositoryIdentifierTests
{
    [Theory]
    [MemberData(nameof(Kinds))]
    public void Kind_FollowsTheSharedCases(string owner, string name, string expected)
    {
        RepositoryKind kind = Enum.Parse<RepositoryKind>(expected, ignoreCase: true);
        RepositoryIdentifier repository = RepositoryIdentifier.Parse(owner, name);

        Assert.Equal(kind, repository.Kind);
        Assert.Equal(kind == RepositoryKind.App, repository.TryGetApp(out AppIdentifier app));
        Assert.Equal(kind == RepositoryKind.App ? $"{owner}/{name}" : "/", app.ToString());
    }

    [Fact]
    public void Kind_IgnoresTheCaseOfTheOwner()
    {
        Assert.Equal(RepositoryKind.Content, RepositoryIdentifier.Parse("TTD", "ttd-content").Kind);
    }

    [Fact]
    public void SharedRepositories_HaveTheirKind()
    {
        RepositoryOwner owner = RepositoryOwner.Parse("ttd");

        Assert.Equal(RepositoryKind.DataModels, RepositoryIdentifier.DataModels(owner).Kind);
        Assert.Equal(RepositoryKind.Content, RepositoryIdentifier.Content(owner).Kind);
        Assert.Equal(RepositoryKind.Resources, RepositoryIdentifier.Resources(owner).Kind);
        Assert.Equal("ttd/ttd-datamodels", RepositoryIdentifier.DataModels(owner).ToString());
    }

    // An owner's name may have characters that a repository's own name can't, such as in a user's name.
    [Fact]
    public void SharedRepositories_StartWithTheOwnersName()
    {
        RepositoryIdentifier repository = RepositoryIdentifier.Content(RepositoryOwner.Parse("Some.User"));

        Assert.Equal("Some.User/Some.User-content", repository.ToString());
        Assert.Equal(RepositoryKind.Content, repository.Kind);
    }

    // A user owns app repositories, which are no apps that an environment can run.
    [Fact]
    public void TryGetApp_NeedsTheOwnerToBeAServiceOwnerCode()
    {
        RepositoryIdentifier repository = RepositoryIdentifier.Parse("some.User", "my-app");

        Assert.Equal(RepositoryKind.App, repository.Kind);
        Assert.False(repository.TryGetApp(out _));
    }

    [Theory]
    [InlineData("ttd", true)]
    [InlineData("a", true)]
    [InlineData("1org", true)]
    [InlineData("Some.User_1-x", true)]
    [InlineData("", false)]
    [InlineData("-ttd", false)]
    [InlineData(".ttd", false)]
    [InlineData("..", false)]
    [InlineData("ttd/x", false)]
    [InlineData("ørg", false)]
    [InlineData("ttd x", false)]
    public void OwnerTryParse_FollowsDesignersRule(string value, bool valid)
    {
        Assert.Equal(valid, RepositoryOwner.TryParse(value, out RepositoryOwner owner));
        Assert.Equal(valid ? value : string.Empty, owner.ToString());
        Assert.Equal(valid, DesignersOwnerRule().IsMatch(value));
    }

    [Theory]
    [InlineData("apps-test", true)]
    [InlineData("ttd-content", true)]
    [InlineData("claims--archive", true)]
    [InlineData("abc", true)]
    [InlineData("a1b", true)]
    [InlineData("a-name-longer-than-the-thirty-characters-of-an-app", true)]
    [InlineData("datamodels2", true)]
    [InlineData("", false)]
    [InlineData("ab", false)]
    [InlineData("datamodels", false)]
    [InlineData("1app", false)]
    [InlineData("-app", false)]
    [InlineData("app-", false)]
    [InlineData("App", false)]
    [InlineData("ap_p", false)]
    [InlineData("../app", false)]
    public void NameTryParse_FollowsDesignersRule(string value, bool valid)
    {
        Assert.Equal(valid, RepositoryName.TryParse(value, out RepositoryName name));
        Assert.Equal(valid ? value : string.Empty, name.ToString());
        Assert.Equal(valid, DesignersNameRule().IsMatch(value));
    }

    // The rules' $ also matches before a final line break, which TryParse refuses.
    [Theory]
    [InlineData(null)]
    [InlineData("ttd\n")]
    public void TryParse_RejectsWhatTheRegularExpressionsWouldLetThrough(string? value)
    {
        Assert.False(RepositoryOwner.TryParse(value, out _));
        Assert.False(RepositoryName.TryParse(value, out _));
    }

    [Fact]
    public void TryParse_NeedsAnOwnerAndAName()
    {
        Assert.True(RepositoryIdentifier.TryParse("ttd", "apps-test", out RepositoryIdentifier repository));
        Assert.Equal(RepositoryIdentifier.Parse("ttd", "apps-test"), repository);
        Assert.False(RepositoryIdentifier.TryParse("", "apps-test", out _));
        Assert.False(RepositoryIdentifier.TryParse("ttd", "App", out _));
        Assert.Throws<ArgumentException>(() => RepositoryIdentifier.Parse("", "apps-test"));
        Assert.Throws<ArgumentException>(() => RepositoryIdentifier.Parse("ttd", "App"));
    }

    [Fact]
    public void Parts_ThrowForTheDefaultValue()
    {
        Assert.Throws<InvalidOperationException>(() => default(RepositoryIdentifier).Owner.Value);
        Assert.Throws<InvalidOperationException>(() => default(RepositoryIdentifier).Name.Value);
        Assert.Throws<InvalidOperationException>(() => default(RepositoryIdentifier).Kind);
    }

    public static TheoryData<string, string, string> Kinds()
    {
        using JsonDocument document = JsonDocument.Parse(
            File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "DomainTests", "repository-kinds.json"))
        );
        var cases = new TheoryData<string, string, string>();
        foreach (JsonProperty kind in document.RootElement.EnumerateObject())
        {
            foreach (JsonElement repository in kind.Value.EnumerateArray())
            {
                string[] parts = repository.GetString()!.Split('/');
                cases.Add(parts[0], parts[1], kind.Name);
            }
        }

        return cases;
    }

    [GeneratedRegex(@"^[a-zA-Z0-9][a-zA-Z0-9-_\.]*$")]
    private static partial Regex DesignersOwnerRule();

    [GeneratedRegex("^(?!datamodels$)[a-z]+[a-z0-9-]+[a-z0-9]$")]
    private static partial Regex DesignersNameRule();
}
