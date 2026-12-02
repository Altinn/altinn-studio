using System.Collections.Frozen;
using System.Reflection;
using Altinn.App.Core.Constants;
using Altinn.App.Core.Features;
using Altinn.App.Core.Features.Process;
using Altinn.App.Core.Internal.App;
using Altinn.App.Core.Internal.Process.Elements;
using Altinn.App.Core.Internal.Process.ProcessTasks;
using Altinn.App.Core.Models;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Altinn.App.Core.Internal.Process;

/// <summary>
/// Validates the process definition and the task, gateway and process hook registrations at startup.
/// </summary>
/// <remarks>
/// Creates a dependency injection scope so task and gateway implementations can use scoped services.
/// Stops startup if configuration cannot be read. Each task hook registration is created on its own: one that
/// cannot be created at startup, for example because it needs request state, is skipped with a warning while the
/// others are still checked, and the hook step checks for duplicates when it runs. Process-ended hooks are counted
/// by registration, without creating them.
/// </remarks>
internal sealed class ProcessTaskConfigurationValidationService(
    IServiceScopeFactory scopeFactory,
    IServiceCollection registrations,
    ILogger<ProcessTaskConfigurationValidationService> logger
) : IHostedService
{
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        await using AsyncServiceScope scope = scopeFactory.CreateAsyncScope();
        IServiceProvider services = scope.ServiceProvider;

        IProcessReader processReader;
        List<ProcessTask> bpmnTasks;
        List<IProcessTask> processTasks;
        List<IServiceTask> serviceTasks;
        ApplicationMetadata appMetadata;
        HostingEnvironment environment;
        var factory = new AppImplementationFactory(services);
        try
        {
            processReader = services.GetRequiredService<IProcessReader>();
            bpmnTasks = processReader.GetProcessTasks();
            appMetadata = services.GetRequiredService<IAppMetadata>().ApplicationMetadata;
            environment = AltinnEnvironments.GetHostingEnvironment(services.GetRequiredService<IHostEnvironment>());
            serviceTasks = factory.GetServiceTasks().ToList();
            processTasks = factory.GetAll<IProcessTask>().ToList();
        }
        catch (Exception e) when (e is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            logger.LogError(e, "Could not load the process configuration or task registrations.");
            throw new ApplicationConfigException("Could not validate the process configuration: " + e.Message, e);
        }

        var findings = new List<string>();
        bool listRegisteredTypes = false;

        // Leave the reported app service tasks out of the lookups below, so the checks see the built-in task, which is
        // what runs once the app's task has its own type. A reported app process task can stay: the lookup takes the
        // built-in service task over it.
        HashSet<IServiceTask> reportedServiceTasks = AddBuiltInTypeFindings(serviceTasks, processTasks, findings);
        serviceTasks.RemoveAll(reportedServiceTasks.Contains);

        foreach (ProcessTask bpmnTask in bpmnTasks)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string? taskType = bpmnTask.ExtensionElements?.TaskExtension?.TaskType;
            if (string.IsNullOrWhiteSpace(taskType))
            {
                listRegisteredTypes = true;
                findings.Add(
                    $"Task '{bpmnTask.Id}' has no task type: its <altinn:taskType> is missing or blank. "
                        + "Set it to a built-in task type or to the Type of a registered "
                        + $"{nameof(IProcessTask)} or {nameof(IServiceTask)} implementation."
                );
                continue;
            }

            // Use the same lookup rules as task execution: prefer service tasks, then use the last exact
            // type match.
            IServiceTask? serviceTask = serviceTasks.ResolveByTaskType(taskType);
            IProcessTask? task = serviceTask ?? processTasks.ResolveByTaskType(taskType);
            if (task is null)
            {
                listRegisteredTypes = true;
                findings.Add(
                    $"Task '{bpmnTask.Id}' declares <altinn:taskType>{taskType}</altinn:taskType>, "
                        + (
                            taskType == AltinnTaskTypes.FiksArkiv
                                ? "a built-in task type this app has not enabled. Call services.AddFiksArkiv() "
                                    + "when configuring services, or correct the task type."
                                : "which no registered implementation answers to. Register one "
                                    + $"(services.AddTransient<{nameof(IServiceTask)}, MyTask>()) or correct the task type."
                        )
                );
                continue;
            }

            // The frontend chooses how to show a task from its element, so the element must match the type.
            // The task's own configuration is still validated, so one run reports every problem.
            bool isServiceTaskElement = bpmnTask is ServiceTask;
            if (serviceTask is not null && !isServiceTaskElement)
            {
                findings.Add(ElementMismatch(bpmnTask.Id, taskType, "a service task", "bpmn:task", "bpmn:serviceTask"));
            }
            else if (serviceTask is null && isServiceTaskElement)
            {
                findings.Add(
                    ElementMismatch(bpmnTask.Id, taskType, "not a service task", "bpmn:serviceTask", "bpmn:task")
                );
            }

            try
            {
                findings.AddRange(
                    task.ValidateConfiguration(
                            new ProcessTaskValidationContext
                            {
                                TaskId = bpmnTask.Id,
                                Environment = environment,
                                ApplicationMetadata = appMetadata,
                            }
                        )
                        .Select(finding => $"Task '{bpmnTask.Id}': {finding}")
                );
            }
            catch (Exception e) when (e is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
            {
                findings.Add($"Task '{bpmnTask.Id}': validating its configuration failed: {e.Message}");
            }

            // Lifecycle pipelines are composed on every transition, so one that cannot be composed would fail every
            // transition into or out of the task.
            foreach (LifecyclePhase phase in Enum.GetValues<LifecyclePhase>())
            {
                try
                {
                    _ = task.ResolvePipeline(phase);
                }
                catch (Exception e)
                    when (e is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
                {
                    findings.Add($"Task '{bpmnTask.Id}': composing its {phase.Name()} pipeline failed: {e.Message}");
                }
            }
        }

        HashSet<string>? gatewaysWithCode = null;
        try
        {
            // Same lookup as ExclusiveGatewayFactory, but request-dependent implementations may not exist yet.
            gatewaysWithCode = factory
                .GetAll<IProcessExclusiveGateway>()
                .Select(gateway => gateway.GatewayId)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
        }
        catch (Exception e) when (e is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning(
                e,
                "Could not resolve gateway implementations at startup. Validation that requires knowing which "
                    + "gateways have custom code is deferred until navigation. Expression gateways are still checked."
            );
        }
        findings.AddRange(ValidateExclusiveGateways(processReader, gatewaysWithCode));

        await AddMultipleTaskHooksFindings<IOnTaskStartingHandler>(
            services,
            bpmnTasks,
            findings,
            (hook, taskId) => hook.ShouldRunForTask(taskId)
        );
        await AddMultipleTaskHooksFindings<IOnTaskEndingHandler>(
            services,
            bpmnTasks,
            findings,
            (hook, taskId) => hook.ShouldRunForTask(taskId)
        );
        await AddMultipleTaskHooksFindings<IOnTaskAbandoningHandler>(
            services,
            bpmnTasks,
            findings,
            (hook, taskId) => hook.ShouldRunForTask(taskId)
        );

        List<ServiceDescriptor> processEndedHooks = HookRegistrations<IOnProcessEndedHandler>();
        if (processEndedHooks.Count > 1)
        {
            findings.Add(
                $"{processEndedHooks.Count} {nameof(IOnProcessEndedHandler)} implementations are registered "
                    + $"({string.Join(", ", processEndedHooks.Select(RegistrationName))}). Register only one."
            );
        }

        WarnAboutUnreferencedServiceTasks(bpmnTasks, serviceTasks);

        if (listRegisteredTypes)
        {
            string[] types = processTasks
                .Concat(serviceTasks)
                .Select(task => $"'{task.Type}'")
                .Distinct(StringComparer.Ordinal)
                .Order(StringComparer.Ordinal)
                .ToArray();
            findings.Add(
                types.Length == 0
                    ? "No task type implementations are registered at all."
                    : $"Registered task types: {string.Join(", ", types)}. A task type is matched exactly, including case."
            );
        }

        if (findings.Count > 0)
        {
            throw new ApplicationConfigException(
                "Process configuration is not valid:"
                    + Environment.NewLine
                    + string.Join(Environment.NewLine, findings.Select(finding => "  - " + finding))
            );
        }
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    /// <summary>
    /// Reports a condition on an exclusive gateway's default flow, and outgoing flows that have no condition and are
    /// not its default.
    /// </summary>
    /// <remarks>
    /// The gateway takes its default only when no other flow is valid, and never evaluates the default's own
    /// condition, so a condition there decides nothing even when it seems to work in a test.
    /// A flow without a condition is always valid. Such a flow fails the gateway whenever another flow's condition
    /// holds, and keeps it from ever taking its default. A gateway without conditions is left alone when it has a
    /// single flow and no default, or when the app's own <see cref="IProcessExclusiveGateway"/> chooses its flow. If
    /// implementations cannot be resolved at startup, their gateway IDs are unknown, so checks for gateways without
    /// expressions are deferred to navigation.
    /// </remarks>
    private static IEnumerable<string> ValidateExclusiveGateways(
        IProcessReader processReader,
        HashSet<string>? gatewaysWithCode
    )
    {
        foreach (ExclusiveGateway gateway in processReader.GetExclusiveGateways())
        {
            List<SequenceFlow> outgoingFlows = processReader.GetOutgoingSequenceFlows(gateway);
            // Same lookup as ProcessNavigator.
            SequenceFlow? defaultFlow = outgoingFlows.Find(flow => flow.Id == gateway.Default);
            if (defaultFlow?.ConditionExpression is not null)
            {
                yield return $"Exclusive gateway '{gateway.Id}' has a condition on its default, sequence flow "
                    + $"'{defaultFlow.Id}'. The gateway takes its default only when no other flow's condition holds, "
                    + "and never evaluates the default's own condition. Remove the condition from "
                    + $"'{defaultFlow.Id}', or remove default=\"{defaultFlow.Id}\" from the gateway so the condition "
                    + "is evaluated.";
            }

            if (
                !outgoingFlows.Exists(flow => flow.ConditionExpression is not null)
                && (
                    gatewaysWithCode is null
                    || gatewaysWithCode.Contains(gateway.Id)
                    || (gateway.Default is null && outgoingFlows.Count == 1)
                )
            )
            {
                continue;
            }

            string[] unconditioned = outgoingFlows
                .Where(flow => flow.Id != gateway.Default && flow.ConditionExpression is null)
                .Select(flow => flow.Id)
                .ToArray();
            if (unconditioned.Length == 0)
            {
                continue;
            }

            yield return $"Exclusive gateway '{gateway.Id}' has outgoing sequence flows without a condition that are "
                + $"not its default: {string.Join(", ", unconditioned.Select(id => $"'{id}'"))}. Only the default "
                + "flow may leave out the condition, and the gateway takes it only when no other flow's condition "
                + "holds. Give each of them a condition"
                + (
                    gateway.Default is null && unconditioned.Length == 1
                        ? $", or make it the default with default=\"{unconditioned[0]}\" on the gateway."
                        : "."
                );
        }
    }

    /// <summary>
    /// Returns the registrations the service provider returns for <typeparamref name="THook"/>, in registration
    /// order.
    /// </summary>
    private List<ServiceDescriptor> HookRegistrations<THook>()
        where THook : class =>
        registrations
            .Where(registration => registration.ServiceType == typeof(THook) && !registration.IsKeyedService)
            .ToList();

    /// <summary>
    /// Creates each registered <typeparamref name="THook"/> on its own, so one that cannot be created at startup, for
    /// example because it needs request state, is skipped with a warning without hiding the others.
    /// </summary>
    /// <remarks>
    /// Hooks created from an implementation type are added to <paramref name="createdHooks"/> for the caller to
    /// dispose. A factory may return an instance the service provider owns, so its result is never disposed here.
    /// </remarks>
    private List<THook> CreateHooks<THook>(IServiceProvider services, List<object> createdHooks)
        where THook : class
    {
        var hooks = new List<THook>();
        foreach (ServiceDescriptor registration in HookRegistrations<THook>())
        {
            try
            {
                switch (registration)
                {
                    case { ImplementationInstance: THook instance }:
                        hooks.Add(instance);
                        break;
                    case { ImplementationFactory: { } createHook }:
                        hooks.Add(
                            (THook)(
                                createHook(services)
                                ?? throw new InvalidOperationException("The factory returned null.")
                            )
                        );
                        break;
                    case { ImplementationType: { } type }:
                        var hook = (THook)ActivatorUtilities.CreateInstance(services, type);
                        createdHooks.Add(hook);
                        hooks.Add(hook);
                        break;
                }
            }
            catch (Exception e)
            {
                logger.LogWarning(
                    e,
                    "Could not create {HookImplementation} at startup to check that at most one {HookType} runs for "
                        + "each task. The hook step checks this when it runs.",
                    RegistrationName(registration),
                    typeof(THook).Name
                );
            }
        }
        return hooks;
    }

    private static string RegistrationName(ServiceDescriptor registration) =>
        (registration.ImplementationType ?? registration.ImplementationInstance?.GetType())?.FullName
        ?? $"a factory registration of {registration.ServiceType.Name}";

    private static async Task DisposeAll(List<object> createdHooks)
    {
        foreach (object hook in createdHooks)
        {
            if (hook is IAsyncDisposable asyncDisposable)
                await asyncDisposable.DisposeAsync();
            else if (hook is IDisposable disposable)
                disposable.Dispose();
        }
    }

    /// <summary>
    /// Reports each task that more than one <typeparamref name="THook"/> runs for.
    /// </summary>
    private async Task AddMultipleTaskHooksFindings<THook>(
        IServiceProvider services,
        List<ProcessTask> bpmnTasks,
        List<string> findings,
        Func<THook, string, bool> runsForTask
    )
        where THook : class
    {
        var createdHooks = new List<object>();
        try
        {
            List<THook> hooks = CreateHooks<THook>(services, createdHooks);
            foreach (ProcessTask bpmnTask in bpmnTasks)
            {
                List<THook> running = hooks.Where(hook => runsForTask(hook, bpmnTask.Id)).ToList();
                if (running.Count > 1)
                {
                    findings.Add(
                        $"Task '{bpmnTask.Id}' has {running.Count} {typeof(THook).Name} implementations that run for "
                            + $"it ({ImplementationNames(running)}). Only one may run for a task: combine them, or "
                            + "change ShouldRunForTask so that only one returns true."
                    );
                }
            }
        }
        finally
        {
            await DisposeAll(createdHooks);
        }
    }

    private static string ImplementationNames<T>(IEnumerable<T> implementations)
        where T : class =>
        string.Join(", ", implementations.Select(implementation => implementation.GetType().FullName));

    /// <summary>
    /// Reports each app task that has the type of a built-in task, and returns the reported service tasks.
    /// </summary>
    /// <remarks>
    /// The lookup takes a service task over a process task, and otherwise the one registered last, so which of the two
    /// runs would depend on the interface and the registration order. An app process task with a built-in process
    /// task's type is not reported: the integration test apps replace the built-in data and confirmation tasks that
    /// way to trace them.
    /// </remarks>
    private static HashSet<IServiceTask> AddBuiltInTypeFindings(
        List<IServiceTask> serviceTasks,
        List<IProcessTask> processTasks,
        List<string> findings
    )
    {
        Dictionary<string, IProcessTask> builtInTasks = serviceTasks
            .Concat<IProcessTask>(processTasks)
            .Where(IsBuiltIn)
            .DistinctBy(task => task.Type, StringComparer.Ordinal)
            .ToDictionary(task => task.Type, StringComparer.Ordinal);

        // Type is declared non-null, but an app task can still return null, and then answers to no BPMN task.
        IProcessTask? BuiltInTaskWithTypeOf(IProcessTask task) =>
            task.Type is null ? null : builtInTasks.GetValueOrDefault(task.Type);

        // By reference, since an app task's own Equals could match the built-in task, which must stay.
        var reportedServiceTasks = new HashSet<IServiceTask>(ReferenceEqualityComparer.Instance);
        foreach (IServiceTask task in serviceTasks.Where(task => !IsBuiltIn(task)))
        {
            if (BuiltInTaskWithTypeOf(task) is { } builtInTask)
            {
                reportedServiceTasks.Add(task);
                findings.Add(BuiltInTypeTaken(task, builtInTask));
            }
        }
        foreach (IProcessTask task in processTasks.Where(task => !IsBuiltIn(task)))
        {
            if (BuiltInTaskWithTypeOf(task) is IServiceTask builtInTask)
            {
                findings.Add(BuiltInTypeTaken(task, builtInTask));
            }
        }
        return reportedServiceTasks;
    }

    // The libraries that ship built-in tasks, as BuiltInTaskTypesTests pins them. Core cannot reference Clients.Fiks,
    // so they are named. The names are matched exactly, because the test projects' names start with them.
    private static readonly FrozenSet<string> _builtInTaskAssemblies = new[]
    {
        "Altinn.App.Core",
        "Altinn.App.Clients.Fiks",
    }.ToFrozenSet(StringComparer.Ordinal);

    private static bool IsBuiltIn(IProcessTask task) =>
        task.GetType().Assembly.GetName().Name is { } assembly && _builtInTaskAssemblies.Contains(assembly);

    private static string BuiltInTypeTaken(IProcessTask appTask, IProcessTask builtInTask) =>
        $"{appTask.GetType().FullName} has task type '{appTask.Type}', which belongs to the built-in "
        + $"{builtInTask.GetType().Name}. A built-in task cannot be replaced. Give the task its own type and use that "
        + "type in process.bpmn.";

    /// <summary>
    /// Warns once per service task type that is registered on purpose but that no BPMN task declares.
    /// </summary>
    /// <remarks>
    /// Altinn.App.Core registers its own service tasks for every app, so an unused one says nothing about the app.
    /// A service task declared in any other assembly was registered by the app or by an opt-in builder call such as
    /// <c>AddFiksArkiv()</c>.
    /// </remarks>
    private void WarnAboutUnreferencedServiceTasks(List<ProcessTask> bpmnTasks, List<IServiceTask> serviceTasks)
    {
        HashSet<string> declaredTypes = bpmnTasks
            .Select(task => task.ExtensionElements?.TaskExtension?.TaskType)
            .OfType<string>()
            .ToHashSet(StringComparer.Ordinal);
        Assembly libraryAssembly = typeof(ProcessTaskConfigurationValidationService).Assembly;

        IEnumerable<IServiceTask> unreferenced = serviceTasks
            .Where(task => task.GetType().Assembly != libraryAssembly && !declaredTypes.Contains(task.Type))
            .GroupBy(task => task.Type, StringComparer.Ordinal)
            // Name the registration the lookup would use: the last one.
            .Select(registrations => registrations.Last());
        foreach (IServiceTask task in unreferenced)
        {
            logger.LogWarning(
                "Service task type '{TaskType}' is registered ({ServiceTaskImplementation}), but no task in the process definition declares it.",
                task.Type,
                task.GetType().FullName
            );
        }
    }

    private static string ElementMismatch(
        string taskId,
        string taskType,
        string typeKind,
        string actualElement,
        string requiredElement
    ) =>
        $"Task '{taskId}' declares <altinn:taskType>{taskType}</altinn:taskType>, which is {typeKind}, "
        + $"but is a <{actualElement}> element. Change it to a <{requiredElement}> element.";
}
