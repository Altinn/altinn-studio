using Altinn.Studio.Cli.Upgrade;
using Altinn.Studio.Cli.Upgrade.V8ToV9;
using Altinn.Studio.Common.AppTesting;
using Altinn.Studio.Common.Domain.App;
using static Studioctl.Tests.Upgrade.ProcessHookScenarioApp;

namespace Studioctl.Tests.Upgrade;

public sealed class UnlockForLaterTaskTests
{
    private const string Registration = "    services.AddTransient<IProcessTaskStart, StartHook>();\n";
    private const string Code =
        Imports
        + """
            public class StartHook : IProcessTaskStart
            {
                private readonly IDataClient client;
                public StartHook(IDataClient data) { client = data; }

                public async Task Start(string taskId, Instance instance, Dictionary<string,string> prefill)
                {
                    switch (taskId)
                    {
                        case "B":
                            await Unlock(instance);
                            break;
                    }
                }

                // Helper documentation stays.
                public async Task Unlock(Instance input)
                {
                    var elements = input.Data.Where(d => d.DataType == "form");
                    foreach (var item in elements)
                    {
                        await client.UnlockDataElement(new InstanceIdentifier(input), Guid.Parse(item.Id));
                    }
                }
            }
            """;

    private static TestApp Form(
        string code = Code,
        string settings = """ "taskId":"A" """,
        string? taskType = "data",
        string registrations = Registration,
        string neighbour = Neighbour
    )
    {
        var extension = taskType is null
            ? ""
            : $"<extensionElements><a:taskExtension><a:taskType>{taskType}</a:taskType></a:taskExtension></extensionElements>";
        return App(code, registrations, "{\"dataTypes\":[{\"id\":\"form\"," + settings + "}]}", neighbour)
            .WithFile(
                Process,
                $$"""
                <definitions xmlns="http://www.omg.org/spec/BPMN/20100524/MODEL" xmlns:a="http://altinn.no/process">
                  <process id="p"><task id="B">{{extension}}</task></process>
                </definitions>
                """
            );
    }

    [Theory]
    [InlineData("data", false)]
    [InlineData("payment", false)]
    [InlineData("confirmation", false)]
    [InlineData("pdf", false)]
    [InlineData(null, false)]
    [InlineData("signing", true)]
    [InlineData("data", true)]
    public async Task TheDeveloperDecidesWhetherToBindTheForm(string? taskType, bool pdf)
    {
        var settings =
            "\"taskId\":\"A\",\"AppLogic\":{\"ClassRef\":\"Form\"},\"enablePdfCreation\":" + (pdf ? "true" : "false");
        var app = Form(settings: settings, taskType: taskType);
        var run = await Run(app, new UnlockForLaterTask());
        var finding = Assert.Single(run.Findings);
        Assert.Equal("csharp.hooks.laterTask", finding.Code);
        Assert.Equal(FindingKind.Manual, finding.Kind);
        Assert.Equal(
            new Evidence(AppPath.Parse(Hook), Code.Split("public async Task Start")[0].Split('\n').Length, "form"),
            Assert.Single(finding.Evidence)
        );
        Assert.Contains(
            (taskType is null ? "" : taskType + " ") + "task B started",
            finding.Message,
            StringComparison.Ordinal
        );
        Assert.Equal(pdf, finding.Message.Contains("creates a PDF", StringComparison.Ordinal));
        Assert.Contains("validates and finalizes", finding.Message, StringComparison.Ordinal);
        Assert.Contains("autoCreate", finding.Message, StringComparison.Ordinal);
        Assert.Equal(Code, run.Text(Hook));
        Assert.Equal(Services(Registration), run.Text(Program));
        Assert.Equal(app.ReadBytes(Metadata), run.Result.Find(AppPath.Parse(Metadata))?.Content.Bytes.ToArray());
    }

