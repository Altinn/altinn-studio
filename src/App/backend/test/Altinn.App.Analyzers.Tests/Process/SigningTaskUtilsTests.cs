using System.Collections.Immutable;
using System.Globalization;
using Altinn.App.Analyzers.Process;
using Altinn.App.Analyzers.Tests.Fixtures;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Altinn.App.Analyzers.Tests.Process;

public class SigningTaskUtilsTests
{
    private const string AppRoot = "/repo/App/";
    private const string ProcessPath = AppRoot + "config/process/process.bpmn";
    private const string MetadataPath = AppRoot + "config/applicationmetadata.json";

    private const string RequiresNoSignature = "ALTINNAPP1031";
    private const string NotRestricted = "ALTINNAPP1032";
    private const string SignedShadowFields = "ALTINNAPP1033";

    private const string Restricted =
        """ "actionRequiredToRead": "signature-access", "actionRequiredToWrite": "signature-access" """;
    private const string RunDefaultValidator = "<altinn:runDefaultValidator>true</altinn:runDefaultValidator>";
    private const string SigneeProvider =
        "<altinn:signeeProviderId>founders</altinn:signeeProviderId><altinn:signeeStatesDataTypeId>signeeStates</altinn:signeeStatesDataTypeId>";

    [Theory]
    // The default validator requires the minCount.
    [InlineData(RunDefaultValidator, """ "minCount": 1 """, null)]
    [InlineData(RunDefaultValidator + SigneeProvider, """ "minCount": 1 """, null)]
    [InlineData("<altinn:runDefaultValidator> 1 </altinn:runDefaultValidator>", """ "minCount": 1 """, null)]
    [InlineData(RunDefaultValidator, "", "the data type 'signatures' has no minCount above 0. An instance")]
    [InlineData(RunDefaultValidator, """ "minCount": 0 """, "has no minCount above 0. An instance")]
    // It also requires every signee of a signee provider to sign, which holds only when the provider names one.
    [InlineData(
        RunDefaultValidator + SigneeProvider,
        "",
        "has no minCount above 0, and the signee provider can name no signees"
    )]
    // An empty signeeProviderId names no provider.
    [InlineData(
        RunDefaultValidator
            + "<altinn:signeeProviderId/><altinn:signeeStatesDataTypeId>signeeStates</altinn:signeeStatesDataTypeId>",
        "",
        "has no minCount above 0. An instance"
    )]
    // Without it, a minCount applies only in a task the data type's taskIds lists.
    [InlineData("", """ "minCount": 1, "taskIds": ["Task_Sign"] """, null)]
    [InlineData("", """ "minCount": 1 """, "applies only in a task that its taskIds lists")]
    [InlineData("", """ "minCount": 1, "taskIds": [] """, "applies only in a task that its taskIds lists")]
    [InlineData(
        "<altinn:runDefaultValidator>false</altinn:runDefaultValidator>",
        """ "minCount": 1 """,
        "applies only in a task that its taskIds lists"
    )]
    [InlineData("", "", "is not true, and the data type 'signatures' has no minCount above 0")]
    [InlineData("", """ "taskIds": ["Task_Sign"] """, "is not true, and the data type 'signatures' has no minCount")]
    [InlineData(SigneeProvider, "", "is not true, and the data type 'signatures' has no minCount above 0")]
    public void A_Signing_Task_Needs_A_Validator_That_Requires_Signatures(
        string config,
        string dataType,
        string? expectedReason
    )
    {
        var process = Process(SigningTask("Task_Sign", config));
        var metadata = Metadata(SignatureDataType(dataType));

        var diagnostics = Collect(process, metadata);

        if (expectedReason is null)
        {
            Assert.Empty(diagnostics);
            return;
        }

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal(RequiresNoSignature, diagnostic.Id);
        Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
        Assert.Contains(expectedReason, diagnostic.GetMessage());
    }

    [Fact]
    public async System.Threading.Tasks.Task NoWarn_Silences_The_Error_For_An_App_With_A_Validator_Of_Its_Own()
    {
        var process = Process(SigningTask("Task_Sign", ""));
        var metadata = Metadata(SignatureDataType(""));

        var reported = await Analyze(process, metadata, noWarn: false);
        var silenced = await Analyze(process, metadata, noWarn: true);

        var diagnostic = Assert.Single(reported);
        Assert.Equal(RequiresNoSignature, diagnostic.Id);
        Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
        Assert.Empty(silenced);
    }

