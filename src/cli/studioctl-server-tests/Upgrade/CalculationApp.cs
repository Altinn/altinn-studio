using Altinn.Studio.Cli.Upgrade;
using Altinn.Studio.Cli.Upgrade.V8ToV9;
using Altinn.Studio.Common.AppTesting;
using Altinn.Studio.Common.Domain;
using Altinn.Studio.Common.Domain.App;

namespace Studioctl.Tests.Upgrade;

internal static class CalculationApp
{
    public const string Rules = "App/ui/form/RuleConfiguration.json";
    public const string Handler = "App/ui/form/RuleHandler.js";
    public const string CalcFile = "App/models/model.calculation.json";
    public const string SchemaFile = "App/models/model.schema.json";
    public const string ProcessorFile = "App/logic/ConvertedLegacyRules/FormDataProcessor.cs";
    public const string SimpleProgram = """
        using Altinn.App.Core.Features;
        using Microsoft.Extensions.DependencyInjection;

        public static class Program
        {
            public static void RegisterCustomAppServices(IServiceCollection services)
            {
                services.AddControllers();
            }
        }
        """;

    private const string AppCoreStub = """
        using System;
        using System.Collections.Generic;
        using System.Threading.Tasks;

        namespace Altinn.Platform.Storage.Interface.Models
        {
            public class Instance { }
        }

        namespace Altinn.App.Core.Models
        {
            public enum ChangeType { Updated, Created, Deleted }
            public interface IInstanceDataMutator { }
            public record FormDataChange(ChangeType Type, object CurrentFormData);
            public record DataElementChanges(IEnumerable<FormDataChange> FormDataChanges);
        }

        namespace Altinn.App.Core.Features
        {
            public interface IDataProcessor
            {
                Task ProcessDataRead(Altinn.Platform.Storage.Interface.Models.Instance instance, Guid? dataId, object data, string? language);
                Task ProcessDataWrite(Altinn.Platform.Storage.Interface.Models.Instance instance, Guid? dataId, object data, object? previousData, string? language);
            }

            public interface IDataWriteProcessor
            {
                Task ProcessDataWrite(Altinn.App.Core.Models.IInstanceDataMutator mutator, string taskId, Altinn.App.Core.Models.DataElementChanges changes, string? language);
            }
        }
        """;

    private static readonly Lazy<CSharpProject> _appProject = new(() =>
        TestProject.Referencing(("Altinn.App.Core", AppCoreStub))
    );

    public static AppSnapshot Snapshot(TestApp app, bool compiled = false) =>
        UpgradeRun.Snapshot(app).WithAnalysis(V8Code.Analysis, compiled ? _appProject.Value : null);

    public static TestApp Form(string model) =>
        TestApp
            .Empty()
            .WithFile(AppPaths.LayoutSets, """{"sets":[{"id":"form","dataType":"model","tasks":["Task_1"]}]}""")
            .WithFile(AppPaths.Metadata, """{"dataTypes":[{"id":"model","appLogic":{"classRef":"TestModels.Root"}}]}""")
            .WithFile("App/models/Root.cs", model);

    public static string Connections(string json) => "{\"data\":{\"ruleConnection\":" + json + "}}";

    public static ValueList<V9Calculation> ReadCalculations(UpgradeRun run, string path = CalcFile)
    {
        Assert.True(
            FormsCalculationsDocument.TryParse(TextContent.From(run.Text(path)).Encode(), out var document, out _)
        );
        var parser = new V9CalculationsParser(document);
        Assert.True(parser.TryParseList(out _));
        var result = new List<V9Calculation>();
        foreach (var entry in document.Calculations)
        {
            Assert.True(parser.TryParse(entry, out var calc, out _));
            result.Add(calc);
        }
        return [.. result];
    }

    public static void CompilesInUpgradedApp(UpgradeRun run, params string[] paths) =>
        UpgradedApp.AssertCompiles(run, _appProject.Value.WithoutCode, paths, CSharpDocument.WithoutProject);
}
