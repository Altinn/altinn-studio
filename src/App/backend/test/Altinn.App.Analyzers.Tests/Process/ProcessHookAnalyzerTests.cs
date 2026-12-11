using System.Collections.Immutable;
using System.Reflection;
using Altinn.App.Analyzers.Tests.Fixtures;
using Altinn.App.Core.Features.Process;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.Extensions.DependencyInjection;

namespace Altinn.App.Analyzers.Tests.Process;

/// <summary>
/// Runs <see cref="ProcessHookAnalyzer"/> over an app compiled in memory against Altinn.App.Core, with the hooks it
/// registers and a process with the tasks <c>Task_1</c>, <c>Task_2</c> and <c>Task_3</c>.
/// </summary>
public class ProcessHookAnalyzerTests
{
    private const string ProcessPath = "/repo/App/config/process/process.bpmn";
    private const string Starting = nameof(IOnTaskStartingHandler);
    private const string Ending = nameof(IOnTaskEndingHandler);
    private const string Abandoning = nameof(IOnTaskAbandoningHandler);

    private const string Prelude = """
        using System;
        using System.Threading.Tasks;
        using Altinn.App.Core.Features.Process;
        using Microsoft.Extensions.DependencyInjection;
        using Microsoft.Extensions.DependencyInjection.Extensions;

        public static class TaskIds
        {
            public const string First = "Task_1";
        }

        """;

    [Fact]
    public async Task Reports_Each_Rule()
    {
        var diagnostics = await Analyze(
            TaskHook("Everywhere", "=> true;")
                + TaskHook("FirstTaskOnly", "=> taskId == \"Task_1\";")
                + TaskHook("Misspelled", "=> taskId == \"Task_l\";", Ending)
                + ProcessEndedHook("Archive")
                + ProcessEndedHook("Notify")
                + Registrations(
                    "services.AddTransient<IOnTaskStartingHandler, Everywhere>();",
                    "services.AddTransient<IOnTaskStartingHandler, FirstTaskOnly>();",
                    "services.AddTransient<IOnTaskEndingHandler, Misspelled>();",
                    "services.AddTransient<IOnProcessEndedHandler, Archive>();",
                    "services.AddTransient<IOnProcessEndedHandler, Notify>();"
                )
        );

        Assert.Equal(["ALTINNAPP1029", "ALTINNAPP1027", "ALTINNAPP1028"], diagnostics.Select(d => d.Id));
        await Verify(diagnostics);
    }

    [Theory]
    [InlineData("=> taskId == \"Task_1\";", "Task_1")]
    [InlineData("=> \"Task_1\" == taskId;", "Task_1")]
    [InlineData("=> taskId == TaskIds.First;", "Task_1")]
    [InlineData("{ return taskId == \"Task_1\"; }", "Task_1")]
    [InlineData("=> taskId is \"Task_1\" or \"Task_3\";", "Task_1,Task_3")]
    [InlineData("=> taskId is not (\"Task_1\" or \"Task_2\");", "Task_3")]
    [InlineData("=> string.Equals(taskId, \"Task_1\");", "Task_1")]
    [InlineData("=> taskId.Equals(\"Task_1\");", "Task_1")]
    [InlineData("=> string.Equals(taskId, \"Task_1\", StringComparison.Ordinal);", "Task_1")]
    [InlineData("=> taskId != \"Task_2\";", "Task_1,Task_3")]
    [InlineData("=> !(taskId == \"Task_1\");", "Task_2,Task_3")]
    [InlineData("=> taskId == \"Task_1\" || taskId == \"Task_3\";", "Task_1,Task_3")]
    [InlineData("=> taskId != \"Task_1\" && taskId != \"Task_3\";", "Task_2")]
    [InlineData("=> false;", "")]
    public async Task Reduces_Each_Supported_Body(string shouldRunForTask, string expectedTasks)
    {
        var diagnostics = await Analyze(
            TaskHook("Everywhere", "=> true;")
                + TaskHook("Second", shouldRunForTask)
                + Registrations(
                    "services.AddTransient<IOnTaskStartingHandler, Everywhere>();",
                    "services.AddTransient<IOnTaskStartingHandler, Second>();"
                )
        );

        Assert.Equal(expectedTasks, string.Join(",", OverlappingTasks(diagnostics)));
        Assert.All(diagnostics, d => Assert.Equal("ALTINNAPP1027", d.Id));
    }

