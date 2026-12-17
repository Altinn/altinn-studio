using System.Text;
using Altinn.Studio.Cli.Upgrade;
using Altinn.Studio.Cli.Upgrade.V8ToV9;
using Altinn.Studio.Common.AppTesting;
using Altinn.Studio.Common.Domain.App;
using static Studioctl.Tests.Upgrade.ProcessHookScenarioApp;

namespace Studioctl.Tests.Upgrade;

public sealed class DeleteAppOwnedDataAtProcessEndTests
{
    internal const string Registration = "    services.AddTransient<IProcessEnd, Cleanup>();\n";
    internal const string Type = """
        {"id":"copy","taskId":"A","allowedContributers":["app:owned"],"maxCount":1,"appLogic":{"autoDeleteOnProcessEnd":/*keep*/false,}}
        """;
    internal const string FileText = "{\"autoDeleteOnProcessEnd\":false,\"dataTypes\":[" + Type + "]}";
    internal const string Guard = """
        var element = instance.Data.FirstOrDefault(d => d.DataType == Names.Copy);
        if (element != null) { await Remove(Names.Copy, instance); }
        """;
    internal const string Code =
        Imports
        + """
            public class Cleanup(IDataClient client) : IProcessEnd
            {
                public async Task End(Instance instance,List<InstanceEvent> events)
                {
            """
        + "\n"
        + Guard
        + "\n"
        + """
                }
                private async Task Remove(string name,Instance input)
                {
                    await client.DeleteData(int.Parse(input.InstanceOwner.PartyId), new Guid(input.Id.Split("/")[1]),
                        new Guid(input.Data.First(d => d.DataType == name).Id), false);
                }
            }
            """;

    internal const string Older =
        Imports
        + """
            public class Cleanup : IProcessEnd
            {
                private readonly IDataClient client;
                private readonly IAppMetadata metadata;
                public Cleanup(IDataClient data,IAppMetadata app) { client = data; metadata = app; }
                public async Task End(Instance instance,List<InstanceEvent> events)
                {
                    var element = instance.Data.FirstOrDefault(d => d.DataType == "copy");
                    if (element != null)
                    {
                        var app = (await metadata.GetApplicationMetadata()).AppIdentifier;
                        var identifier = new InstanceIdentifier(instance);
                        var party = int.Parse(instance.InstanceOwner.PartyId);
                        await client.DeleteData(app.Org, app.App, party, identifier.InstanceGuid, new Guid(element.Id), false);
                    }
                }
            }
            """;

    internal const string Others = Neighbour + " public static class Names { public const string Copy = \"copy\"; }";

    internal static TestApp CleanupApp(
        string code = Code,
        string registration = Registration,
        string metadata = FileText,
        string others = Others
    ) => App(code, registration, metadata, others);

    [Theory]
    [InlineData(false, "allowedContributers", "allowedContributors")]
    [InlineData(true, "appLogic", "AppLogic")]
    [InlineData(false, "autoDeleteOnProcessEnd", "AutoDeleteOnProcessEnd")]
    [InlineData(true, "copy", "copy")]
    public async Task OnlyTheNestedFlagChangesAndTheRemainingAppCompiles(bool older, string from, string to)
    {
        var metadata = FileText.Replace(from, to);
        var run = await Run(CleanupApp(older ? Older : Code, metadata: metadata), new DeleteAppOwnedDataAtProcessEnd());
        Assert.Equal(["csharp.hooks.autoDelete", "csharp.hooks.removedDelete"], run.Findings.Select(f => f.Code));
        Assert.Equal(FindingKind.Warning, run.Findings.First().Kind);
        Assert.Equal("copy", Assert.Single(run.Findings.First().Evidence).Symbol);
        Assert.Equal([AppPath.Parse(Hook), AppPath.Parse(Program)], run.Findings.Last().Evidence.Select(e => e.Path));
        Assert.Equal(metadata.Replace("*/false", "*/true"), run.Text(Metadata));
        Assert.Null(run.Result.Find(AppPath.Parse(Hook)));
        Assert.Equal(Services(""), run.Text(Program));
        CompilesAfterRemoval(run);
    }