    [Fact]
    public void The_Message_Says_Who_Can_Send_The_Instance_On_And_How_To_Require_Signatures()
    {
        var process = Process(SigningTask("Task_Sign", SigneeProvider));

        var diagnostic = Assert.Single(Collect(process, Metadata(SignatureDataType(""))));

        Assert.Equal(
            "Signing task 'Task_Sign' requires no signature: <altinn:signatureConfig><altinn:runDefaultValidator> is "
                + "not true, and the data type 'signatures' has no minCount above 0. An instance can then leave the "
                + "task unsigned. Set <altinn:signatureConfig><altinn:runDefaultValidator> to true, and the data "
                + "type's minCount to the fewest signatures the task needs, 1 or more. Add ALTINNAPP1031 to "
                + "<NoWarn> in the project file only if a validator of the app's own requires the signatures of "
                + "every signing task.",
            diagnostic.GetMessage()
        );
        Assert.Equal(ProcessPath, diagnostic.Location.GetLineSpan().Path);
        Assert.Equal("<altinn:signatureConfig", Text(process, diagnostic));
    }

    [Theory]
    [InlineData("", """ "minCount": 1 """, "Set <altinn:signatureConfig><altinn:runDefaultValidator> to true.")]
    [InlineData("", "", "to true, and the data type's minCount to the fewest signatures the task needs, 1 or more.")]
    [InlineData(SigneeProvider, "", "to true, and the data type's minCount to the fewest signatures the task needs")]
    [InlineData(RunDefaultValidator, "", "Set the data type's minCount to the fewest signatures the task needs, 1")]
    [InlineData(RunDefaultValidator + SigneeProvider, "", "Set the data type's minCount to the fewest signatures")]
    public void The_Fix_Is_What_The_Task_Lacks(string config, string dataType, string expectedFix)
    {
        var process = Process(SigningTask("Task_Sign", config));

        var diagnostic = Assert.Single(Collect(process, Metadata(SignatureDataType(dataType))));

        Assert.Contains(expectedFix, diagnostic.GetMessage());
    }

    [Fact]
    public void A_Setting_That_Is_Not_True_Is_Reported_On_Itself()
    {
        var process = Process(
            SigningTask("Task_Sign", "<altinn:runDefaultValidator>false</altinn:runDefaultValidator>")
        );

        var diagnostic = Assert.Single(Collect(process, Metadata(SignatureDataType(""))));

        Assert.Equal("<altinn:runDefaultValidator", Text(process, diagnostic));
    }

    [Fact]
    public void The_Validators_Read_The_Data_Types_With_The_Id_Differently()
    {
        // SigningTaskValidator reads the first data type with the id, DefaultTaskValidator every one that is bound to
        // the task.
        var process = Process(SigningTask("Task_Sign", ""));
        var defaultValidator = Process(SigningTask("Task_Sign", RunDefaultValidator));
        var boundSecond = Metadata(
            SignatureDataType(""),
            SignatureDataType(""" "minCount": 1, "taskIds": ["Task_Sign"] """)
        );
        var countOnSecond = Metadata(SignatureDataType(""), SignatureDataType(""" "minCount": 1 """));

        Assert.Empty(Collect(process, boundSecond));
        Assert.Single(Collect(defaultValidator, countOnSecond));
    }

    [Theory]
    // ALTINNAPP1013 and ALTINNAPP1020 report these, and the app does not start or cannot sign.
    [InlineData("<altinn:signatureDataType>unknown</altinn:signatureDataType>", "")]
    [InlineData(
        "<altinn:signatureDataType>signatures</altinn:signatureDataType><altinn:runDefaultValidator>yes</altinn:runDefaultValidator>",
        ""
    )]
    [InlineData("<altinn:signatureDataType>signatures</altinn:signatureDataType>", """ "minCount": "1" """)]
    [InlineData("<altinn:signatureDataType>signatures</altinn:signatureDataType>", """ "minCount": 1.5 """)]
    [InlineData("<altinn:signatureDataType>signatures</altinn:signatureDataType>", """ "minCount": 1.0 """)]
    [InlineData("<altinn:signatureDataType>signatures</altinn:signatureDataType>", """ "minCount": 0.0 """)]
    [InlineData("<altinn:signatureDataType>signatures</altinn:signatureDataType>", """ "minCount": 1e0 """)]
    [InlineData("<altinn:signatureDataType>signatures</altinn:signatureDataType>", """ "minCount": 3000000000 """)]
    [InlineData("<altinn:signatureDataType>signatures</altinn:signatureDataType>", """ "minCount": null """)]
    public void A_Configuration_The_App_Cannot_Use_Is_Left_To_The_Rules_That_Report_It(string config, string dataType)
    {
        var process = Process(
            Task("Task_Sign", "signing", $"<altinn:signatureConfig>{config}</altinn:signatureConfig>")
        );

        Assert.Empty(Collect(process, Metadata(SignatureDataType(dataType))));
    }