    [Theory]
    [InlineData("=> _enabled;")]
    [InlineData("=> Array.IndexOf(_tasks, taskId) >= 0;")]
    [InlineData("=> taskId.StartsWith(\"Task_1\");")]
    [InlineData("=> taskId == \"Task_1\" && _enabled;")]
    [InlineData("=> taskId switch { \"Task_1\" => true, _ => false };")]
    [InlineData("=> string.Equals(taskId, \"Task_1\", StringComparison.OrdinalIgnoreCase);")]
    [InlineData("=> (object)taskId == \"Task_1\";")]
    [InlineData("{ var id = taskId; return id == \"Task_1\"; }")]
    [InlineData("=> taskId == \"Task_9\" && _enabled;")]
    public async Task Skips_Bodies_It_Cannot_Reduce(string shouldRunForTask)
    {
        // The second hook may well run for Task_1 too, but nothing the analyzer can read says so.
        var diagnostics = await Analyze(
            TaskHook("Everywhere", "=> true;")
                + TaskHook("Second", shouldRunForTask)
                + Registrations(
                    "services.AddTransient<IOnTaskStartingHandler, Everywhere>();",
                    "services.AddTransient<IOnTaskStartingHandler, Second>();"
                )
        );

        Assert.Empty(diagnostics);
    }

    [Fact]
    public async Task Hooks_Of_Different_Kinds_Run_Together()
    {
        var diagnostics = await Analyze(
            TaskHook("Start", "=> true;")
                + TaskHook("End", "=> true;", Ending)
                + TaskHook("Abandon", "=> true;", Abandoning)
                + Registrations(
                    "services.AddTransient<IOnTaskStartingHandler, Start>();",
                    "services.AddTransient<IOnTaskEndingHandler, End>();",
                    "services.AddTransient<IOnTaskAbandoningHandler, Abandon>();"
                )
        );

        Assert.Empty(diagnostics);
    }

    [Fact]
    public async Task A_Class_That_Is_Not_Registered_Does_Not_Count()
    {
        // Nothing scans for hooks, so the unregistered class never runs, and its misspelled id does not matter.
        var diagnostics = await Analyze(
            TaskHook("Registered", "=> true;")
                + TaskHook("Unregistered", "=> taskId is \"Task_1\" or \"Task_l\";")
                + ProcessEndedHook("Archive")
                + ProcessEndedHook("UnregisteredArchive")
                + Registrations(
                    "services.AddTransient<IOnTaskStartingHandler, Registered>();",
                    "services.AddTransient<IOnProcessEndedHandler, Archive>();"
                )
        );

        Assert.Empty(diagnostics);
    }

    [Fact]
    public async Task A_Class_Registered_Twice_Counts_Twice()
    {
        // The service provider returns an instance per registration, and both run.
        var diagnostics = await Analyze(
            TaskHook("FirstTaskOnly", "=> taskId == \"Task_1\";")
                + Registrations(
                    "services.AddTransient<IOnTaskStartingHandler, FirstTaskOnly>();",
                    "services.AddScoped<IOnTaskStartingHandler, FirstTaskOnly>();"
                )
        );

        Assert.Equal(["Task_1"], OverlappingTasks(diagnostics));
        Assert.Contains("FirstTaskOnly, FirstTaskOnly", Assert.Single(diagnostics).GetMessage());
    }

