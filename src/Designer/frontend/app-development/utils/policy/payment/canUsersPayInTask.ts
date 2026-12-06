import type { PolicyRule } from 'app-shared/types/Policy';

/**
 * Whether the policy lets anyone other than the service owner pay in the task. It reads what the rules grant, not
 * their ids, since the developer may have written or renamed the rule in the policy editor.
 */
export const canUsersPayInTask = (rules: PolicyRule[], org: string, taskId: string): boolean =>
  rules.some(
    (rule) =>
      rule.actions.includes('pay') &&
      appliesToTask(rule, taskId) &&
      hasSubjectOtherThanServiceOwner(rule, org),
  );

// A resource list that names only the org and app covers the whole app. One that names anything else, such as
// another task or an end event, does not cover this task.
const appliesToTask = (rule: PolicyRule, taskId: string): boolean =>
  rule.resources.some((resources) =>
    resources.every(
      (resource) =>
        resource.startsWith('urn:altinn:org:') ||
        resource.startsWith('urn:altinn:app:') ||
        resource === `urn:altinn:task:${taskId}`,
    ),
  );

// A rule without subjects or access packages applies to every user.
const hasSubjectOtherThanServiceOwner = (rule: PolicyRule, org: string): boolean => {
  const subjects = [...rule.subject, ...(rule.accessPackages ?? [])];
  const serviceOwnerSubjects = ['urn:altinn:org:[org]', `urn:altinn:org:${org}`.toLowerCase()];
  return (
    subjects.length === 0 ||
    subjects.some((subject) => !serviceOwnerSubjects.includes(subject.toLowerCase()))
  );
};
