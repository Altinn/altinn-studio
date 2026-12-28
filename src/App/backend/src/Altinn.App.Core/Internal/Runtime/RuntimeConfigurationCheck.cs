using System.Text.Json;
using Altinn.App.Core.Configuration;
using Altinn.App.Core.Constants;
using Altinn.App.Core.EFormidling.Implementation;
using Altinn.App.Core.EFormidling.Interface;
using Altinn.App.Core.Internal.App;
using Altinn.App.Core.Internal.Process;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Altinn.App.Core.Internal.Runtime;

/// <summary>Something the runtime configuration lacks, which stops the app.</summary>
internal abstract record RuntimeConfigurationProblem
{
    private RuntimeConfigurationProblem() { }

    /// <summary>A required key has no value in the runtime configuration.</summary>
    /// <param name="Key">The key.</param>
    internal sealed record MissingValue(string Key) : RuntimeConfigurationProblem;

    /// <summary>The app turns on a feature that the environment does not supply.</summary>
    /// <param name="Feature">The feature's name in the contract.</param>
    /// <param name="Environment">The environment.</param>
    internal sealed record FeatureUnavailable(string Feature, string Environment) : RuntimeConfigurationProblem;
}

/// <summary>
/// The rule of runtime version 9's contract: which keys of runtime configuration the app requires, given the features
/// it turns on and the environment it runs in.
/// </summary>
/// <param name="Features">The features the app turns on.</param>
/// <param name="Environment">The environment, as <c>ALTINN_ENVIRONMENT</c> names it, such as <c>tt02</c> or <c>local</c>.</param>
internal sealed record RuntimeRequirements(IReadOnlySet<RuntimeFeature> Features, string Environment)
{
    /// <summary>What <paramref name="hasValue"/> says the runtime configuration lacks.</summary>
    /// <param name="hasValue">Whether the runtime configuration has a value for a key.</param>
    internal IReadOnlyList<RuntimeConfigurationProblem> Check(Func<string, bool> hasValue)
    {
        var problems = new List<RuntimeConfigurationProblem>();
        foreach (RuntimeFeatureSupply supply in RuntimeContract.Features)
        {
            if (
                Features.Contains(supply.Feature)
                && supply.OnlyIn.Length > 0
                && !supply.OnlyIn.Contains(Environment, StringComparer.Ordinal)
            )
            {
                problems.Add(new RuntimeConfigurationProblem.FeatureUnavailable(supply.Name, Environment));
            }
        }

        foreach (RuntimeKey key in RuntimeContract.Keys)
        {
            bool required = key.Required switch
            {
                RuntimeKeyRequirement.AlwaysRequired => true,
                RuntimeKeyRequirement.RequiredForFeature feature => Features.Contains(feature.Feature)
                    && IsSupplied(feature.Feature),
                _ => false,
            };
            if (required && !key.UnavailableIn.Contains(Environment, StringComparer.Ordinal) && !hasValue(key.Name))
            {
                problems.Add(new RuntimeConfigurationProblem.MissingValue(key.Name));
            }
        }

        return problems;
    }

    private bool IsSupplied(RuntimeFeature feature) =>
        RuntimeContract.Features.Single(supply => supply.Feature == feature) is { OnlyIn: var onlyIn }
        && (onlyIn.Length == 0 || onlyIn.Contains(Environment, StringComparer.Ordinal));

    /// <summary>
    /// The text for <paramref name="problems"/>, which names who supplies what is missing. A local run that lacks a
    /// feature is told how the app turns it off, since studioctl can't supply it.
    /// </summary>
    internal string Describe(IReadOnlyList<RuntimeConfigurationProblem> problems)
    {
        bool local = Environment == LocalEnvironment;
        string supplier;
        if (!local)
        {
            supplier = " The runtime gives a deployed app its runtime configuration, from the runtime cluster.";
        }
        else if (problems.Any(problem => problem is RuntimeConfigurationProblem.MissingValue))
        {
            supplier =
                " studioctl gives a local run its runtime configuration: start the app with 'studioctl app run', or "
                + "update studioctl.";
        }
        else
        {
            supplier = "";
        }
        IEnumerable<string> lines = problems.Select(problem =>
            problem switch
            {
                RuntimeConfigurationProblem.MissingValue missing => $"- {missing.Key} has no value.",
                RuntimeConfigurationProblem.FeatureUnavailable unavailable when local =>
                    $"- The app uses {unavailable.Feature}, which a local run does not have. "
                        + TurnOffLocally(unavailable.Feature),
                RuntimeConfigurationProblem.FeatureUnavailable unavailable =>
                    $"- The app uses {unavailable.Feature}, which {Environment} does not supply.",
                _ => throw new InvalidOperationException($"Unknown problem {problem}"),
            }
        );
        return "The runtime configuration lacks what the app needs."
            + supplier
            + System.Environment.NewLine
            + string.Join(System.Environment.NewLine, lines);
    }

    private static string TurnOffLocally(string feature) =>
        RuntimeContract.Features.Single(supply => supply.Name == feature).Feature switch
        {
            RuntimeFeature.EFormidling =>
                "Turn its service task off for Development: add <altinn:disabled env=\"development\">true</altinn:disabled> "
                    + "to the task's <altinn:eFormidlingConfig> in process.bpmn.",
            RuntimeFeature.BrokerFileTransfer => "Remove the BrokerFileTransfer component from the app's layouts.",
            _ => $"Turn {feature} off for Development.",
        };

    /// <summary>The environment of a local run.</summary>
    internal const string LocalEnvironment = "local";