    internal static async Task Unchanged(TestApp app)
    {
        var run = await Run(app, new DeleteAppOwnedDataAtProcessEnd());
        Assert.Empty(run.Findings);
        foreach (var path in app.Paths)
            Assert.Equal(app.ReadBytes(path), run.Result.Find(AppPath.Parse(path))?.Content.Bytes.ToArray());
    }

    [Fact]
    public async Task WithoutAProjectTheUpgradeCannotRemoveCode()
    {
        var run = await UpgradeRun.Of(CleanupApp(), new DeleteAppOwnedDataAtProcessEnd());
        Assert.Empty(run.Step("csharp.deleteAppOwnedDataAtProcessEnd").Findings);
        Assert.Equal(FileText, run.Text(Metadata));
        Assert.Equal(Code, run.Text(Hook));
        Assert.Equal(Services(Registration), run.Text(Program));
    }

    [Theory]
    [InlineData("\"app:owned\"", "\"app:owned\",\"org:other\"")]
    [InlineData("app:owned", "org:other")]
    [InlineData("allowedContributers", "other")]
    [InlineData("\"allowedContributers\"", "\"allowedContributors\":[\"app:owned\"],\"allowedContributers\"")]
    [InlineData("\"maxCount\":1", "\"maxCount\":0")]
    [InlineData("\"maxCount\":1", "\"maxCount\":\"1\"")]
    [InlineData("\"maxCount\":1", "\"maxCount\":1,\"MaxCount\":1")]
    [InlineData("taskId", "other")]
    [InlineData("\"A\"", "\"\"")]
    [InlineData("appLogic", "other")]
    [InlineData("autoDeleteOnProcessEnd", "other")]
    [InlineData("*/false", "*/true")]
    [InlineData("*/false", "*/null")]
    [InlineData("*/false", "*/false,\"AutoDeleteOnProcessEnd\":false")]
    [InlineData("\"copy\"", "\"copy\",\"Id\":\"copy\"")]
    [InlineData("\"taskId\":\"A\"", "\"taskId\":\"A\",\"taskId\":\"B\"")]
    public async Task OnlyOneAppOwnedElementWithAnExplicitFalseFlagQualifies(string from, string to)
    {
        var metadata = FileText.Replace(from, to);
        Assert.NotEqual(FileText, metadata);
        await Unchanged(CleanupApp(metadata: metadata));
    }

    private const string Both =
        Guard
        + "\n"
        + """
            var next = instance.Data.FirstOrDefault(d => d.DataType == "second");
            if (next != null) await Remove("second", instance);
            """;
    private static readonly string _twoTypes = FileText.Replace(
        Type,
        Type + "," + Type.Replace("copy", "second").Replace("\"A\"", "\"B\"")
    );

    [Fact]
    public async Task AllTypesMustQualifyAndEachGetsItsOwnFinding()
    {
        var hook = Code.Replace(Guard, Both);
        await Unchanged(CleanupApp(hook));
        await Unchanged(CleanupApp(hook, metadata: _twoTypes.Replace("\"B\"", "\"\"")));
        await Unchanged(CleanupApp(metadata: _twoTypes.Replace("second", "copy")));
        var run = await Run(CleanupApp(hook, metadata: _twoTypes), new DeleteAppOwnedDataAtProcessEnd());
        Assert.Equal(["copy", "second", ""], run.Findings.Select(f => f.Evidence[0].Symbol));
        Assert.Equal(_twoTypes.Replace("*/false", "*/true"), run.Text(Metadata));
        Assert.Null(run.Result.Find(AppPath.Parse(Hook)));
    }