    [Theory]
    [InlineData("services.AddScoped<IOnTaskStartingHandler, Second>();")]
    [InlineData("services.AddSingleton<IOnTaskStartingHandler>(new Second());")]
    [InlineData("services.AddTransient<IOnTaskStartingHandler>(sp => new Second());")]
    [InlineData("services.AddSingleton<IOnTaskStartingHandler, Second>(sp => new Second());")]
    [InlineData("services.AddTransient(typeof(IOnTaskStartingHandler), typeof(Second));")]
    [InlineData("services.AddTransient(typeof(IOnTaskStartingHandler), sp => new Second());")]
    [InlineData("ServiceCollectionServiceExtensions.AddTransient<IOnTaskStartingHandler, Second>(services);")]
    [InlineData("services.AddTransient<Unrelated>().AddTransient<IOnTaskStartingHandler, Second>();")]
    [InlineData("try { services.AddTransient<IOnTaskStartingHandler, Second>(); } finally { }")]
    [InlineData("try { services.AddTransient<IOnTaskStartingHandler, Second>(); } catch (Exception) { }")]
    public async Task Reads_Each_Registration_Form(string registration)
    {
        var diagnostics = await Analyze(
            TaskHook("Everywhere", "=> true;")
                + TaskHook("Second", "=> taskId == \"Task_1\";")
                + "public sealed class Unrelated { }\n"
                + Registrations("services.AddTransient<IOnTaskStartingHandler, Everywhere>();", registration)
        );

        Assert.Equal(["Task_1"], OverlappingTasks(diagnostics));
    }

    [Theory]
    [InlineData("if (enabled) services.AddTransient<IOnTaskStartingHandler, Second>();")]
    [InlineData("if (enabled) { } else { services.AddTransient<IOnTaskStartingHandler, Second>(); }")]
    [InlineData("foreach (var _ in new[] { 1 }) services.AddTransient<IOnTaskStartingHandler, Second>();")]
    [InlineData("try { } catch { services.AddTransient<IOnTaskStartingHandler, Second>(); }")]
    [InlineData("_ = enabled ? services.AddTransient<IOnTaskStartingHandler, Second>() : services;")]
    [InlineData("Action register = () => services.AddTransient<IOnTaskStartingHandler, Second>(); register();")]
    [InlineData("services.AddTransient<IOnTaskStartingHandler>(sp => sp.GetRequiredService<Second>());")]
    [InlineData("services.TryAddTransient<IOnTaskStartingHandler, Second>();")]
    [InlineData("services.TryAddEnumerable(ServiceDescriptor.Transient<IOnTaskStartingHandler, Second>());")]
    [InlineData("services.AddKeyedTransient<IOnTaskStartingHandler, Second>(\"key\");")]
    [InlineData(
        "void Add<T>() where T : class, IOnTaskStartingHandler => services.AddTransient<IOnTaskStartingHandler, T>(); Add<Second>();"
    )]
    public async Task Skips_Registrations_It_Cannot_Count(string registration)
    {
        var diagnostics = await Analyze(
            TaskHook("Everywhere", "=> true;")
                + TaskHook("Second", "=> taskId == \"Task_1\";")
                + Registrations("services.AddTransient<IOnTaskStartingHandler, Everywhere>();", registration)
        );

        Assert.Empty(diagnostics);
    }

    [Fact]
    public async Task Registrations_In_One_Local_Function_Add_Up()
    {
        // Program.cs registers in the local function RegisterCustomAppServices.
        var diagnostics = await Analyze(
            TaskHook("Everywhere", "=> true;")
                + TaskHook("Second", "=> taskId == \"Task_1\";")
                + ProcessEndedHook("Archive")
                + ProcessEndedHook("Notify")
                + Registrations(
                    """
                    void RegisterCustomAppServices(IServiceCollection appServices)
                    {
                        appServices.AddTransient<IOnTaskStartingHandler, Everywhere>();
                        appServices.AddTransient<IOnTaskStartingHandler, Second>();
                        appServices.AddTransient<IOnProcessEndedHandler, Archive>();
                        appServices.AddTransient<IOnProcessEndedHandler, Notify>();
                    }
                    RegisterCustomAppServices(services);
                    """
                )
        );

        Assert.Equal(["ALTINNAPP1027", "ALTINNAPP1028"], diagnostics.Select(d => d.Id));
        Assert.Equal(["Task_1"], OverlappingTasks(diagnostics));
    }

