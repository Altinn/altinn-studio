using Altinn.App.Api.Tests.Data;
using Altinn.App.Core.EFormidling.Extensions;
using Altinn.App.Core.EFormidling.Interface;
using Altinn.App.Core.EFormidling.Models;
using Altinn.App.Core.Features;
using Altinn.App.Core.Internal.App;
using Altinn.App.Core.Internal.Process.Elements.AltinnExtensionProperties;
using Altinn.App.Core.Internal.Runtime;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Altinn.App.Api.Tests.EFormidling;

/// <summary>
/// Starts an app with an eFormidling task through the libraries' own registrations, the startup check and the process
/// validation, with runtime configuration that has no address for the integrasjonspunkt, as studioctl gives a local
/// run.
/// </summary>
public sealed class EFormidlingStartupTests : IDisposable
{
    private const string BaseUrlKey = "EFormidlingClientSettings:BaseUrl";

    private readonly string _appDirectory = Directory.CreateTempSubdirectory("altinn-app-eformidling-").FullName;
    private readonly string _runtimeDirectory = Directory.CreateTempSubdirectory("altinn-app-runtime-").FullName;

    [Theory]
    [InlineData(RuntimeRequirements.LocalEnvironment)]
    [InlineData("tt02")]
    public async Task An_App_Whose_EFormidling_Task_Is_Turned_Off_Starts_Without_The_Address(string environment)
    {
        await using WebApplication app = Build(
            environment,
            disabled: true,
            services => AddLibrariesEFormidling(services)
        );

        await app.StartAsync();
        await app.StopAsync();
    }