    [Fact]
    public void Only_A_Signing_Task_An_Instance_Can_Reach_Is_Checked()
    {
        var config =
            "<altinn:signatureConfig><altinn:signatureDataType>signatures</altinn:signatureDataType></altinn:signatureConfig>";
        var metadata = Metadata(SignatureDataType(""));

        Assert.Empty(Collect(Process(Task("Task_Other", "myTask", config)), metadata));
        Assert.Empty(Collect(Process(connected: false, Task("Task_Sign", "signing", config)), metadata));
        Assert.Single(Collect(Process(Task("Task_Sign", "signing", config)), metadata));
    }

    [Fact]
    public void A_Signing_Task_Needs_A_Signature_Data_Type_That_No_Earlier_Signing_Task_Uses()
    {
        var required = RunDefaultValidator;
        var metadata = Metadata(SignatureDataType(""" "minCount": 1 """));
        var inSequence = Process(
            [SigningTask("Task_First", required), SigningTask("Task_Second", required)],
            ("StartEvent_1", "Task_First"),
            ("Task_First", "Task_Second"),
            ("Task_Second", "EndEvent_1")
        );
        var onSeparatePaths = Process(
            [SigningTask("Task_First", required), SigningTask("Task_Second", required)],
            ("StartEvent_1", "Task_First"),
            ("StartEvent_1", "Task_Second"),
            ("Task_First", "EndEvent_1"),
            ("Task_Second", "EndEvent_1")
        );

        var diagnostic = Assert.Single(Collect(inSequence, metadata));

        Assert.Equal(RequiresNoSignature, diagnostic.Id);
        Assert.StartsWith(
            "Signing task 'Task_Second' requires no signature: the data type 'signatures' also holds the signatures "
                + "of the signing task 'Task_First', which count in this task. An instance can then leave the task "
                + "unsigned. Give the task a signatureDataType of its own.",
            diagnostic.GetMessage()
        );
        Assert.Equal("<altinn:signatureDataType", Text(inSequence, diagnostic));
        Assert.Empty(Collect(onSeparatePaths, metadata));
    }

    [Fact]
    public void Signing_Tasks_That_Lead_To_Each_Other_Each_Need_A_Signature_Data_Type_Of_Their_Own()
    {
        var process = Process(
            [SigningTask("Task_First", RunDefaultValidator), SigningTask("Task_Second", RunDefaultValidator)],
            ("StartEvent_1", "Task_First"),
            ("Task_First", "Task_Second"),
            ("Task_Second", "Task_First")
        );

        var diagnostics = Collect(process, Metadata(SignatureDataType(""" "minCount": 1 """)));

        Assert.Equal(2, diagnostics.Count);
        Assert.All(diagnostics, d => Assert.Contains("also holds the signatures of the signing task", d.GetMessage()));
    }

    [Fact]
    public void A_Signing_Task_That_Is_Rejected_Leaves_No_Signatures_To_Count_In_Another()
    {
        var metadata = Metadata(SignatureDataType(""" "minCount": 1 """));
        string Alternatives(string backToForm) =>
            Process(
                Task("Task_Form", "data", "")
                    + SigningTask("Task_First", RunDefaultValidator)
                    + SigningTask("Task_Second", RunDefaultValidator)
                    + Gateway("Gateway_First", ["Flow_FirstBack", "Flow_FirstDone"])
                    + Gateway("Gateway_Second", ["Flow_SecondBack", "Flow_SecondDone"]),
                Flow("Flow_Start", "StartEvent_1", "Task_Form")
                    + Flow("Flow_ToFirst", "Task_Form", "Task_First")
                    + Flow("Flow_ToSecond", "Task_Form", "Task_Second")
                    + Flow("Flow_First", "Task_First", "Gateway_First")
                    + Flow("Flow_FirstBack", "Gateway_First", "Task_Form", backToForm)
                    + Flow("Flow_FirstDone", "Gateway_First", "EndEvent_1", """["equals", ["gatewayAction"], "sign"]""")
                    + Flow("Flow_Second", "Task_Second", "Gateway_Second")
                    + Flow("Flow_SecondBack", "Gateway_Second", "Task_Form", backToForm)
                    + Flow(
                        "Flow_SecondDone",
                        "Gateway_Second",
                        "EndEvent_1",
                        """["equals", ["gatewayAction"], "sign"]"""
                    )
            );

        Assert.Empty(Collect(Alternatives("""["equals", ["gatewayAction"], "reject"]"""), metadata));
        Assert.Empty(Collect(Alternatives("""[ "equals", "reject", [ " gatewayAction " ] ]"""), metadata));
        Assert.Empty(Collect(Alternatives("""["not", ["notEquals", ["gatewayAction"], "reject"]]"""), metadata));
        // A condition that can hold when the task is completed.
        Assert.Equal(2, Collect(Alternatives("""["notEquals", ["gatewayAction"], "sign"]"""), metadata).Count);
        Assert.Equal(2, Collect(Alternatives("""["equals", ["gatewayAction"], "confirm"]"""), metadata).Count);
    }