    [Theory]
    [InlineData(""" "taskId":"A","enablePdfCreation":true """)]
    [InlineData(""" "taskId":"A","appLogic":{"classRef":"Form"} """)]
    public async Task PdfNeedsBothAModelAndAnExplicitFlag(string settings)
    {
        var run = await Run(Form(settings: settings), new UnlockForLaterTask());
        Assert.DoesNotContain("PDF", Assert.Single(run.Findings).Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(""" "taskId":"B" """)]
    [InlineData(""" "taskId":"A","taskIds":["A"] """)]
    [InlineData(""" "taskId":"A","TaskIds":null """)]
    [InlineData(""" "taskId":"" """)]
    [InlineData(""" "other":true """)]
    [InlineData(""" "taskId":"A","TaskId":"A" """)]
    [InlineData(""" "taskId":"A","enablePdfCreation":false,"EnablePdfCreation":false """)]
    public async Task OnlyAnUnambiguousLegacyBindingToAnotherTaskMatches(string settings) =>
        Assert.Empty((await Run(Form(settings: settings), new UnlockForLaterTask())).Findings);

    [Fact]
    public async Task NoGuessWithoutTheProjectOrWhenTwoHooksUnlockTheSameForm()
    {
        Assert.Empty(
            (await UpgradeRun.Of(Form(), new UnlockForLaterTask())).Step("csharp.unlockForLaterTask").Findings
        );
        var app = Form(registrations: Registration + Registration.Replace("StartHook", "Second"))
            .WithFile("App/Second.cs", Code.Replace("StartHook", "Second"));
        Assert.Empty((await Run(app, new UnlockForLaterTask())).Findings);
    }

    [Theory]
    [InlineData("case \"B\":", "case \"C\":")]
    [InlineData("case \"B\":", "case \"C\": break; case \"B\":")]
    [InlineData("break;", "await Task.Delay(1); break;")]
    [InlineData("Unlock(instance);", "Task.FromResult(instance);")]
    [InlineData("switch (taskId)", "switch (instance.Id)")]
    [InlineData("Unlock(instance);", "Unlock(new Instance());")]
    [InlineData("d.DataType ==", "d.Id ==")]
    [InlineData("d.DataType ==", "d.DataType !=")]
    [InlineData("input.Data", "new Instance().Data")]
    [InlineData("UnlockDataElement", "LockDataElement")]
    [InlineData("item.Id", "item.InstanceGuid")]
    [InlineData("item.Id", "input.Id")]
    [InlineData("in elements", "in elements.Take(1)")]
    [InlineData("item.Id));", "item.Id)); item.Locked = false;")]
    [InlineData("InstanceIdentifier(input)", "InstanceIdentifier(item.Id)")]
    [InlineData("item.Id));", "item.Id), null);")]
    [InlineData("private readonly", "private static")]
    [InlineData("InstanceIdentifier(input)", "CustomId(input)")]
    public async Task OtherTaskStartLogicIsLeftForTheGeneralConversion(string from, string to)
    {
        var code = Code.Replace(from, to);
        Assert.NotEqual(Code, code);
        var app = Form(
            code,
            neighbour: Neighbour
                + " public class CustomId(Altinn.Platform.Storage.Interface.Models.Instance i) : Altinn.App.Core.Models.InstanceIdentifier(i) {}"
        );
        Assert.Empty((await Run(app, new UnlockForLaterTask())).Findings);
    }

    [Theory]
    [InlineData(
        """
            namespace Hooks { public class Other {} public static class Filters {
                public static IEnumerable<DataElement> Where(this List<DataElement> items,Func<DataElement,bool> test)=>items;
            }}
            """
    )]
    [InlineData(
        """
            namespace Hooks { public class Other {} }
            namespace Altinn.App.Core.Internal.Data { public interface IDataClient {
                System.Threading.Tasks.Task UnlockDataElement(Altinn.App.Core.Models.InstanceIdentifier instanceIdentifier,Guid dataGuid);
            }}
            """
    )]
    public async Task AppMethodsWithTheSameNamesDoNotMatch(string declarations)
    {
        var app = Form(
            neighbour: "using System; using System.Collections.Generic; using Altinn.Platform.Storage.Interface.Models; "
                + declarations
        );
        Assert.Empty((await Run(app, new UnlockForLaterTask())).Findings);
    }
}
