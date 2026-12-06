import type { PolicyRule } from 'app-shared/types/Policy';

type TaskScope = { org: string; app: string; taskId: string };

// The payment component reads the task, confirms after the payment and rejects when the user goes back.
const paymentActions = ['read', 'pay', 'confirm', 'reject'];

/**
 * Whether the policy grants every action the payment component uses in the task to someone other than the service
 * owner. The actions may come from different rules, such as read from an app-wide rule and the rest from a task rule.
 * It reads what the rules grant, not their ids, since the developer may have written or renamed the rules in the policy
 * editor.
 */
export const canUsersPayInTask = (rules: PolicyRule[], scope: TaskScope): boolean => {
  const userRules = rules.filter(
    (rule) => appliesToTask(rule, scope) && hasSubjectOtherThanServiceOwner(rule, scope.org),
  );
  return paymentActions.every((action) => userRules.some((rule) => rule.actions.includes(action)));
};

// A resource list that names only this app covers the whole app. One that names anything else, such as another app,
// another task or an end event, does not cover this task. The policy compares resources exactly, after deploying has
// replaced the [ORG], [org], [APP] and [app] placeholders.
const appliesToTask = (rule: PolicyRule, { org, app, taskId }: TaskScope): boolean => {
  const ownResources = [
    ...['[ORG]', '[org]', org].map((value) => `urn:altinn:org:${value}`),
    ...['[APP]', '[app]', app].map((value) => `urn:altinn:app:${value}`),
    `urn:altinn:task:${taskId}`,
  ];
  return rule.resources.some((resources) =>
    resources.every((resource) => ownResources.includes(resource)),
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
