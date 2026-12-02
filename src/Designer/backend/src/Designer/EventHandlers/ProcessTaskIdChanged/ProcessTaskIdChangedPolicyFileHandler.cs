#nullable disable
using System;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Altinn.Studio.Designer.Events;
using Altinn.Studio.Designer.Hubs.Sync;
using Altinn.Studio.Designer.Services.Interfaces;
using Altinn.Studio.PolicyAdmin;
using Altinn.Studio.PolicyAdmin.Models;
using MediatR;

namespace Altinn.Studio.Designer.EventHandlers.ProcessTaskIdChanged;

public class ProcessTaskIdChangedPolicyFileHandler : INotificationHandler<ProcessTaskIdChangedEvent>
{
    // PaymentPolicyBuilder ends the ids of a task's rules with ":ruleid:{taskId}" and ":ruleid:{taskId}-service-owner".
    private const string RuleIdTaskSegmentPrefix = ":ruleid:";
    private const string ServiceOwnerRuleIdSuffix = "-service-owner";

    private readonly IFileSyncHandlerExecutor _fileSyncHandlerExecutor;
    private readonly IRepository _repository;

    public ProcessTaskIdChangedPolicyFileHandler(
        IFileSyncHandlerExecutor fileSyncHandlerExecutor,
        IRepository repository
    )
    {
        _fileSyncHandlerExecutor = fileSyncHandlerExecutor;
        _repository = repository;
    }

    public async Task Handle(ProcessTaskIdChangedEvent notification, CancellationToken cancellationToken)
    {
        bool hasChanges = false;
        await _fileSyncHandlerExecutor.ExecuteWithExceptionHandlingAndConditionalNotification(
            notification.EditingContext,
            SyncErrorCodes.PolicyFileTaskIdSyncError,
            "App/config/authorization/policy.xml",
            async () =>
            {
                var xacmlPolicy = _repository.GetPolicy(
                    notification.EditingContext.Org,
                    notification.EditingContext.Repo,
                    null
                );
                var resourcePolicy = PolicyConverter.ConvertPolicy(xacmlPolicy);
                if (TryChangeTaskIds(resourcePolicy, notification.OldId, notification.NewId))
                {
                    xacmlPolicy = PolicyConverter.ConvertPolicy(resourcePolicy);
                    await _repository.SavePolicy(
                        notification.EditingContext.Org,
                        notification.EditingContext.Repo,
                        null,
                        xacmlPolicy
                    );
                    hasChanges = true;
                }

                return hasChanges;
            }
        );
    }

    private static bool TryChangeTaskIds(ResourcePolicy resourcePolicy, string oldId, string newId)
    {
        if (resourcePolicy.Rules is null)
        {
            return false;
        }

        bool hasChanges = false;

        foreach (var rule in resourcePolicy.Rules)
        {
            string renamedRuleId = RenameTaskRuleId(rule, oldId, newId);
            if (renamedRuleId is not null)
            {
                rule.RuleId = renamedRuleId;
                hasChanges = true;
            }

            // Match whole task IDs so renaming Task_1 does not change Task_10.
            if (rule.Description is not null)
            {
                string updatedDescription = Regex.Replace(rule.Description, $@"\b{Regex.Escape(oldId)}\b", _ => newId);
                if (!string.Equals(updatedDescription, rule.Description, StringComparison.Ordinal))
                {
                    rule.Description = updatedDescription;
                    hasChanges = true;
                }
            }

            // Skip the rest of the loop if there are no resources
            if (rule.Resources is null)
            {
                continue;
            }

            // Replace the oldId with the newId in each resource list
            foreach (var resources in rule.Resources)
            {
                for (int i = 0; i < resources.Count; i++)
                {
                    if (resources[i] == $"urn:altinn:task:{oldId}")
                    {
                        resources[i] = $"urn:altinn:task:{newId}";
                        hasChanges = true;
                    }
                }
            }
        }

        return hasChanges;
    }

    // Only a rule that names the task as a resource belongs to it. Without this check, renaming a task called
    // "A-service-owner" or "signature-access" would also rename the rule of task A or the signature-access rule.
    private static string RenameTaskRuleId(PolicyRule rule, string oldId, string newId)
    {
        if (rule.RuleId is null || rule.Resources?.Exists(r => r.Contains($"urn:altinn:task:{oldId}")) != true)
        {
            return null;
        }

        foreach (string suffix in (string[])["", ServiceOwnerRuleIdSuffix])
        {
            string oldEnding = $"{RuleIdTaskSegmentPrefix}{oldId}{suffix}";
            if (rule.RuleId.EndsWith(oldEnding, StringComparison.Ordinal))
            {
                return rule.RuleId[..^oldEnding.Length] + $"{RuleIdTaskSegmentPrefix}{newId}{suffix}";
            }
        }

        return null;
    }
}
