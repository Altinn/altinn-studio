import { Unknown } from '../expressions/values.ts';

/**
 * A show/hide rule from RuleConfiguration.json `conditionalRendering`, which v8 apps (app-frontend v3 and v4) run
 * through a function in RuleHandler.js. v9 apps no longer support them.
 */
export interface LegacyRule {
  functionName: string;
  /** The function's parameters, each read from a data model field. */
  input: Record<string, string>;
  action: 'Show' | 'Hide';
  componentIds: string[];
  inRepeatingGroup: boolean;
}

/** Runs a function from RuleHandler.js. Throws when it fails, as the app would. */
export type RuleFunctionRunner = (
  functionName: string,
  input: Record<string, string | undefined>,
) => unknown;

interface RawRule {
  selectedFunction?: string;
  inputParams?: Record<string, string>;
  selectedAction?: string;
  selectedFields?: Record<string, string>;
  repeatingGroup?: unknown;
}

export function parseLegacyRules(configuration: unknown): LegacyRule[] {
  const rules =
    (configuration as { data?: { conditionalRendering?: Record<string, RawRule> } })?.data
      ?.conditionalRendering ?? {};
  return Object.values(rules)
    .filter((rule) => rule.selectedFunction)
    .map((rule) => ({
      functionName: rule.selectedFunction!,
      input: rule.inputParams ?? {},
      action: rule.selectedAction === 'Show' ? 'Show' : 'Hide',
      componentIds: Object.values(rule.selectedFields ?? {}),
      inRepeatingGroup: rule.repeatingGroup !== undefined,
    }));
}

// app-frontend v4 kept form data as flat strings, so the rule functions get strings.
const asFormText = (value: unknown) =>
  value === null || value === undefined ? undefined : String(value);

/** Whether the legacy rules hide a component. Undefined when no rule names it. */
export function legacyHidden(
  rules: LegacyRule[],
  componentId: string,
  read: (field: string) => unknown,
  run: RuleFunctionRunner | undefined,
): boolean | Unknown | undefined {
  const rule = rules.find((candidate) => candidate.componentIds.includes(componentId));
  if (!rule) {
    return undefined;
  }
  if (rule.inRepeatingGroup || !run) {
    return new Unknown(`The legacy rule ${rule.functionName} for ${componentId} cannot be run`);
  }
  const input = Object.fromEntries(
    Object.entries(rule.input).map(([name, field]) => [name, asFormText(read(field))]),
  );
  try {
    const result = Boolean(run(rule.functionName, input));
    return rule.action === 'Show' ? !result : result;
  } catch (error) {
    return new Unknown(
      `The legacy rule ${rule.functionName} failed: ${error instanceof Error ? error.message : error}`,
    );
  }
}
