using System.Reflection;
using Altinn.Studio.Cli.UpgradeV2;
using Altinn.Studio.Cli.UpgradeV2.V8ToV9;
using Altinn.Studio.Common.AppTesting;

namespace Studioctl.Tests.UpgradeV2;

/// <summary>
/// The registry of known scenarios and its step in the upgrade. Each scenario is tested on its own.
/// </summary>
public sealed class KnownScenariosTests
{
    private const string Id = "csharp.knownScenarios";

    [Fact]
    public void TheRegistryHoldsEveryScenario_OnceEach()
    {
        Type?[] types;
        try
        {
            types = typeof(IKnownScenario).Assembly.GetTypes();
        }
        catch (ReflectionTypeLoadException ex)
        {
            types = ex.Types;
        }

        var scenarios = types
            .OfType<Type>()
            .Where(static type =>
                type is { IsClass: true, IsAbstract: false } && type.IsAssignableTo(typeof(IKnownScenario))
            )
            .Select(static type => type.FullName)
            .Order(StringComparer.Ordinal);
        var registered = KnownScenarios
            .All.Select(static scenario => scenario.GetType().FullName)
            .Order(StringComparer.Ordinal);
        Assert.NotEmpty(scenarios);
        Assert.Equal(scenarios, registered);
    }

    [Fact]
    public async Task WithoutTheV8Compilation_SkipsKnownScenarios()
    {
        var app = TestApp
            .Empty()
            .WithFile(
                "App/App.csproj",
                """
                <Project Sdk="Microsoft.NET.Sdk.Web">
                  <ItemGroup>
                    <PackageReference Include="Altinn.App.Api" Version="8.12.7" />
                    <PackageReference Include="Altinn.App.Core" Version="8.12.7" />
                  </ItemGroup>
                </Project>
                """
            );
        var snapshot = UpgradeRun.Snapshot(app).Given(V8Project.Value, null);

        var run = await UpgradeRun.Of(snapshot, new KnownScenarios());

        var step = run.Step(Id);
        Assert.Equal(StepStatus.Completed, step.Status);
        var skipped = Assert.Single(step.Findings);
        Assert.Equal("csharp.rewrite.scenariosNotChecked", skipped.Code);
        Assert.Equal(FindingKind.Unchanged, skipped.Kind);
        Assert.Equal("Not checked without the app's v8 compilation", skipped.Message);
    }

    [Fact]
    public async Task WithTheV8CompilationAndNoMatches_CompletesCleanly()
    {
        var app = TestApp.Empty().WithFile("App/logic/Empty.cs", "namespace Altinn.App { public class Empty { } }");
        var snapshot = UpgradeRun.Snapshot(app).Given(V8Project.Value, TestProject.Referencing());

        var run = await UpgradeRun.Of(snapshot, new KnownScenarios());

        var step = run.Step(Id);
        Assert.Equal(StepStatus.Completed, step.Status);
        Assert.Empty(step.Findings);
        Assert.Empty(step.ChangedFiles);
    }