    /// <summary>The startup value that names the environment.</summary>
    internal const string EnvironmentVariable = "ALTINN_ENVIRONMENT";
}

/// <summary>
/// Checks at startup that the runtime configuration has every value the app requires, and keeps a change to the
/// runtime configuration that would leave one out from applying.
/// </summary>
internal sealed class RuntimeConfigurationCheck(
    IConfiguration configuration,
    IServiceProvider services,
    AppFilesAccessor appFiles,
    IOptions<AppSettings> appSettings,
    IHostEnvironment hostEnvironment,
    ILogger<RuntimeConfigurationCheck> logger
) : IHostedService
{
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        RuntimeFilesConfigurationProvider? runtimeConfiguration = (configuration as IConfigurationRoot)
            ?.Providers.OfType<RuntimeFilesConfigurationProvider>()
            .SingleOrDefault(provider => provider.Source.Layer == RuntimeLayer.RuntimeConfiguration);
        if (runtimeConfiguration is null)
        {
            return;
        }

        var features = new HashSet<RuntimeFeature>();
        foreach (RuntimeFeature feature in Enum.GetValues<RuntimeFeature>())
        {
            if (await IsOn(feature))
            {
                features.Add(feature);
            }
        }

        var requirements = new RuntimeRequirements(
            features,
            configuration[RuntimeRequirements.EnvironmentVariable] ?? RuntimeRequirements.LocalEnvironment
        );
        IReadOnlyList<RuntimeConfigurationProblem> problems = requirements.Check(key =>
            HasValue(runtimeConfiguration, key)
        );
        if (problems.Count > 0)
        {
            throw new ApplicationConfigException(requirements.Describe(problems));
        }

        runtimeConfiguration.Accept = data =>
        {
            IReadOnlyList<RuntimeConfigurationProblem> changed = requirements.Check(key =>
                data.TryGetValue(key, out string? value) && !string.IsNullOrWhiteSpace(value)
            );
            if (changed.Count == 0)
            {
                return true;
            }

            logger.LogError(
                "A change to the runtime configuration is not applied, and the app keeps the values it read before: "
                    + "{altinn.failure.reason}",
                requirements.Describe(changed)
            );
            return false;
        };
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    private static bool HasValue(RuntimeFilesConfigurationProvider provider, string key) =>
        provider.TryGet(key, out string? value) && !string.IsNullOrWhiteSpace(value);

    /// <summary>Whether the app turns <paramref name="feature"/> on, from the app's own files and settings.</summary>
    private async ValueTask<bool> IsOn(RuntimeFeature feature) =>
        feature switch
        {
            RuntimeFeature.EFormidling => await UsesEFormidling(),
            RuntimeFeature.Events => appSettings.Value.RegisterEventsWithEventsComponent,
            RuntimeFeature.BrokerFileTransfer => UsesBrokerFileTransfer(),
            _ => throw new InvalidOperationException($"The libraries can't tell whether the app uses {feature}."),
        };

    /// <summary>
    /// An eFormidling service task that is not turned off for this environment, sent with the libraries' own
    /// eFormidling service. An app that replaces the service, such as with a fake for testing, talks to no
    /// integrasjonspunkt and needs none of its configuration.
    /// </summary>
    /// <remarks>
    /// The service is created only for an app with such a task, and in a scope of its own, since an app can register
    /// its own service as scoped.
    /// </remarks>
    private async ValueTask<bool> UsesEFormidling()
    {
        HostingEnvironment environment = AltinnEnvironments.GetHostingEnvironment(hostEnvironment);
        // The process reader reads the process when it is created, so it is created only when the check runs.
        bool hasTask = services
            .GetRequiredService<IProcessReader>()
            .GetProcessTasks()
            .Select(task => task.ExtensionElements?.TaskExtension)
            .Any(extension =>
                extension?.TaskType == AltinnTaskTypes.EFormidling
                && extension.EFormidlingConfiguration is { } eFormidling
                && !eFormidling.Validate(environment).Disabled
            );
        if (!hasTask)
        {
            return false;
        }

        await using AsyncServiceScope scope = services.CreateAsyncScope();
        return scope.ServiceProvider.GetService<IEFormidlingService>() is DefaultEFormidlingService;
    }

    /// <summary>A layout with a <c>BrokerFileTransfer</c> component.</summary>
    private bool UsesBrokerFileTransfer()
    {
        UiFiles ui = appFiles.Current.Ui;
        foreach (string folderId in ui.GetFolderIds())
        {
            UiFolderFiles? folder = ui.GetFolder(folderId);
            if (folder is null)
            {
                continue;
            }

            foreach (string page in folder.GetLayoutPages())
            {
                if (folder.GetLayout(page) is { } layout && HasComponent(layout, "BrokerFileTransfer"))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static bool HasComponent(ReadOnlyMemory<byte> layout, string type)
    {
        using JsonDocument document = JsonDocument.Parse(layout, AppFileJson.DocumentOptions);
        return document.RootElement.TryGetProperty("data", out JsonElement data)
            && data.TryGetProperty("layout", out JsonElement components)
            && components.ValueKind == JsonValueKind.Array
            && components
                .EnumerateArray()
                .Any(component =>
                    component.ValueKind == JsonValueKind.Object
                    && component.TryGetProperty("type", out JsonElement componentType)
                    && componentType.ValueKind == JsonValueKind.String
                    && string.Equals(componentType.GetString(), type, StringComparison.Ordinal)
                );
    }
}