    [Fact]
    public void A_Gateway_Does_Not_Evaluate_The_Condition_Of_Its_Default()
    {
        var process = Process(
            SigningTask("Task_First", RunDefaultValidator)
                + SigningTask("Task_Second", RunDefaultValidator)
                + Gateway("Gateway_First", ["Flow_On"], defaultFlow: "Flow_On"),
            Flow("Flow_Start", "StartEvent_1", "Task_First")
                + Flow("Flow_First", "Task_First", "Gateway_First")
                + Flow("Flow_On", "Gateway_First", "Task_Second", """["equals", ["gatewayAction"], "reject"]""")
                + Flow("Flow_End", "Task_Second", "EndEvent_1")
        );

        var diagnostic = Assert.Single(Collect(process, Metadata(SignatureDataType(""" "minCount": 1 """))));

        Assert.Contains("'Task_Second' requires no signature", diagnostic.GetMessage());
    }

    [Fact]
    public void A_Default_Flow_Taken_Only_When_The_Task_Is_Rejected_Leaves_No_Signatures_To_Count()
    {
        var metadata = Metadata(SignatureDataType(""" "minCount": 1 """));
        string Fallback(string done) =>
            Process(
                SigningTask("Task_First", RunDefaultValidator)
                    + SigningTask("Task_Second", RunDefaultValidator)
                    + Gateway("Gateway_First", ["Flow_Done", "Flow_Fallback"], defaultFlow: "Flow_Fallback"),
                Flow("Flow_Start", "StartEvent_1", "Task_First")
                    + Flow("Flow_First", "Task_First", "Gateway_First")
                    + Flow("Flow_Done", "Gateway_First", "EndEvent_1", done)
                    + Flow("Flow_Fallback", "Gateway_First", "Task_Second")
                    + Flow("Flow_End", "Task_Second", "EndEvent_1")
            );

        Assert.Empty(Collect(Fallback("""["notEquals", ["gatewayAction"], "reject"]"""), metadata));
        Assert.Empty(Collect(Fallback("""[ "notEquals", "reject", [ " gatewayAction " ] ]"""), metadata));
        Assert.Empty(Collect(Fallback("""["not", ["equals", ["gatewayAction"], "reject"]]"""), metadata));
        Assert.Empty(Collect(Fallback("""["not", ["not", ["notEquals", ["gatewayAction"], "reject"]]]"""), metadata));
        // Conditions that an action other than reject can fail, so that the gateway takes its default for it.
        Assert.Single(Collect(Fallback("""["equals", ["gatewayAction"], "sign"]"""), metadata));
        Assert.Single(Collect(Fallback("""["notEquals", ["gatewayAction"], "confirm"]"""), metadata));
        Assert.Single(Collect(Fallback("""["not", ["notEquals", ["gatewayAction"], "reject"]]"""), metadata));
    }

    [Fact]
    public void A_Signing_Task_Needs_A_Signature_Data_Type_That_No_Earlier_Task_Of_Another_Type_Uses()
    {
        const string Signatures =
            "<altinn:signatureConfig><altinn:signatureDataType>signatures</altinn:signatureDataType></altinn:signatureConfig>";
        var metadata = Metadata(SignatureDataType(""" "minCount": 1 """));
        string[] tasks = [Task("Task_Data", "data", Signatures), SigningTask("Task_Sign", RunDefaultValidator)];
        var inSequence = Process(
            tasks,
            ("StartEvent_1", "Task_Data"),
            ("Task_Data", "Task_Sign"),
            ("Task_Sign", "EndEvent_1")
        );
        var signingFirst = Process(
            tasks,
            ("StartEvent_1", "Task_Sign"),
            ("Task_Sign", "Task_Data"),
            ("Task_Data", "EndEvent_1")
        );
        // A task of another type keeps its signatures when it is rejected.
        var onReject = Process(
            string.Concat(tasks) + Gateway("Gateway_Data", ["Flow_Rejected", "Flow_Done"]),
            Flow("Flow_Start", "StartEvent_1", "Task_Data")
                + Flow("Flow_Data", "Task_Data", "Gateway_Data")
                + Flow("Flow_Rejected", "Gateway_Data", "Task_Sign", """["equals", ["gatewayAction"], "reject"]""")
                + Flow("Flow_Done", "Gateway_Data", "EndEvent_1", """["notEquals", ["gatewayAction"], "reject"]""")
                + Flow("Flow_End", "Task_Sign", "EndEvent_1")
        );

        var diagnostic = Assert.Single(Collect(inSequence, metadata));

        Assert.Equal(RequiresNoSignature, diagnostic.Id);
        Assert.StartsWith(
            "Signing task 'Task_Sign' requires no signature: the data type 'signatures' also holds the signatures "
                + "of the task 'Task_Data', which count in this task. An instance can then leave the task unsigned. "
                + "Give the task a signatureDataType of its own.",
            diagnostic.GetMessage()
        );
        Assert.Equal("<altinn:signatureDataType", Text(inSequence, diagnostic));
        Assert.Empty(Collect(signingFirst, metadata));
        Assert.Contains("of the task 'Task_Data'", Assert.Single(Collect(onReject, metadata)).GetMessage());
    }