    [Theory]
    [InlineData(RuntimeRequirements.LocalEnvironment, "The app uses eFormidling, which a local run does not have.")]
    [InlineData("tt02", $"{BaseUrlKey} has no value.")]
    public async Task An_App_Whose_EFormidling_Task_Is_On_Is_Refused_Where_The_Runtime_Has_No_Address(
        string environment,
        string problem
    )
    {
        await using WebApplication app = Build(
            environment,
            disabled: false,
            services => AddLibrariesEFormidling(services)
        );

        var exception = await Assert.ThrowsAsync<ApplicationConfigException>(() => app.StartAsync());

        Assert.StartsWith("The runtime configuration lacks what the app needs.", exception.Message);
        Assert.Contains(problem, exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_App_With_Its_Own_Scoped_EFormidling_Service_Starts()
    {
        await using WebApplication app = Build(
            RuntimeRequirements.LocalEnvironment,
            disabled: false,
            services => services.AddScoped<IEFormidlingService, AppEFormidlingService>()
        );

        await app.StartAsync();
        await app.StopAsync();
    }

    public void Dispose()
    {
        Directory.Delete(_appDirectory, recursive: true);
        Directory.Delete(_runtimeDirectory, recursive: true);
    }

    private static void AddLibrariesEFormidling(IServiceCollection services) =>
        services.AddEFormidling().WithMetadata<AppEFormidlingMetadata>();

    private WebApplication Build(string environment, bool disabled, Action<IServiceCollection> registerAppServices)
    {
        CopyDirectory(TestData.GetApplicationDirectory("tdd", "contributer-restriction"), _appDirectory);
        File.WriteAllText(Path.Join(_appDirectory, "config", "process", "process.bpmn"), Process(disabled));

        // The common runtime configuration is written before the directory is created, which keeps it.
        Directory.CreateDirectory(new RuntimeDirectory(_runtimeDirectory).RuntimeConfiguration);
        File.WriteAllText(
            Path.Join(
                new RuntimeDirectory(_runtimeDirectory).RuntimeConfiguration,
                RuntimeDirectoryTestEnvironment.CommonRuntimeConfigurationFile
            ),
            TestRuntimeConfiguration.Json(TestRuntimeConfiguration.Values.Where(value => value.Key != BaseUrlKey))
        );
        RuntimeDirectoryTestEnvironment.WriteEnvironmentConfiguration(
            _runtimeDirectory,
            [new("GeneralSettings:HostName", "local.altinn.cloud")]
        );
        RuntimeDirectoryTestEnvironment.WriteAppCodes(_runtimeDirectory);

        // The host's environment and content root are set where the builder is created, since the host reads them
        // there. The test app's own appsettings.json is left out, so that nothing but the runtime directory configures it.
        File.Delete(Path.Join(_appDirectory, "appsettings.json"));
        WebApplicationBuilder builder = WebApplication.CreateBuilder(
            new WebApplicationOptions { EnvironmentName = Environments.Development, ContentRootPath = _appDirectory }
        );
        return AppBuilder.Build(
            builder,
            configData:
            [
                .. RuntimeDirectoryTestEnvironment
                    .VariablesFor(_runtimeDirectory)
                    .Where(variable => variable.Key != RuntimeRequirements.EnvironmentVariable),
                new(RuntimeRequirements.EnvironmentVariable, environment),
                new("urls", "http://127.0.0.1:0"),
                new("GeneralSettings:DisableLocaltestValidation", "true"),
            ],
            registerCustomAppServices: registerAppServices
        );
    }

    private static string Process(bool disabled) =>
        $"""
            <?xml version="1.0" encoding="utf-8"?>
            <bpmn:definitions id="Definitions" xmlns:altinn="http://altinn.no/process"
                              xmlns:bpmn="http://www.omg.org/spec/BPMN/20100524/MODEL"
                              targetNamespace="http://bpmn.io/schema/bpmn">
              <bpmn:process id="Process" isExecutable="false">
                <bpmn:startEvent id="Start"><bpmn:outgoing>Flow_1</bpmn:outgoing></bpmn:startEvent>
                <bpmn:task id="Task_1">
                  <bpmn:incoming>Flow_1</bpmn:incoming>
                  <bpmn:outgoing>Flow_2</bpmn:outgoing>
                  <bpmn:extensionElements>
                    <altinn:taskExtension><altinn:taskType>data</altinn:taskType></altinn:taskExtension>
                  </bpmn:extensionElements>
                </bpmn:task>
                <bpmn:serviceTask id="Task_2">
                  <bpmn:incoming>Flow_2</bpmn:incoming>
                  <bpmn:outgoing>Flow_3</bpmn:outgoing>
                  <bpmn:extensionElements>
                    <altinn:taskExtension>
                      <altinn:taskType>eFormidling</altinn:taskType>
                      <altinn:eFormidlingConfig>
                        {(disabled ? "<altinn:disabled env=\"Development\">true</altinn:disabled>" : "")}
                        <altinn:receiver>123456789</altinn:receiver>
                        <altinn:process>urn:no:difi:profile:arkivmelding:administrasjon:ver1.0</altinn:process>
                        <altinn:standard>urn:no:difi:arkivmelding:xsd::arkivmelding</altinn:standard>
                        <altinn:typeVersion>2.0</altinn:typeVersion>
                        <altinn:type>arkivmelding</altinn:type>
                        <altinn:securityLevel>3</altinn:securityLevel>
                        <altinn:dataTypes><altinn:dataType>default</altinn:dataType></altinn:dataTypes>
                      </altinn:eFormidlingConfig>
                    </altinn:taskExtension>
                  </bpmn:extensionElements>
                </bpmn:serviceTask>
                <bpmn:endEvent id="End"><bpmn:incoming>Flow_3</bpmn:incoming></bpmn:endEvent>
                <bpmn:sequenceFlow id="Flow_1" sourceRef="Start" targetRef="Task_1" />
                <bpmn:sequenceFlow id="Flow_2" sourceRef="Task_1" targetRef="Task_2" />
                <bpmn:sequenceFlow id="Flow_3" sourceRef="Task_2" targetRef="End" />
              </bpmn:process>
            </bpmn:definitions>
            """;

    private static void CopyDirectory(string source, string target)
    {
        foreach (string directory in Directory.EnumerateDirectories(source, "*", SearchOption.AllDirectories))
        {
            Directory.CreateDirectory(Path.Join(target, Path.GetRelativePath(source, directory)));
        }

        foreach (string file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
        {
            File.Copy(file, Path.Join(target, Path.GetRelativePath(source, file)), overwrite: true);
        }
    }

    private sealed class AppEFormidlingMetadata : IEFormidlingMetadata
    {
        public Task<(string MetadataFilename, Stream Metadata)> GenerateEFormidlingMetadata(
            IInstanceDataAccessor dataAccessor
        ) => throw new NotSupportedException();
    }

    private sealed class AppEFormidlingService : IEFormidlingService
    {
        public Task SendEFormidlingShipment(
            IInstanceDataAccessor dataAccessor,
            ValidAltinnEFormidlingConfiguration configuration,
            CancellationToken cancellationToken = default
        ) => throw new NotSupportedException();

        public Task<EFormidlingShipmentStatus> GetEFormidlingShipmentStatus(
            IInstanceDataAccessor dataAccessor,
            ValidAltinnEFormidlingConfiguration configuration,
            CancellationToken cancellationToken = default
        ) => throw new NotSupportedException();
    }
}
