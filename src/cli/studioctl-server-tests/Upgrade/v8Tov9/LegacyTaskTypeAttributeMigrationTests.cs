using System.Text;
using Altinn.Studio.Cli.Upgrade;
using Altinn.Studio.Cli.Upgrade.v8Tov9;
using static Studioctl.Tests.Upgrade.v8Tov9.BpmnBuilder;

namespace Studioctl.Tests.Upgrade.v8Tov9;

public sealed class LegacyTaskTypeAttributeMigrationTests : IDisposable
{
    private const string ProcessPath = "config/process/process.bpmn";

    // The process of an app made from an old template: altinn is bound to http://altinn.no, not to the Altinn process
    // namespace, and the task has only the old attribute. The diagram is left out.
    private const string OldTemplateProcess = """
        <?xml version="1.0" encoding="UTF-8"?>
        <bpmn:definitions id="Altinn_SingleDataTask_Process_Definition"
        xmlns:altinn="http://altinn.no"
        xmlns:bpmn="http://www.omg.org/spec/BPMN/20100524/MODEL"
        targetNamespace="http://bpmn.io/schema/bpmn" >
        	<bpmn:process id="SingleDataTask" isExecutable="false">
        		<bpmn:startEvent id="StartEvent_1">
        			<bpmn:outgoing>SequenceFlow_1n56yn5</bpmn:outgoing>
        		</bpmn:startEvent>
        		<bpmn:task id="Task_1" name="Utfylling" altinn:tasktype="data">
        			<bpmn:incoming>SequenceFlow_1n56yn5</bpmn:incoming>
        			<bpmn:outgoing>SequenceFlow_1oot28q</bpmn:outgoing>
        		</bpmn:task>
        		<bpmn:endEvent id="EndEvent_1">
        			<bpmn:incoming>SequenceFlow_1oot28q</bpmn:incoming>
        		</bpmn:endEvent>
        		<bpmn:sequenceFlow id="SequenceFlow_1n56yn5" sourceRef="StartEvent_1" targetRef="Task_1" />
        		<bpmn:sequenceFlow id="SequenceFlow_1oot28q" sourceRef="Task_1" targetRef="EndEvent_1" altinn:flowtype="CompleteCurrentMoveToNext" />
        	</bpmn:process>
        </bpmn:definitions>
        """;

    private readonly TempAppFolder _app = new();

    public void Dispose() => _app.Dispose();

    private Task<MigrationResult> Migrate() =>
        TempAppFolder.ApplyAsync(LegacyTaskTypeAttributeMigration.Plan(_app.Root));

    [Fact]
    public async Task GivesATaskWithTheOldDataAttributeTheDataTaskType()
    {
        _app.Write(ProcessPath, OldTemplateProcess);

        var result = await Migrate();

        Assert.Equal(
            OldTemplateProcess.Replace(
                "\t\t\t<bpmn:outgoing>SequenceFlow_1oot28q</bpmn:outgoing>\n\t\t</bpmn:task>",
                """
                			<bpmn:outgoing>SequenceFlow_1oot28q</bpmn:outgoing>
                			<bpmn:extensionElements>
                				<altinn:taskExtension xmlns:altinn="http://altinn.no/process">
                					<altinn:taskType>data</altinn:taskType>
                				</altinn:taskExtension>
                			</bpmn:extensionElements>
                		</bpmn:task>
                """,
                StringComparison.Ordinal
            ),
            _app.Read(ProcessPath)
        );
        Assert.Equal(
            "Set the task type of task(s) 'Task_1' in config/process/process.bpmn to data, as their old "
                + "altinn:tasktype attribute says. v8 ignored that attribute and ran the task with no type, which v9 "
                + "does not start with. Both do nothing when the task starts or ends. In v9, a user with write access "
                + "can move an instance on from the task, which v8 refused. Check that data is the type you want.",
            Assert.Single(result.Warnings)
        );
        Assert.False(result.RequiresManualFollowUp);
    }

    [Fact]
    public async Task UsesThePrefixTheFileBindsToTheAltinnProcessNamespace()
    {
        var process = Process(
            """
                <bpmn:task id="Task_1" name="Utfylling" xmlns:old="http://altinn.no" old:tasktype="data">
                  <bpmn:outgoing>Flow_1</bpmn:outgoing>
                </bpmn:task>
            """
        );
        _app.Write(ProcessPath, process);

        await Migrate();

        Assert.Equal(
            process.Replace(
                "      <bpmn:outgoing>Flow_1</bpmn:outgoing>\n",
                """
                      <bpmn:outgoing>Flow_1</bpmn:outgoing>
                      <bpmn:extensionElements>
                        <altinn:taskExtension>
                          <altinn:taskType>data</altinn:taskType>
                        </altinn:taskExtension>
                      </bpmn:extensionElements>

                """,
                StringComparison.Ordinal
            ),
            _app.Read(ProcessPath)
        );
    }