    [Fact]
    public async Task Alternative_Helpers_Do_Not_Add_Up()
    {
        var diagnostics = await Analyze(
            TaskHook("Dev", "=> taskId == \"Task_1\";")
                + TaskHook("Prod", "=> taskId == \"Task_1\";")
                + ProcessEndedHook("DevEnd")
                + ProcessEndedHook("ProdEnd")
                + """
                public static class Helpers
                {
                    public static void AddDev(IServiceCollection services)
                    {
                        services.AddTransient<IOnTaskStartingHandler, Dev>();
                        services.AddTransient<IOnProcessEndedHandler, DevEnd>();
                    }

                    public static void AddProd(IServiceCollection services)
                    {
                        services.AddTransient<IOnTaskStartingHandler, Prod>();
                        services.AddTransient<IOnProcessEndedHandler, ProdEnd>();
                    }
                }

                """
                + Registrations("if (enabled) Helpers.AddDev(services); else Helpers.AddProd(services);")
        );

        Assert.Empty(diagnostics);
    }

    [Fact]
    public async Task A_Helper_Nothing_Calls_Does_Not_Add_Up()
    {
        var diagnostics = await Analyze(
            TaskHook("Everywhere", "=> true;")
                + TaskHook("Second", "=> taskId == \"Task_1\";")
                + """
                public static class Helpers
                {
                    public static void NeverCalled(IServiceCollection services)
                    {
                        services.AddTransient<IOnTaskStartingHandler, Second>();
                    }
                }

                """
                + Registrations("services.AddTransient<IOnTaskStartingHandler, Everywhere>();")
        );

        Assert.Empty(diagnostics);
    }

    [Fact]
    public async Task A_Local_Function_And_The_Method_Around_It_Do_Not_Add_Up()
    {
        // The local function may never be called, or run only sometimes.
        var diagnostics = await Analyze(
            TaskHook("Everywhere", "=> true;")
                + TaskHook("Second", "=> taskId == \"Task_1\";")
                + Registrations(
                    """
                    void Register() => services.AddTransient<IOnTaskStartingHandler, Second>();
                    services.AddTransient<IOnTaskStartingHandler, Everywhere>();
                    if (enabled) Register();
                    """
                )
        );

        Assert.Empty(diagnostics);
    }

    [Theory]
    [InlineData(
        "services.AddTransient<IOnTaskStartingHandler, Everywhere>(); var other = new ServiceCollection(); other.AddTransient<IOnTaskStartingHandler, Second>();"
    )]
    [InlineData(
        "services.AddTransient<IOnTaskStartingHandler, Everywhere>(); services = new ServiceCollection(); services.AddTransient<IOnTaskStartingHandler, Second>();"
    )]
    [InlineData(
        "services.AddTransient<IOnTaskStartingHandler, Everywhere>(); Collections.Reset(ref services); services.AddTransient<IOnTaskStartingHandler, Second>();"
    )]
    [InlineData(
        "services.AddTransient<IOnTaskStartingHandler, Everywhere>(); services.Fresh().AddTransient<IOnTaskStartingHandler, Second>();"
    )]
    [InlineData(
        "{ var s = services; s.AddTransient<IOnTaskStartingHandler, Everywhere>(); } { var s = new ServiceCollection(); s.AddTransient<IOnTaskStartingHandler, Second>(); }"
    )]
    [InlineData(
        "var holder = new Holder(); holder.Services.AddTransient<IOnTaskStartingHandler, Everywhere>(); holder.Services = new ServiceCollection(); holder.Services.AddTransient<IOnTaskStartingHandler, Second>();"
    )]
    [InlineData(
        "ref var current = ref services; services.AddTransient<IOnTaskStartingHandler, Everywhere>(); current = new ServiceCollection(); services.AddTransient<IOnTaskStartingHandler, Second>();"
    )]
    [InlineData(
        "IServiceCollection scratch = new ServiceCollection(); ref var current = ref (enabled ? ref services : ref scratch); services.AddTransient<IOnTaskStartingHandler, Everywhere>(); current = new ServiceCollection(); services.AddTransient<IOnTaskStartingHandler, Second>();"
    )]
    [InlineData(
        "IServiceCollection scratch = new ServiceCollection(); services.AddTransient<IOnTaskStartingHandler, Everywhere>(); (enabled ? ref services : ref scratch) = new ServiceCollection(); services.AddTransient<IOnTaskStartingHandler, Second>();"
    )]
    [InlineData(
        "Action reset = () => services = new ServiceCollection(); void Register() { services.AddTransient<IOnTaskStartingHandler, Everywhere>(); reset(); services.AddTransient<IOnTaskStartingHandler, Second>(); } Register();"
    )]
    public async Task Registrations_On_Different_Collections_Do_Not_Add_Up(string registrations)
    {
        var diagnostics = await Analyze(
            TaskHook("Everywhere", "=> true;")
                + TaskHook("Second", "=> taskId == \"Task_1\";")
                + """
                public static class Collections
                {
                    public static IServiceCollection Fresh(this IServiceCollection services) => new ServiceCollection();

                    public static void Reset(ref IServiceCollection services) => services = new ServiceCollection();
                }

                public sealed class Holder
                {
                    public IServiceCollection Services { get; set; } = new ServiceCollection();
                }

                """
                + Registrations(registrations)
        );

        Assert.Empty(diagnostics);
    }