    [Theory]
    [InlineData(""" "taskIds": ["Task_Sign"] """, false)]
    [InlineData(""" "taskIds": ["Task_Sign", "Task_Data"] """, true)]
    [InlineData(""" "taskIds": [] """, true)]
    [InlineData(""" "taskIds": null """, true)]
    public void A_Task_The_Data_Type_Is_Not_Bound_To_Has_No_Signatures_To_Count(string taskIds, bool reported)
    {
        const string Signatures =
            "<altinn:signatureConfig><altinn:signatureDataType>signatures</altinn:signatureDataType></altinn:signatureConfig>";
        var process = Process(
            [Task("Task_Data", "data", Signatures), SigningTask("Task_Sign", RunDefaultValidator)],
            ("StartEvent_1", "Task_Data"),
            ("Task_Data", "Task_Sign"),
            ("Task_Sign", "EndEvent_1")
        );

        var diagnostics = Collect(process, Metadata(SignatureDataType($""" "minCount": 1, {taskIds} """)));

        Assert.Equal(reported, diagnostics.Count == 1);
    }

    [Fact]
    public void A_Signing_Task_An_Instance_Comes_Back_To_Is_Not_Reported_For_Its_Own_Signatures()
    {
        var process = Process(
            [
                Task("Task_Form", "data", ""),
                SigningTask("Task_Sign", RunDefaultValidator),
                Task("Task_Approve", "confirmation", ""),
            ],
            ("StartEvent_1", "Task_Form"),
            ("Task_Form", "Task_Sign"),
            ("Task_Sign", "Task_Approve"),
            ("Task_Approve", "Task_Form"),
            ("Task_Approve", "EndEvent_1")
        );

        Assert.Empty(Collect(process, Metadata(SignatureDataType(""" "minCount": 1 """))));
    }

    [Fact]
    public void A_Shared_Signature_Data_Type_Is_Not_Reported_For_A_Configuration_The_App_Cannot_Use()
    {
        var process = Process(
            [
                SigningTask("Task_First", RunDefaultValidator),
                SigningTask("Task_Second", "<altinn:runDefaultValidator>yes</altinn:runDefaultValidator>"),
            ],
            ("StartEvent_1", "Task_First"),
            ("Task_First", "Task_Second"),
            ("Task_Second", "EndEvent_1")
        );

        Assert.Empty(Collect(process, Metadata(SignatureDataType(""" "minCount": 1 """))));
    }