    [Fact]
    public async Task SharedTargetsKeepBothHooksAndDisjointTargetsRemoveBothRegistrations()
    {
        var app = CleanupApp(
            registration: Registration + Registration.Replace("Cleanup", "Second"),
            metadata: _twoTypes
        );
        var second = Code.Replace("Cleanup", "Second");
        await Unchanged(app.WithFile("App/Second.cs", second));
        var run = await Run(
            app.WithFile("App/Second.cs", second.Replace("Names.Copy", "\"second\"")),
            new DeleteAppOwnedDataAtProcessEnd()
        );
        Assert.Equal(Services(""), run.Text(Program));
        Assert.Null(run.Result.Find(AppPath.Parse(Hook)));
        Assert.Null(run.Result.Find(AppPath.Parse("App/Second.cs")));
        Assert.Equal(_twoTypes.Replace("*/false", "*/true"), run.Text(Metadata));
        CompilesAfterRemoval(run);
    }

    [Theory]
    [InlineData("if (element", "await Task.Delay(1); if (element")]
    [InlineData("false);", "false); await Task.Delay(1);")]
    [InlineData("instance); }", "instance); } else { await Task.Delay(1); }")]
    [InlineData("element != null", "instance.Id != null")]
    [InlineData("element != null", "element == null")]
    [InlineData("if (element != null) ", "")]
    [InlineData("d.DataType == Names.Copy", "d.DataType == \"other\"")]
    [InlineData("FirstOrDefault", "First")]
    [InlineData("d.DataType == name", "d.Id == name")]
    [InlineData("d.DataType == name", "d.DataType != name")]
    [InlineData(".First(", ".Last(")]
    [InlineData("input.Data.First", "new Instance().Data.First")]
    [InlineData("Remove(Names.Copy, instance)", "Remove(instance.Id, instance)")]
    [InlineData("false);", "false); await Remove(name,input);")]
    [InlineData("false);", "true);")]
    [InlineData("false);", "false,null);")]
    [InlineData("if (element", "var removed = instance.Data.Remove(instance.Data[0]); if (element")]
    [InlineData("if (element", "var name=Names.Copy; if (name")]
    [InlineData("element != null", "element != instance.Data[0]")]
    [InlineData("InstanceOwner.PartyId", "InstanceOwner.OrganisationNumber")]
    [InlineData("input.Id.Split", "input.AppId.Split")]
    [InlineData("IDataClient", "IClient")]
    [InlineData("input.InstanceOwner", "new Instance().InstanceOwner")]
    [InlineData("[1]", "[0]")]
    [InlineData("\"/\"", "\"-\"")]
    [InlineData("input.Id.Split", "new Instance().Id.Split")]
    [InlineData("name).Id", "name).InstanceGuid")]
    [InlineData("int.Parse", "Numbers.Parse")]
    [InlineData(
        "await Remove(Names.Copy, instance);",
        "await Remove(Names.Copy, instance); await Remove(Names.Copy, instance);"
    )]
    [InlineData("await Remove(Names.Copy, instance);", "")]
    public async Task AnyOtherWorkOrUnprovedArgumentKeepsTheHook(string from, string to)
    {
        var code = Code.Replace(from, to);
        Assert.NotEqual(Code, code);
        await Unchanged(
            CleanupApp(
                code,
                others: Others
                    + """
                    public static class Numbers { public static int Parse(string s)=>1; }
                    public interface IClient { System.Threading.Tasks.Task DeleteData(int instanceOwnerPartyId,System.Guid instanceGuid,System.Guid dataGuid,bool delay); }
                    """
            )
        );
    }

    [Theory]
    [InlineData("if (element != null)", "")]
    [InlineData("if (element", "await Task.Yield(); if (element")]
    [InlineData("new InstanceIdentifier(instance)", "new Identifier(instance)")]
    [InlineData("IAppMetadata", "IMetadata")]
    [InlineData("new InstanceIdentifier(instance)", "new InstanceIdentifier(\"1/2\")")]
    [InlineData("identifier.InstanceGuid", "Guid.Parse(identifier.GetInstanceId())")]
    [InlineData("app.Org, app.App", "\"other\", app.App")]
    [InlineData("app.Org, app.App", "app.Org, app.Org")]
    [InlineData("readonly IAppMetadata", "static IAppMetadata")]
    [InlineData("readonly IDataClient", "static IDataClient")]
    public async Task TheOlderOverloadMustUseTheSameAppInstanceAndElement(string from, string to)
    {
        var code = Older.Replace(from, to);
        Assert.NotEqual(Older, code);
        await Unchanged(
            CleanupApp(
                code,
                others: Others
                    + """
                    public class Identifier(Altinn.Platform.Storage.Interface.Models.Instance i) { public System.Guid InstanceGuid { get; } }
                    public interface IMetadata { System.Threading.Tasks.Task<Altinn.App.Core.Models.ApplicationMetadata> GetApplicationMetadata(); }
                    """
            )
        );
    }

