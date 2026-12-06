import type { PolicyRule } from 'app-shared/types/Policy';

type TaskScope = { org: string; app: string; taskId: string };

/**
 * Whether the policy lets anyone other than the service owner pay in the task. It reads what the rules grant, not
 * their ids, since the developer may have written or renamed the rule in the policy editor.
 */
export const canUsersPayInTask = (rules: PolicyRule[], scope: TaskScope): boolean =>
  rules.some(
    (rule) =>
      rule.actions.includes('pay') &&
      appliesToTask(rule, scope) &&
      hasSubjectOtherThanServiceOwner(rule, scope.org),
  );

// A resource list that names only this app covers the whole app. One that names anything else, such as another app,
// another task or an end event, does not cover this task. Deploying the policy replaces the placeholders.
const appliesToTask = (rule: PolicyRule, { org, app, taskId }: TaskScope): boolean => {
  const appResources = [
    `urn:altinn:org:${org}`,
    'urn:altinn:org:[org]',
    `urn:altinn:app:${app}`,
    'urn:altinn:app:[app]',
  ].map((resource) => resource.toLowerCase());
  return rule.resources.some((resources) =>
    resources.every(
      (resource) =>
        appResources.includes(resource.toLowerCase()) || resource === `urn:altinn:task:${taskId}`,
    ),
  );
};

// A rule without subjects or access packages applies to every user.
const hasSubjectOtherThanServiceOwner = (rule: PolicyRule, org: string): boolean => {
  const subjects = [...rule.subject, ...(rule.accessPackages ?? [])];
  const serviceOwnerSubjects = ['urn:altinn:org:[org]', `urn:altinn:org:${org}`.toLowerCase()];
  return (
    subjects.length === 0 ||
    subjects.some((subject) => !serviceOwnerSubjects.includes(subject.toLowerCase()))
  );
};