    [Theory]
    [InlineData(
        "try { services.AddTransient<IOnTaskStartingHandler, Everywhere>(); return; } catch (Exception) { } services.AddTransient<IOnTaskStartingHandler, Second>();"
    )]
    [InlineData(
        "if (enabled) goto fallback; services.AddTransient<IOnTaskStartingHandler, Everywhere>(); return; fallback: ; services.AddTransient<IOnTaskStartingHandler, Second>();"
    )]
    public async Task Registrations_On_Separate_Paths_Do_Not_Add_Up(string registrations)
    {
        // Each path registers one hook: the first, or after an exception or the jump, the second.
        var diagnostics = await Analyze(
            TaskHook("Everywhere", "=> true;")
                + TaskHook("Second", "=> taskId == \"Task_1\";")
                + Registrations(registrations)
        );

        Assert.Empty(diagnostics);
    }

    [Fact]
    public async Task A_Factory_Result_Behind_A_User_Defined_Conversion_Is_Not_Read()
    {
        // The service provider gets the Inactive the conversion makes, not the Second the factory creates.
        var diagnostics = await Analyze(
            TaskHook("Everywhere", "=> true;")
                + TaskHook("Second", "=> taskId == \"Task_1\";")
                + """
                public sealed class Inactive : IOnTaskStartingHandler
                {
                    public bool ShouldRunForTask(string taskId) => false;

                    public Task<HandlerResult> Execute(OnTaskStartingContext context) => throw new NotImplementedException();

                    public static implicit operator Inactive(Second second) => new();
                }

                """
                + Registrations(
                    "services.AddTransient<IOnTaskStartingHandler, Everywhere>();",
                    "services.AddSingleton<IOnTaskStartingHandler, Inactive>(_ => new Second());"
                )
        );

        Assert.Empty(diagnostics);
    }

    [Fact]
    public async Task Registrations_In_A_Constructor_Add_Up()
    {
        var diagnostics = await Analyze(
            TaskHook("Everywhere", "=> true;")
                + TaskHook("Second", "=> taskId == \"Task_1\";")
                + """
                public sealed class Startup
                {
                    public Startup(IServiceCollection services)
                    {
                        services.AddTransient<IOnTaskStartingHandler, Everywhere>();
                        services.AddTransient<IOnTaskStartingHandler, Second>();
                    }
                }

                """
        );

        Assert.Equal(["Task_1"], OverlappingTasks(diagnostics));
    }

