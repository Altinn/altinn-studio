using System.Collections.Immutable;
using System.Text;
using Altinn.App.Core.Configuration;
using Altinn.App.Core.Constants;
using Altinn.App.Core.EFormidling.Implementation;
using Altinn.App.Core.EFormidling.Interface;
using Altinn.App.Core.Features;
using Altinn.App.Core.Internal.App;
using Altinn.App.Core.Internal.Process;
using Altinn.App.Core.Internal.Process.Elements;
using Altinn.App.Core.Internal.Process.Elements.AltinnExtensionProperties;
using Altinn.App.Core.Internal.Runtime;
using Altinn.App.Tests.Common.Mocks;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;

namespace Altinn.App.Core.Tests.Internal.Runtime;

public sealed class RuntimeConfigurationCheckTests : IDisposable
{
    private const string HostName = "GeneralSettings:HostName";
    private const string EventsEndpoint = "PlatformSettings:ApiEventsEndpoint";
    private const string EFormidlingBaseUrl = "EFormidlingClientSettings:BaseUrl";
    private const string EFormidlingSender = "AppSettings:EFormidlingSender";

    private readonly string _runtimeDirectory = RuntimeDirectoryTestEnvironment.Create(
        Directory.CreateTempSubdirectory("altinn-app-runtime-").FullName
    );

    private static IReadOnlySet<RuntimeFeature> None => new HashSet<RuntimeFeature>();

    [Fact]
    public void A_Required_Key_Without_A_Value_Is_Missing()
    {
        var requirements = new RuntimeRequirements(None, "tt02");

        var problems = requirements.Check(key => key != HostName);

        Assert.Equal([new RuntimeConfigurationProblem.MissingValue(HostName)], problems);
    }

    [Fact]
    public void Optional_Keys_And_The_Keys_Of_Features_The_App_Does_Not_Use_Are_Not_Required()
    {
        var requirements = new RuntimeRequirements(None, "tt02");

        var problems = requirements.Check(IsAlwaysRequired);

        Assert.Empty(problems);
    }

    [Fact]
    public void The_Keys_Of_A_Feature_The_App_Uses_Are_Required()
    {
        var requirements = new RuntimeRequirements(new HashSet<RuntimeFeature> { RuntimeFeature.Events }, "tt02");

        var problems = requirements.Check(IsAlwaysRequired);

        Assert.Equal([new RuntimeConfigurationProblem.MissingValue(EventsEndpoint)], problems);
    }

    [Fact]
    public void A_Feature_The_Environment_Does_Not_Supply_Is_Unavailable_And_Its_Keys_Are_Not_Asked_For()
    {
        var requirements = new RuntimeRequirements(
            new HashSet<RuntimeFeature> { RuntimeFeature.EFormidling },
            RuntimeRequirements.LocalEnvironment
        );

        var problems = requirements.Check(IsAlwaysRequired);

        Assert.Equal(
            [new RuntimeConfigurationProblem.FeatureUnavailable("eFormidling", RuntimeRequirements.LocalEnvironment)],
            problems
        );
    }

    [Fact]
    public void A_Feature_The_Environment_Supplies_Requires_Its_Keys()
    {
        var requirements = new RuntimeRequirements(new HashSet<RuntimeFeature> { RuntimeFeature.EFormidling }, "tt02");

        var problems = requirements.Check(IsAlwaysRequired);

        Assert.Equal(
            [
                new RuntimeConfigurationProblem.MissingValue(EFormidlingSender),
                new RuntimeConfigurationProblem.MissingValue(EFormidlingBaseUrl),
            ],
            problems.OrderBy(problem => problem.ToString(), StringComparer.Ordinal)
        );
    }