    [Fact]
    public async Task PreservesByteOrderMarkAndLineEndings()
    {
        var process = OldTemplateProcess.Replace("\n", "\r\n", StringComparison.Ordinal);
        _app.WriteBytes(ProcessPath, [0xEF, 0xBB, 0xBF, .. Encoding.UTF8.GetBytes(process)]);

        await Migrate();

        var after = _app.ReadBytes(ProcessPath);
        Assert.Equal([0xEF, 0xBB, 0xBF], after[..3]);
        var text = Encoding.UTF8.GetString(after[3..]);
        Assert.Contains("\t\t\t<bpmn:extensionElements>\r\n", text, StringComparison.Ordinal);
        Assert.DoesNotContain("\r\r", text, StringComparison.Ordinal);
        Assert.Equal(0, text.Replace("\r\n", "", StringComparison.Ordinal).Count(c => c == '\n'));
    }

    [Fact]
    public async Task SecondRunFindsNothing()
    {
        _app.Write(ProcessPath, OldTemplateProcess);
        await Migrate();
        var afterFirstRun = _app.Read(ProcessPath);

        var result = await Migrate();

        Assert.Empty(result.Messages);
        Assert.Equal(afterFirstRun, _app.Read(ProcessPath));
    }

    [Fact]
    public async Task LeavesTasksWithATaskTypeAlone()
    {
        // The old attribute next to a task type, as some apps have it, changes nothing: the task type decides.
        var process = Process(
            Task("Task_1", "data")
                .Replace("name=\"Task_1\"", "name=\"Task_1\" altinn:tasktype=\"data\"", StringComparison.Ordinal),
            Task("Task_2", "confirmation"),
            ServiceTask("Task_Pdf", "pdf")
        );
        _app.Write(ProcessPath, process);

        var result = await Migrate();

        Assert.Empty(result.Messages);
        Assert.Equal(process, _app.Read(ProcessPath));
    }

    [Fact]
    public async Task ListsTheTasksItCannotGiveAType()
    {
        var process = Process(
            """
                <bpmn:task id="Task_None" name="None">
                  <bpmn:outgoing>Flow_1</bpmn:outgoing>
                </bpmn:task>
                <bpmn:task id="Task_Confirm" xmlns:old="http://altinn.no" old:tasktype="confirmation">
                </bpmn:task>
                <bpmn:task id="Task_Actions" xmlns:old="http://altinn.no" old:tasktype="data">
                  <bpmn:extensionElements>
                    <altinn:taskExtension><altinn:actions><altinn:action>write</altinn:action></altinn:actions></altinn:taskExtension>
                  </bpmn:extensionElements>
                </bpmn:task>
                <bpmn:serviceTask id="Task_Blank" xmlns:old="http://altinn.no" old:tasktype="data">
                  <bpmn:extensionElements>
                    <altinn:taskExtension><altinn:taskType> </altinn:taskType></altinn:taskExtension>
                  </bpmn:extensionElements>
                </bpmn:serviceTask>
            """
        );
        _app.Write(ProcessPath, process);

        var result = await Migrate();

        Assert.Equal(process, _app.Read(ProcessPath));
        Assert.Equal(
            "Task(s) 'Task_None', 'Task_Confirm', 'Task_Actions', 'Task_Blank' in config/process/process.bpmn have no "
                + "altinn:taskType. v9 does not start while a task has no type. Give each one in its "
                + "bpmn:extensionElements, for example data for a task where users fill in a form.",
            Assert.Single(result.Todos)
        );
        Assert.Empty(result.Warnings);
    }

    [Fact]
    public async Task LeavesTheFileUnchangedWhenTheEditIsNotSafe()
    {
        // The comment holds a closing tag the text edit would take for the task's own.
        var process = OldTemplateProcess.Replace(
            "\t\t\t<bpmn:incoming>SequenceFlow_1n56yn5</bpmn:incoming>",
            "\t\t\t<!-- </bpmn:task> -->\n\t\t\t<bpmn:incoming>SequenceFlow_1n56yn5</bpmn:incoming>",
            StringComparison.Ordinal
        );
        _app.Write(ProcessPath, process);

        var result = await Migrate();

        Assert.Equal(process, _app.Read(ProcessPath));
        Assert.Contains("'Task_1'", Assert.Single(result.Todos), StringComparison.Ordinal);
        Assert.Empty(result.Warnings);
    }

    [Theory]
    [InlineData(new byte[] { 0x3C, 0x61, 0xFF, 0x2F, 0x3E })]
    [InlineData(new byte[] { 0x3C, 0x61, 0x3E })]
    public async Task LeavesATodoForAnUnreadableProcess(byte[] content)
    {
        _app.WriteBytes(ProcessPath, content);

        var result = await Migrate();

        Assert.StartsWith($"Could not read {ProcessPath} (", Assert.Single(result.Todos), StringComparison.Ordinal);
        Assert.Equal(content, _app.ReadBytes(ProcessPath));
    }

    [Fact]
    public async Task WithoutAProcess_ReportsNothing()
    {
        var result = await Migrate();

        Assert.Empty(result.Messages);
    }
}