    [Theory]
    [InlineData("services.RemoveAll<IOnTaskStartingHandler>();")]
    [InlineData("services.RemoveAll(typeof(IOnTaskStartingHandler));")]
    [InlineData("services.Replace(ServiceDescriptor.Transient<IOnTaskStartingHandler, Second>());")]
    [InlineData("services.Replace(ServiceDescriptor.Transient(typeof(IOnTaskStartingHandler), typeof(Second)));")]
    [InlineData(
        "services.Replace(new ServiceDescriptor(typeof(IOnTaskStartingHandler), typeof(Second), ServiceLifetime.Transient));"
    )]
    [InlineData("var descriptor = services[0]; services.Remove(descriptor);")]
    [InlineData("var descriptor = services[0]; services.Replace(descriptor);")]
    [InlineData("services.RemoveAt(0);")]
    [InlineData("services.Clear();")]
    [InlineData("services[0] = ServiceDescriptor.Transient<Unrelated, Unrelated>();")]
    [InlineData("if (enabled) services.RemoveAll<IOnTaskStartingHandler>();")]
    [InlineData("Action<ServiceDescriptor> remove = d => services.Remove(d); remove(services[0]);")]
    [InlineData(
        "void Cleanup(IServiceCollection collection) => collection.RemoveAll<IOnTaskStartingHandler>(); Cleanup(services);"
    )]
    [InlineData("Helpers.RemoveDefaults(services);")]
    [InlineData("services.RemoveAllKeyed<IOnTaskStartingHandler>(null);")]
    [InlineData("object key = \"test\"; services.RemoveAllKeyed<IOnTaskStartingHandler>(key);")]
    [InlineData("services.Replace(Helpers.Make(\"label\"));")]
    public async Task A_Hook_The_App_May_Remove_Or_Replace_Does_Not_Add_Up(string removal)
    {
        var diagnostics = await Analyze(
            TaskHook("Everywhere", "=> true;")
                + TaskHook("Second", "=> taskId == \"Task_1\";")
                + """
                public sealed class Unrelated { }

                public static class Helpers
                {
                    public static void RemoveDefaults(IServiceCollection services) { }

                    // An unkeyed descriptor, whatever its parameter is called.
                    public static ServiceDescriptor Make(string serviceKey) =>
                        ServiceDescriptor.Transient<IOnTaskStartingHandler, Second>();
                }

                """
                + Registrations(
                    "services.AddTransient<IOnTaskStartingHandler, Everywhere>();",
                    removal,
                    "services.AddTransient<IOnTaskStartingHandler, Second>();"
                )
        );

        Assert.Empty(diagnostics);
    }

    [Theory]
    [InlineData("services.RemoveAll<Unrelated>();")]
    [InlineData("services.RemoveAllKeyed<IOnTaskStartingHandler>(\"test\");")]
    [InlineData("services.RemoveAllKeyed(typeof(IOnTaskStartingHandler), \"test\");")]
    [InlineData("services.Replace(ServiceDescriptor.KeyedTransient<IOnTaskStartingHandler, Second>(\"test\"));")]
    [InlineData("services.RemoveAll<IOnTaskEndingHandler>();")]
    [InlineData("services.RemoveAll(typeof(Unrelated));")]
    [InlineData("services.Replace(ServiceDescriptor.Transient<Unrelated, Unrelated>());")]
    [InlineData("_ = \"a\".Replace(\"a\", \"b\");")]
    public async Task Removing_Something_Else_Keeps_The_Overlap(string removal)
    {
        var diagnostics = await Analyze(
            TaskHook("Everywhere", "=> true;")
                + TaskHook("Second", "=> taskId == \"Task_1\";")
                + "public sealed class Unrelated { }\n"
                + Registrations(
                    "services.AddTransient<IOnTaskStartingHandler, Everywhere>();",
                    removal,
                    "services.AddTransient<IOnTaskStartingHandler, Second>();"
                )
        );

        Assert.Equal(["Task_1"], OverlappingTasks(diagnostics));
    }

    [Fact]
    public async Task A_Removed_Process_Ended_Hook_Does_Not_Add_Up()
    {
        var diagnostics = await Analyze(
            ProcessEndedHook("Archive")
                + ProcessEndedHook("Notify")
                + Registrations(
                    "services.AddTransient<IOnProcessEndedHandler, Archive>();",
                    "services.RemoveAll<IOnProcessEndedHandler>();",
                    "services.AddTransient<IOnProcessEndedHandler, Notify>();"
                )
        );

        Assert.Empty(diagnostics);
    }

    [Fact]
    public async Task A_Misspelled_Id_Is_Reported_However_The_Hook_Is_Registered()
    {
        // Unlike the errors, the warning does not depend on which registrations run together.
        var diagnostics = await Analyze(
            TaskHook("Misspelled", "=> taskId == \"Task_l\";")
                + """
                public static class Helpers
                {
                    public static void NeverCalled(IServiceCollection services)
                    {
                        services.AddTransient<IOnTaskStartingHandler, Misspelled>();
                    }
                }

                """
                + Registrations("services.RemoveAll<IOnTaskStartingHandler>();")
        );

        Assert.Equal(["ALTINNAPP1029"], diagnostics.Select(d => d.Id));
    }