    [Fact]
    public async Task BothScenariosRewriteTheSameFileInOrder_AndRemovedApisReportsNeither()
    {
        const string stub = """
            #nullable enable
            using System;
            using System.Collections.Generic;
            using System.Security.Claims;
            using System.Threading;
            using System.Threading.Tasks;

            namespace Altinn.Platform.Storage.Interface.Models
            {
                public class Instance
                {
                    public InstanceOwner InstanceOwner { get; set; } = new();
                }

                public class InstanceOwner
                {
                    public string PartyId { get; set; } = "1";
                }

                public class DataElement { }
            }

            namespace Altinn.App.Core.Models
            {
                public class InstanceIdentifier
                {
                    public InstanceIdentifier(Altinn.Platform.Storage.Interface.Models.Instance instance) { }
                    public Guid InstanceGuid { get; }
                }
            }

            namespace Altinn.App.Core.Features
            {
                using Altinn.Platform.Storage.Interface.Models;

                public sealed class StorageAuthenticationMethod { }

                public interface IDataProcessor
                {
                    Task ProcessDataRead(Instance instance, Guid? dataId, object data, string? language);
                    Task ProcessDataWrite(Instance instance, Guid? dataId, object data, object? previousData, string? language);
                }

                public interface IInstantiationProcessor
                {
                    Task DataCreation(Instance instance, object data, Dictionary<string, string> prefill);
                }
            }

            namespace Altinn.App.Core.Internal.Data
            {
                using Altinn.App.Core.Features;
                using Altinn.App.Core.Models;
                using Altinn.Platform.Storage.Interface.Models;

                public interface IDataClient
                {
                    Task<DataElement> UpdateFormData(Instance instance, object dataToSerialize, DataElement dataElement);
                    Task<DataElement> Update(Instance instance, DataElement dataElement);
                    Task<DataElement> LockDataElement(InstanceIdentifier instanceIdentifier, Guid dataGuid);
                    Task<DataElement> UnlockDataElement(InstanceIdentifier instanceIdentifier, Guid dataGuid);
                }
            }

            namespace Altinn.App.Core.Extensions
            {
                public static class ClaimsPrincipalExtensions
                {
                    public static int? GetUserIdAsInt(this ClaimsPrincipal user) => null;
                }
            }
            """;

        const string path = "App/logic/CombinedProcessor.cs";
        const string code = """
            using System;
            using System.Collections.Generic;
            using System.Threading.Tasks;
            using Altinn.App.Core.Extensions;
            using Altinn.App.Core.Features;
            using Altinn.App.Core.Internal.Data;
            using Altinn.App.Core.Models;
            using Altinn.Platform.Storage.Interface.Models;
            using Microsoft.AspNetCore.Http;

            namespace Altinn.App.logic
            {
                public class CombinedProcessor : IDataProcessor, IInstantiationProcessor
                {
                    private readonly IDataClient _dataClient;
                    private readonly IHttpContextAccessor _httpContextAccessor;

                    public CombinedProcessor(IDataClient dataClient, IHttpContextAccessor httpContextAccessor)
                    {
                        _dataClient = dataClient;
                        _httpContextAccessor = httpContextAccessor;
                    }

                    public async Task ProcessDataRead(Instance instance, Guid? dataId, object data, string language)
                    {
                        var id = new InstanceIdentifier(instance);
                        DataElement element = await _dataClient.UnlockDataElement(id, (Guid)dataId);
                        await _dataClient.Update(instance, element);
                        await _dataClient.UpdateFormData(instance, data, element);
                        element = await _dataClient.LockDataElement(id, (Guid)dataId);
                        await _dataClient.Update(instance, element);
                    }

                    public Task ProcessDataWrite(Instance instance, Guid? dataId, object data, object previousData, string language) =>
                        Task.CompletedTask;

                    public Task DataCreation(Instance instance, object data, Dictionary<string, string> prefill)
                    {
                        int? userId = _httpContextAccessor.HttpContext?.User.GetUserIdAsInt();
                        return Task.CompletedTask;
                    }
                }
            }
            """;

        var project = TestProject.Referencing(("Altinn.App.Core", stub));
        var app = TestApp.Empty().WithFile(path, code);
        var snapshot = UpgradeRun.Snapshot(app).Given(V8Project.Value, project);

        var run = await UpgradeRun.Of(snapshot, new KnownScenarios(), new RemovedApis());

        var findings = run.Step(Id).Findings;
        Assert.Equal(2, findings.Count);
        Assert.Equal("csharp.rewrite.removeReadSideEffects", findings[0].Code);
        Assert.Equal("csharp.rewrite.readUserIdFromAuthenticationContext", findings[1].Code);
        Assert.DoesNotContain("UnlockDataElement", run.Text(path));
        Assert.Contains("_authenticationContext.Current switch", run.Text(path));
        Assert.Empty(run.Step("csharp.removedApis").Findings);
    }
}