    [Theory]
    [InlineData(RuntimeRequirements.LocalEnvironment, "studioctl app run")]
    [InlineData("tt02", "from the runtime cluster")]
    public void The_Text_Names_Who_Supplies_The_Runtime_Configuration(string environment, string supplier)
    {
        var requirements = new RuntimeRequirements(None, environment);

        string text = requirements.Describe([new RuntimeConfigurationProblem.MissingValue(HostName)]);

        Assert.Contains(supplier, text, StringComparison.Ordinal);
        Assert.Contains($"{HostName} has no value", text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("eFormidling", "<altinn:disabled env=\"development\">true</altinn:disabled>")]
    [InlineData("brokerFileTransfer", "Remove the BrokerFileTransfer component")]
    public void The_Text_For_A_Feature_A_Local_Run_Lacks_Says_How_To_Turn_It_Off(string feature, string remedy)
    {
        var requirements = new RuntimeRequirements(None, RuntimeRequirements.LocalEnvironment);

        string text = requirements.Describe([
            new RuntimeConfigurationProblem.FeatureUnavailable(feature, RuntimeRequirements.LocalEnvironment),
        ]);

        Assert.Contains($"The app uses {feature}, which a local run does not have.", text, StringComparison.Ordinal);
        Assert.Contains(remedy, text, StringComparison.Ordinal);
        Assert.DoesNotContain("studioctl", text, StringComparison.Ordinal);
    }

    [Fact]
    public void The_Text_For_A_Feature_A_Deployed_Environment_Lacks_Names_The_Environment()
    {
        var requirements = new RuntimeRequirements(None, "at22");

        string text = requirements.Describe([
            new RuntimeConfigurationProblem.FeatureUnavailable("eFormidling", "at22"),
        ]);

        Assert.Contains("The app uses eFormidling, which at22 does not supply.", text, StringComparison.Ordinal);
        Assert.Contains("from the runtime cluster", text, StringComparison.Ordinal);
        Assert.DoesNotContain("altinn:disabled", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_App_Starts_When_The_Runtime_Configuration_Has_Every_Value()
    {
        var (check, _) = CreateCheck();

        await check.StartAsync(CancellationToken.None);
    }

    [Fact]
    public async Task Values_From_Other_Sources_Do_Not_Count()
    {
        WriteCommon(TestRuntimeConfiguration.Values.Where(value => value.Key != HostName));
        var (check, _) = CreateCheck(otherValues: [new(HostName, "local.altinn.cloud")]);

        var exception = await Assert.ThrowsAsync<ApplicationConfigException>(() =>
            check.StartAsync(CancellationToken.None)
        );

        Assert.Contains($"{HostName} has no value", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_App_That_Registers_With_Events_Needs_The_Events_Endpoint()
    {
        WriteCommon(TestRuntimeConfiguration.Values.Where(value => value.Key != EventsEndpoint));
        var (check, _) = CreateCheck(appSettings: new AppSettings { RegisterEventsWithEventsComponent = true });

        var exception = await Assert.ThrowsAsync<ApplicationConfigException>(() =>
            check.StartAsync(CancellationToken.None)
        );

        Assert.Contains($"{EventsEndpoint} has no value", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_App_With_A_Broker_File_Transfer_Component_Does_Not_Start_Locally()
    {
        var (check, _) = CreateCheck(
            environment: RuntimeRequirements.LocalEnvironment,
            layout: """{ "data": { "layout": [ { "id": "upload", "type": "BrokerFileTransfer" } ] } }"""
        );

        var exception = await Assert.ThrowsAsync<ApplicationConfigException>(() =>
            check.StartAsync(CancellationToken.None)
        );

        Assert.Contains("uses brokerFileTransfer, which a local run does not have", exception.Message);
    }

    private const string LayoutWithCommentsAndTrailingCommas = """
        {
          // The app's own note
          "data": {
            "layout": [
              { "id": "name", "type": "Input", },
              /* the component the check looks for */
              { "id": "upload", "type": "COMPONENT", },
            ],
          },
        }
        """;

    [Fact]
    public async Task A_Layout_With_Comments_And_Trailing_Commas_Starts()
    {
        var (check, _) = CreateCheck(
            environment: RuntimeRequirements.LocalEnvironment,
            layout: LayoutWithCommentsAndTrailingCommas.Replace("COMPONENT", "Paragraph", StringComparison.Ordinal)
        );

        await check.StartAsync(CancellationToken.None);
    }

    [Fact]
    public async Task A_Component_In_A_Layout_With_Comments_And_Trailing_Commas_Is_Found()
    {
        var (check, _) = CreateCheck(
            environment: RuntimeRequirements.LocalEnvironment,
            layout: LayoutWithCommentsAndTrailingCommas.Replace(
                "COMPONENT",
                "BrokerFileTransfer",
                StringComparison.Ordinal
            )
        );

        var exception = await Assert.ThrowsAsync<ApplicationConfigException>(() =>
            check.StartAsync(CancellationToken.None)
        );

        Assert.Contains("uses brokerFileTransfer, which a local run does not have", exception.Message);
    }

    [Theory]
    [InlineData(null, true, true)]
    [InlineData("true", true, false)]
    [InlineData(null, false, false)]
    public async Task An_EFormidling_Task_Does_Not_Start_Locally_Unless_It_Is_Turned_Off_Or_Sent_By_The_Apps_Own_Service(
        string? disabled,
        bool librariesService,
        bool refused
    )
    {
        var eFormidling = new ServiceTask
        {
            Id = "eFormidling",
            ExtensionElements = new ExtensionElements
            {
                TaskExtension = new AltinnTaskExtension
                {
                    TaskType = AltinnTaskTypes.EFormidling,
                    EFormidlingConfiguration = new AltinnEFormidlingConfiguration
                    {
                        Disabled = disabled is null ? [] : [new AltinnEnvironmentConfig { Value = disabled }],
                        Process = [new AltinnEnvironmentConfig { Value = "process" }],
                        Standard = [new AltinnEnvironmentConfig { Value = "standard" }],
                        TypeVersion = [new AltinnEnvironmentConfig { Value = "1.0" }],
                        Type = [new AltinnEnvironmentConfig { Value = "type" }],
                        SecurityLevel = [new AltinnEnvironmentConfig { Value = "3" }],
                    },
                },
            },
        };
        var (check, _) = CreateCheck(
            environment: RuntimeRequirements.LocalEnvironment,
            tasks: [eFormidling],
            eFormidlingService: librariesService ? LibrariesEFormidlingService() : Mock.Of<IEFormidlingService>()
        );

        Exception? exception = await Record.ExceptionAsync(() => check.StartAsync(CancellationToken.None));

        Assert.Equal(refused, exception is ApplicationConfigException);
    }

    [Fact]
    public async Task A_Change_That_Leaves_Out_A_Required_Value_Is_Not_Applied()
    {
        var (check, configuration) = CreateCheck();
        await check.StartAsync(CancellationToken.None);
        var provider = RuntimeConfigurationOf(configuration);

        Assert.False(
            provider.Accept!(TestRuntimeConfiguration.Values.Where(value => value.Key != HostName).ToDictionary())
        );
        Assert.True(provider.Accept!(TestRuntimeConfiguration.Values.ToDictionary()));
    }

    [Fact]
    public async Task The_Provider_Keeps_The_Last_Values_When_A_Change_Is_Refused()
    {
        string file = Path.Join(new RuntimeDirectory(_runtimeDirectory).RuntimeConfiguration, "20-environment.json");
        WriteEnvironment(file, "before", KubernetesProjectedVolume.InitialVersionLastWriteTimeUtc);
        var (_, configuration) = CreateCheck();
        var provider = RuntimeConfigurationOf(configuration);
        var offered = new TaskCompletionSource<IReadOnlyDictionary<string, string?>>(
            TaskCreationOptions.RunContinuationsAsynchronously
        );
        provider.Accept = data =>
        {
            offered.TrySetResult(data);
            return false;
        };

        WriteEnvironment(file, "after", KubernetesProjectedVolume.UpdatedVersionLastWriteTimeUtc);
        IReadOnlyDictionary<string, string?> data = await offered.Task.WaitAsync(TimeSpan.FromSeconds(30));

        Assert.Equal("after", data["Layer:A"]);
        Assert.Equal("before", configuration["Layer:A"]);
    }

    public void Dispose()
    {
        Directory.Delete(_runtimeDirectory, recursive: true);
    }

    private static DefaultEFormidlingService LibrariesEFormidlingService()
    {
        var services = new Mock<IServiceProvider>();
        services
            .Setup(provider => provider.GetService(typeof(AppImplementationFactory)))
            .Returns(new AppImplementationFactory(services.Object));
        return new DefaultEFormidlingService(
            NullLogger<DefaultEFormidlingService>.Instance,
            new FakeAppFiles(),
            services.Object
        );
    }

    private static bool IsAlwaysRequired(string key) =>
        RuntimeContract.Keys.Any(runtimeKey =>
            runtimeKey.Name == key && runtimeKey.Required is RuntimeKeyRequirement.AlwaysRequired
        );

    private static RuntimeFilesConfigurationProvider RuntimeConfigurationOf(IConfigurationRoot configuration) =>
        configuration
            .Providers.OfType<RuntimeFilesConfigurationProvider>()
            .Single(provider => provider.Source.Layer == RuntimeLayer.RuntimeConfiguration);

    private static void WriteEnvironment(string file, string value, DateTime lastWriteTimeUtc)
    {
        // Each write gets a time of its own, since the polling watcher sees a change by the time.
        File.WriteAllText(file, TestRuntimeConfiguration.Json([new("Layer:A", value)]));
        File.SetLastWriteTimeUtc(file, lastWriteTimeUtc);
    }

    private void WriteCommon(IEnumerable<KeyValuePair<string, string?>> values) =>
        File.WriteAllText(
            Path.Join(
                new RuntimeDirectory(_runtimeDirectory).RuntimeConfiguration,
                RuntimeDirectoryTestEnvironment.CommonRuntimeConfigurationFile
            ),
            TestRuntimeConfiguration.Json(values)
        );

    private (RuntimeConfigurationCheck Check, IConfigurationRoot Configuration) CreateCheck(
        string environment = "tt02",
        IEnumerable<KeyValuePair<string, string?>>? otherValues = null,
        AppSettings? appSettings = null,
        string? layout = null,
        List<ProcessTask>? tasks = null,
        IEFormidlingService? eFormidlingService = null
    )
    {
        IConfigurationRoot configuration = new ConfigurationBuilder()
            .AddInMemoryCollection([new(RuntimeRequirements.EnvironmentVariable, environment), .. otherValues ?? []])
            .Add(
                new RuntimeFilesConfigurationSource(
                    new RuntimeDirectory(_runtimeDirectory).RuntimeConfiguration,
                    RuntimeLayer.RuntimeConfiguration
                )
            )
            .Build();

        var processReader = new Mock<IProcessReader>();
        processReader.Setup(reader => reader.GetProcessTasks()).Returns(tasks ?? []);
        var services = new ServiceCollection().AddSingleton(processReader.Object);
        if (eFormidlingService is not null)
        {
            services.AddSingleton(eFormidlingService);
        }
        var hostEnvironment = new Mock<IHostEnvironment>();
        hostEnvironment.Setup(host => host.EnvironmentName).Returns(Environments.Development);

        UiFiles ui = layout is null
            ? UiFiles.Empty
            : new UiFiles(
                folders: ImmutableSortedDictionary.CreateRange(
                    StringComparer.Ordinal,
                    [
                        KeyValuePair.Create(
                            "form",
                            new UiFolderFiles(
                                layouts: ImmutableSortedDictionary.CreateRange(
                                    StringComparer.Ordinal,
                                    [
                                        KeyValuePair.Create(
                                            "page",
                                            new ReadOnlyMemory<byte>(Encoding.UTF8.GetBytes(layout))
                                        ),
                                    ]
                                )
                            )
                        ),
                    ]
                )
            );

        var check = new RuntimeConfigurationCheck(
            configuration,
            services.BuildServiceProvider(),
            new AppFilesAccessor(new AppFiles(applicationMetadata: """{ "id": "ttd/app" }"""u8.ToArray(), ui: ui)),
            Options.Create(appSettings ?? new AppSettings()),
            hostEnvironment.Object,
            NullLogger<RuntimeConfigurationCheck>.Instance
        );
        return (check, configuration);
    }
}