    [Fact]
    public async Task The_Most_Derived_Or_Explicit_ShouldRunForTask_Is_Read()
    {
        var diagnostics = await Analyze(
            TaskHook("Everywhere", "=> true;")
                + """
                public abstract class HookBase : IOnTaskStartingHandler
                {
                    public virtual bool ShouldRunForTask(string taskId) => true;
                    public Task<HandlerResult> Execute(OnTaskStartingContext context) => throw new NotImplementedException();
                }

                public sealed class Overriding : HookBase
                {
                    public override bool ShouldRunForTask(string taskId) => taskId == "Task_2";
                }

                public sealed class Explicit : IOnTaskEndingHandler
                {
                    bool IOnTaskEndingHandler.ShouldRunForTask(string taskId) => taskId == "Task_3";
                    public Task<HandlerResult> Execute(OnTaskEndingContext context) => throw new NotImplementedException();
                }

                """
                + TaskHook("EverywhereEnding", "=> true;", Ending)
                + Registrations(
                    "services.AddTransient<IOnTaskStartingHandler, Everywhere>();",
                    "services.AddTransient<IOnTaskStartingHandler, Overriding>();",
                    "services.AddTransient<IOnTaskEndingHandler, Explicit>();",
                    "services.AddTransient<IOnTaskEndingHandler, EverywhereEnding>();"
                )
        );

        Assert.Equal(["Task_2", "Task_3"], OverlappingTasks(diagnostics));
    }

    [Theory]
    [InlineData("services.AddTransient<IOnProcessEndedHandler, Notify>();", true)]
    [InlineData("services.AddTransient<IOnProcessEndedHandler, Archive>();", true)]
    [InlineData("services.AddSingleton<IOnProcessEndedHandler>(sp => sp.GetRequiredService<Notify>());", true)]
    [InlineData("if (enabled) services.AddTransient<IOnProcessEndedHandler, Notify>();", false)]
    [InlineData("services.AddTransient<Notify>();", false)]
    public async Task Counts_Process_Ended_Hooks_By_Registration(string registration, bool isError)
    {
        // The runtime counts them without creating them, so a factory counts even though its class is unknown.
        var diagnostics = await Analyze(
            ProcessEndedHook("Archive")
                + ProcessEndedHook("Notify")
                + Registrations("services.AddTransient<IOnProcessEndedHandler, Archive>();", registration)
        );

        string[] expected = isError ? ["ALTINNAPP1028"] : [];
        Assert.Equal(expected, diagnostics.Select(d => d.Id));
    }

    [Fact]
    public async Task Process_Ended_Hooks_Are_Checked_Without_A_Process()
    {
        var diagnostics = await Analyze(
            ProcessEndedHook("Archive")
                + ProcessEndedHook("Notify")
                + TaskHook("Everywhere", "=> true;")
                + TaskHook("Second", "=> true;")
                + Registrations(
                    "services.AddTransient<IOnProcessEndedHandler, Archive>();",
                    "services.AddTransient<IOnProcessEndedHandler, Notify>();",
                    "services.AddTransient<IOnTaskStartingHandler, Everywhere>();",
                    "services.AddTransient<IOnTaskStartingHandler, Second>();"
                ),
            process: null
        );

        Assert.Equal(["ALTINNAPP1028"], diagnostics.Select(d => d.Id));
    }

    [Fact]
    public async Task Warns_At_Each_Compared_Id_That_Is_Not_A_Task()
    {
        var diagnostics = await Analyze(
            TaskHook("Misspelled", "=> taskId is \"Task_1\" or \"EndEvent_1\" || taskId != \"Task_4\";")
                + Registrations("services.AddTransient<IOnTaskStartingHandler, Misspelled>();")
        );

        Assert.All(diagnostics, d => Assert.Equal("ALTINNAPP1029", d.Id));
        Assert.Equal(
            ["\"EndEvent_1\"", "\"Task_4\""],
            diagnostics.Select(d => d.Location.SourceTree?.GetText().ToString(d.Location.SourceSpan))
        );
        Assert.Contains("'EndEvent_1' is a <bpmn:endEvent> in process.bpmn, not a task", diagnostics[0].GetMessage());
    }