    [Fact]
    public async Task TheHelperMustReceiveTheExactArgumentsAndUseTheLinqPredicate()
    {
        await Unchanged(
            CleanupApp(
                Code.Replace("Remove(Names.Copy, instance)", "Remove(instance)")
                    .Replace("string name,Instance input", "Instance input,string name=Names.Copy")
            )
        );
        await Unchanged(
            CleanupApp(
                Code.Replace("Remove(Names.Copy, instance)", "Remove(Names.Copy, instance,element)")
                    .Replace("string name,Instance input", "string name,Instance input,DataElement found")
                    .Replace("d.DataType == name", "found.DataType == name")
            )
        );
        await Unchanged(CleanupApp(Code.Replace("DeleteData(", "GetDataBytes(").Replace("false);", "null);")));
        await Unchanged(
            CleanupApp(
                others: Others
                    + " public static class Filters {public static T First<T>(this System.Collections.Generic.List<T> items,System.Func<T,bool> predicate)=>items[0];}"
            )
        );
    }

    [Fact]
    public async Task FlagsAndRegistrationsKeepTheirEncodingLineEndingsAndComments()
    {
        static byte[] Bytes(string text) =>
            [0xef, 0xbb, 0xbf, .. Encoding.UTF8.GetBytes(text.ReplaceLineEndings("\r\n"))];
        var metadata = FileText.Replace("\"dataTypes\":", "\n // ø\n \"DataTypes\":");
        var app = CleanupApp(Older.Replace("app.Org, app.App, ", ""))
            .WithFile(Program, Bytes(Services(Registration)))
            .WithFile(Metadata, Bytes(metadata));
        var run = await Run(app, new DeleteAppOwnedDataAtProcessEnd());
        Assert.Equal(Bytes(Services("")), run.Result.Find(AppPath.Parse(Program))?.Content.Bytes.ToArray());
        Assert.Equal(
            Bytes(metadata.Replace("*/false", "*/true")),
            run.Result.Find(AppPath.Parse(Metadata))?.Content.Bytes.ToArray()
        );
        CompilesAfterRemoval(run);
    }

    [Fact]
    public async Task AnUnreadableMetadataFileBlocksRemoval()
    {
        foreach (var content in new byte[][] { [0x7b, 0xff, 0x7d], Encoding.UTF8.GetBytes("{\"dataTypes\":[}") })
        {
            var run = await Run(CleanupApp().WithFile(Metadata, content), new DeleteAppOwnedDataAtProcessEnd());
            Assert.Equal(Code, run.Text(Hook));
            Assert.Equal(Services(Registration), run.Text(Program));
            Assert.Equal(content, run.Result.Find(AppPath.Parse(Metadata))?.Content.Bytes.ToArray());
        }
    }

    [Fact]
    public async Task MissingOrAmbiguousListsGiveNoTargets()
    {
        await Unchanged(CleanupApp().WithoutFile(Metadata));
        await Unchanged(CleanupApp(metadata: "{}"));
        foreach (
            var metadata in new[]
            {
                "{\"dataTypes\":{}}",
                FileText.Replace("\"dataTypes\"", "\"DataTypes\":[],\"dataTypes\""),
            }
        )
        {
            var run = await Run(CleanupApp(metadata: metadata), new DeleteAppOwnedDataAtProcessEnd());
            Assert.Equal("file.unreadablePart", Assert.Single(run.Findings).Code);
            Assert.Equal(Code, run.Text(Hook));
            Assert.Equal(Services(Registration), run.Text(Program));
            Assert.Equal(metadata, run.Text(Metadata));
        }
    }
}