    [Fact]
    public void A_Fractional_MinCount_Is_Read_The_Same_In_Every_Culture()
    {
        var process = Process(SigningTask("Task_Sign", RunDefaultValidator + SigneeProvider));
        var metadata = Metadata(
            SignatureDataType(""" "minCount": 1 """),
            """{ "id": "signeeStates", "allowedContributors": ["app:owned"], "minCount": 1.5 }"""
        );
        var culture = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = new CultureInfo("nb-NO");

            Assert.Equal(NotRestricted, Assert.Single(Collect(process, metadata)).Id);
        }
        finally
        {
            CultureInfo.CurrentCulture = culture;
        }
    }

    [Theory]
    [InlineData(Restricted, null, null)]
    [InlineData(
        "",
        "has neither actionRequiredToRead nor actionRequiredToWrite. Only",
        "has neither actionRequiredToRead nor actionRequiredToWrite. Only"
    )]
    [InlineData(
        """ "actionRequiredToWrite": "signature-access" """,
        "has no actionRequiredToRead. Only",
        "has no actionRequiredToRead. Only"
    )]
    [InlineData(
        """ "actionRequiredToRead": "signature-access" """,
        "has no actionRequiredToWrite. Only",
        "has no actionRequiredToWrite. Only"
    )]
    // Storage skips the check for a blank action.
    [InlineData(""" "actionRequiredToRead": " ", "actionRequiredToWrite": null """, "has neither", "has neither")]
    public void Signatures_And_Signee_States_Need_A_Data_Type_That_Requires_An_Action_To_Read_And_Write(
        string dataType,
        string? expectedSignatures,
        string? expectedSigneeStates
    )
    {
        var process = Process(SigningTask("Task_Sign", RunDefaultValidator + SigneeProvider));
        var metadata = Metadata(
            $$"""{ "id": "signatures", "allowedContributors": ["app:owned"], "minCount": 1{{(
                string.IsNullOrWhiteSpace(dataType) ? "" : "," + dataType
            )}} }""",
            $$"""{ "id": "signeeStates", "allowedContributors": ["app:owned"]{{(
                string.IsNullOrWhiteSpace(dataType) ? "" : "," + dataType
            )}} }"""
        );

        var diagnostics = Collect(process, metadata);

        if (expectedSignatures is null || expectedSigneeStates is null)
        {
            Assert.Empty(diagnostics);
            return;
        }

        Assert.All(diagnostics, d => Assert.Equal(NotRestricted, d.Id));
        Assert.All(diagnostics, d => Assert.Equal(DiagnosticSeverity.Error, d.Severity));
        Assert.Collection(
            diagnostics,
            d =>
            {
                Assert.StartsWith(
                    "Task 'Task_Sign' keeps its signatures in the data type 'signatures'",
                    d.GetMessage()
                );
                Assert.Contains(expectedSignatures, d.GetMessage());
                Assert.Equal("<altinn:signatureDataType", Text(process, d));
            },
            d =>
            {
                Assert.StartsWith(
                    "Task 'Task_Sign' keeps its signee states in the data type 'signeeStates'",
                    d.GetMessage()
                );
                Assert.Contains(expectedSigneeStates, d.GetMessage());
                Assert.Equal("<altinn:signeeStatesDataTypeId", Text(process, d));
            }
        );
        Assert.All(
            diagnostics,
            d =>
                Assert.EndsWith(
                    "grant that action to the service owner only in config/authorization/policy.xml. The app reads "
                        + "and writes the data as the service owner. The data holds national identity numbers. If "
                        + "users are to read it, set actionRequiredToRead to another action and grant that one to "
                        + "them and the service owner.",
                    d.GetMessage()
                )
        );
    }

    [Theory]
    [InlineData("data")]
    [InlineData("myTask")]
    public void A_Task_Of_Another_Type_Needs_The_Same_For_The_Signatures_It_Can_Store(string taskType)
    {
        // The sign action signs in any task that has a signature configuration, whatever the task's type and the
        // actions it lists. Only a signing task stores signee states, and only a signing task must require signatures.
        var task = Task(
            "Task_Other",
            taskType,
            $"<altinn:signatureConfig><altinn:signatureDataType>signatures</altinn:signatureDataType>{SigneeProvider}</altinn:signatureConfig>"
        );
        const string SigneeStates = """{ "id": "signeeStates", "allowedContributors": ["app:owned"] }""";
        var metadata = Metadata("""{ "id": "signatures", "allowedContributors": ["app:owned"] }""", SigneeStates);

        var diagnostic = Assert.Single(Collect(Process(task), metadata));

        Assert.Equal(NotRestricted, diagnostic.Id);
        Assert.StartsWith(
            "Task 'Task_Other' keeps its signatures in the data type 'signatures', which has neither",
            diagnostic.GetMessage()
        );
        Assert.Empty(Collect(Process(connected: false, task), metadata));
        Assert.Empty(Collect(Process(task), Metadata(SignatureDataType(""), SigneeStates)));
    }

    /// <summary>
    /// Runs the analyzer as a build does. <c>NoWarn</c> in the project file reaches the compiler as a suppressed
    /// diagnostic option.
    /// </summary>
    private static async System.Threading.Tasks.Task<ImmutableArray<Diagnostic>> Analyze(
        string process,
        string metadata,
        bool noWarn
    )
    {
        var options = new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary);
        if (noWarn)
        {
            options = options.WithSpecificDiagnosticOptions(
                ImmutableDictionary<string, ReportDiagnostic>.Empty.Add(RequiresNoSignature, ReportDiagnostic.Suppress)
            );
        }

        var analyzerOptions = new AnalyzerOptions(
            [new InMemoryAdditionalText(ProcessPath, process), new InMemoryAdditionalText(MetadataPath, metadata)],
            new AltinnAppOptionsProvider(isAltinnApp: true)
        );
        return await CSharpCompilation
            .Create("App", options: options)
            .WithAnalyzers([new SigningTaskAnalyzer()], analyzerOptions)
            .GetAnalyzerDiagnosticsAsync(CancellationToken.None);
    }

    [Theory]
    [InlineData("signing")]
    [InlineData("data")]
    public void A_Task_Must_Not_Sign_Its_Own_Form_Data_With_Shadow_Fields(string taskType)
    {
        var process = Process(Task("Task_Sign", taskType, SignsModel()));
        var metadata = Metadata(SignatureDataType(""" "minCount": 1 """), Model());

        var diagnostic = Assert.Single(Collect(process, metadata));

        Assert.Equal(SignedShadowFields, diagnostic.Id);
        Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
        Assert.Equal(
            "Task 'Task_Sign' signs the data type 'model', which is a data model bound to the task and has "
                + "appLogic.shadowFields. The task cannot remove shadow fields from data it has signed without "
                + "breaking the signature. Remove the shadow fields and appLogic.shadowFields from the data type, and "
                + "keep throwaway data in a separate data model that the task does not sign.",
            diagnostic.GetMessage()
        );
        Assert.Equal("<altinn:dataType", Text(process, diagnostic));
        Assert.Empty(Collect(Process(connected: false, Task("Task_Sign", taskType, SignsModel())), metadata));
    }

    [Fact]
    public void Form_Data_Bound_To_Another_Task_May_Have_Shadow_Fields()
    {
        var process = Process(
            [Task("Task_Form", "data", ""), Task("Task_Sign", "signing", SignsModel())],
            ("StartEvent_1", "Task_Form"),
            ("Task_Form", "Task_Sign"),
            ("Task_Sign", "EndEvent_1")
        );

        Assert.Empty(Collect(process, Metadata(SignatureDataType(""" "minCount": 1 """), Model(task: "Task_Form"))));
    }

    [Fact]
    public void Form_Data_The_Task_Does_Not_Sign_May_Have_Shadow_Fields()
    {
        var process = Process(Task("Task_Sign", "signing", SignsModel()));
        var metadata = Metadata(
            SignatureDataType(""" "minCount": 1 """),
            Model(prefix: null),
            """{ "id": "scratch", "taskIds": ["Task_Sign"], "appLogic": { "classRef": "Scratch", "shadowFields": { "prefix": "SF_" } } }"""
        );

        Assert.Empty(Collect(process, metadata));
    }

    [Theory]
    [InlineData("""{ "classRef": "Model", "shadowFields": { "prefix": "SF_" } }""", true)]
    [InlineData("""{ "classRef": "Model", "shadowFields": { "prefix": "" } }""", true)]
    [InlineData("""{ "ClassRef": "Model", "ShadowFields": { "Prefix": "SF_" } }""", true)]
    [InlineData("""{ "classRef": "Model" }""", false)]
    // The app removes shadow fields by their prefix only.
    [InlineData("""{ "classRef": "Model", "shadowFields": {} }""", false)]
    [InlineData("""{ "classRef": "Model", "shadowFields": { "prefix": null } }""", false)]
    // Only form data has fields.
    [InlineData("""{ "shadowFields": { "prefix": "SF_" } }""", false)]
    public void Only_Form_Data_With_A_Shadow_Field_Prefix_Is_Reported(string appLogic, bool reported)
    {
        var process = Process(Task("Task_Sign", "signing", SignsModel()));
        var model = $$"""{ "id": "model", "taskIds": ["Task_Sign"], "appLogic": {{appLogic}} }""";

        var diagnostics = Collect(process, Metadata(SignatureDataType(""" "minCount": 1 """), model));

        string[] expected = reported ? [SignedShadowFields] : [];
        Assert.Equal(expected, diagnostics.Select(d => d.Id));
    }

    [Fact]
    public void The_Sign_Action_Matches_The_Data_Types_To_Sign_Ignoring_Case()
    {
        var process = Process(Task("Task_Sign", "signing", SignsModel("MODEL")));

        var diagnostic = Assert.Single(Collect(process, Metadata(SignatureDataType(""" "minCount": 1 """), Model())));

        Assert.Equal(SignedShadowFields, diagnostic.Id);
        Assert.Contains("signs the data type 'model'", diagnostic.GetMessage());
    }

    private static List<Diagnostic> Collect(string process, string metadata)
    {
        var diagnostics = new List<Diagnostic>();
        SigningTaskUtils.CollectDiagnostics(
            ImmutableArray.Create<AdditionalText>(
                new InMemoryAdditionalText(ProcessPath, process),
                new InMemoryAdditionalText(MetadataPath, metadata)
            ),
            CancellationToken.None,
            diagnostics
        );
        return diagnostics;
    }

    /// <summary>The text a diagnostic in process.bpmn points at.</summary>
    private static string Text(string process, Diagnostic diagnostic) =>
        process.Substring(diagnostic.Location.SourceSpan.Start, diagnostic.Location.SourceSpan.Length);

    /// <param name="properties">The data type's other properties, such as its minCount and taskIds.</param>
    private static string SignatureDataType(string properties) =>
        $$"""{ "id": "signatures", "allowedContributors": ["app:owned"], {{Restricted}}{{(
            string.IsNullOrWhiteSpace(properties) ? "" : "," + properties
        )}} }""";

    /// <summary>A form data type <c>model</c>, with shadow fields unless <paramref name="prefix"/> is null.</summary>
    private static string Model(string task = "Task_Sign", string? prefix = "SF_")
    {
        var shadowFields = prefix is null ? "" : $$""", "shadowFields": { "prefix": "{{prefix}}" }""";
        return $$"""{ "id": "model", "taskIds": ["{{task}}"], "appLogic": { "classRef": "Model"{{shadowFields}} } }""";
    }

    /// <summary>
    /// The configuration of a task that signs <paramref name="dataType"/> and keeps its signatures in the data type
    /// <c>signatures</c>.
    /// </summary>
    private static string SignsModel(string dataType = "model") =>
        "<altinn:signatureConfig><altinn:signatureDataType>signatures</altinn:signatureDataType>"
        + $"<altinn:dataTypesToSign><altinn:dataType>{dataType}</altinn:dataType></altinn:dataTypesToSign>"
        + RunDefaultValidator
        + "</altinn:signatureConfig>";

    private static string Metadata(params string[] dataTypes) =>
        $$"""
            {
              "id": "ttd/app",
              "org": "ttd",
              "dataTypes": [
                {{string.Join(",\n    ", dataTypes)}}
              ]
            }
            """;

    /// <summary>A signing task that keeps its signatures in the data type <c>signatures</c>.</summary>
    private static string SigningTask(string id, string config) =>
        Task(
            id,
            "signing",
            $"<altinn:signatureConfig><altinn:signatureDataType>signatures</altinn:signatureDataType>{config}</altinn:signatureConfig>"
        );

    private static string Task(string id, string taskType, string config) =>
        $"""
                <bpmn:task id="{id}">
                  <bpmn:extensionElements>
                    <altinn:taskExtension>
                      <altinn:taskType>{taskType}</altinn:taskType>
                      {config}
                    </altinn:taskExtension>
                  </bpmn:extensionElements>
                </bpmn:task>

            """;

    private static string Process(string task) => Process(connected: true, task);

    private static string Process(string[] tasks, params (string Source, string Target)[] flows) =>
        Process(
            string.Concat(tasks),
            string.Concat(flows.Select((flow, index) => Flow($"Flow_{index}", flow.Source, flow.Target)))
        );

    /// <summary>A process with a start event <c>StartEvent_1</c> and an end event <c>EndEvent_1</c>.</summary>
    private static string Process(string nodes, string flows) =>
        $"""
            <?xml version="1.0" encoding="UTF-8"?>
            <bpmn:definitions xmlns:bpmn="http://www.omg.org/spec/BPMN/20100524/MODEL" xmlns:altinn="http://altinn.no/process" id="Definitions_1">
              <bpmn:process id="Altinn_Process_Definition" isExecutable="true">
                <bpmn:startEvent id="StartEvent_1" />
            {nodes}    <bpmn:endEvent id="EndEvent_1" />
            {flows}  </bpmn:process>
            </bpmn:definitions>
            """;

    private static string Flow(string id, string source, string target, string? condition = null) =>
        $"""    <bpmn:sequenceFlow id="{id}" sourceRef="{source}" targetRef="{target}">"""
        + (condition is null ? "" : $"<bpmn:conditionExpression>{condition}</bpmn:conditionExpression>")
        + "</bpmn:sequenceFlow>\n";

    /// <param name="defaultFlow">The id of the gateway's default flow, when it has one.</param>
    private static string Gateway(string id, string[] outgoing, string? defaultFlow = null) =>
        $"""    <bpmn:exclusiveGateway id="{id}"{(defaultFlow is null ? "" : $" default=\"{defaultFlow}\"")}>"""
        + string.Concat(outgoing.Select(flow => $"<bpmn:outgoing>{flow}</bpmn:outgoing>"))
        + "</bpmn:exclusiveGateway>\n";

    /// <param name="connected">Whether a sequence flow leads from the start event to the task.</param>
    private static string Process(bool connected, string task)
    {
        var id = task.Substring(task.IndexOf("id=\"", StringComparison.Ordinal) + 4);
        id = id.Substring(0, id.IndexOf('"'));
        var flow = connected
            ? $"""    <bpmn:sequenceFlow id="Flow_1" sourceRef="StartEvent_1" targetRef="{id}" />""" + "\n"
            : "";
        return $"""
            <?xml version="1.0" encoding="UTF-8"?>
            <bpmn:definitions xmlns:bpmn="http://www.omg.org/spec/BPMN/20100524/MODEL" xmlns:altinn="http://altinn.no/process" id="Definitions_1">
              <bpmn:process id="Altinn_Process_Definition" isExecutable="true">
                <bpmn:startEvent id="StartEvent_1" />
            {task}    <bpmn:endEvent id="EndEvent_1" />
            {flow}  </bpmn:process>
            </bpmn:definitions>
            """;
    }
}