    [Fact]
    public async Task Projects_That_Are_Not_Apps_Are_Not_Analyzed()
    {
        var diagnostics = await Analyze(
            TaskHook("Everywhere", "=> true;")
                + TaskHook("Second", "=> true;")
                + Registrations(
                    "services.AddTransient<IOnTaskStartingHandler, Everywhere>();",
                    "services.AddTransient<IOnTaskStartingHandler, Second>();"
                ),
            isAltinnApp: false
        );

        Assert.Empty(diagnostics);
    }

    private static IEnumerable<string> OverlappingTasks(ImmutableArray<Diagnostic> diagnostics) =>
        diagnostics.Where(d => d.Id == "ALTINNAPP1027").Select(d => d.GetMessage().Split('\'')[1]);

    private static async Task<ImmutableArray<Diagnostic>> Analyze(
        string source,
        string? process = Process,
        bool isAltinnApp = true
    )
    {
        var references = AppDomain
            .CurrentDomain.GetAssemblies()
            .Where(assembly => !assembly.IsDynamic && !string.IsNullOrWhiteSpace(assembly.Location))
            .Append(typeof(IOnTaskStartingHandler).Assembly)
            .Append(typeof(ServiceCollectionServiceExtensions).Assembly)
            // Where the factories' IServiceProvider is forwarded from.
            .Append(Assembly.Load("System.ComponentModel"))
            .Distinct()
            .Select(assembly => MetadataReference.CreateFromFile(assembly.Location));

        var compilation = CSharpCompilation.Create(
            "App",
            [CSharpSyntaxTree.ParseText(Prelude + source, path: "/repo/App/Hooks.cs")],
            references,
            new CSharpCompilationOptions(
                OutputKind.DynamicallyLinkedLibrary,
                nullableContextOptions: NullableContextOptions.Enable
            )
        );
        Assert.Empty(compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error));

        var options = new AnalyzerOptions(
            process is null ? [] : [new InMemoryAdditionalText(ProcessPath, process)],
            new AltinnAppOptionsProvider(isAltinnApp)
        );
        var diagnostics = await compilation
            .WithAnalyzers([new ProcessHookAnalyzer()], options)
            .GetAnalyzerDiagnosticsAsync(CancellationToken.None);
        return [.. diagnostics.OrderBy(d => d.Location.SourceSpan.Start).ThenBy(d => d.GetMessage())];
    }

    private static string TaskHook(string name, string shouldRunForTask, string hook = Starting) =>
        $$"""
            public sealed class {{name}} : {{hook}}
            {
                private readonly bool _enabled = true;
                private static readonly string[] _tasks = ["Task_1"];

                public bool ShouldRunForTask(string taskId) {{shouldRunForTask}}

                public Task<HandlerResult> Execute({{hook[1..^"Handler".Length]}}Context context) =>
                    throw new NotImplementedException();
            }

            """;

    private static string ProcessEndedHook(string name) =>
        $$"""
            public sealed class {{name}} : IOnProcessEndedHandler
            {
                public Task<HandlerResult> Execute(OnProcessEndedContext context) => throw new NotImplementedException();
            }

            """;

    private static string Registrations(params string[] statements) =>
        $$"""
            public static class Registrations
            {
                public static void Register(IServiceCollection services, bool enabled)
                {
                    {{string.Join("\n", statements)}}
                }
            }

            """;

    private const string Process = """
        <?xml version="1.0" encoding="UTF-8"?>
        <bpmn:definitions xmlns:bpmn="http://www.omg.org/spec/BPMN/20100524/MODEL" id="Definitions_1">
          <bpmn:process id="Altinn_Process_Definition" isExecutable="true">
            <bpmn:startEvent id="StartEvent_1" />
            <bpmn:task id="Task_1" />
            <bpmn:task id="Task_2" />
            <bpmn:serviceTask id="Task_3" />
            <bpmn:endEvent id="EndEvent_1" />
          </bpmn:process>
        </bpmn:definitions>
        """;
}
