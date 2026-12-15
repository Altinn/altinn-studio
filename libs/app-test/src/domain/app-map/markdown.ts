import type { LayoutComponent } from '../layout/layout.ts';
import type { AppMap, LayoutSetMap } from './app-map.ts';
import { describeExpression } from './describe.ts';

const isRule = (value: unknown) => value !== undefined && value !== false;

function ruleText(label: string, value: unknown): string {
  if (!isRule(value)) {
    return '';
  }
  return value === true ? ` · ${label}` : ` · ${label} when ${describeExpression(value)}`;
}

function componentLine(set: LayoutSetMap, component: LayoutComponent, depth: number): string {
  const fields = Object.entries(component.dataModelBindings ?? {})
    .map(([key, binding]) => {
      const reference = set.layout.binding(component, key);
      const field =
        reference?.dataType === set.dataType
          ? reference.field
          : `${reference?.dataType}:${reference?.field}`;
      return binding === undefined ? '' : key === 'simpleBinding' ? field : `${key}: ${field}`;
    })
    .filter(Boolean);
  const binding = fields.length > 0 ? ` → ${fields.join(', ')}` : '';
  const legacy = set.legacyRules.some((rule) => rule.componentIds.includes(component.id))
    ? ' · shown or hidden by a legacy rule'
    : '';
  const indent = '  '.repeat(depth);
  return `${indent}- \`${component.id}\` (${component.type})${binding}${ruleText('hidden', component.hidden)}${ruleText('rows hidden', component.hiddenRow)}${ruleText('required', component.required)}${legacy}`;
}

function componentLines(set: LayoutSetMap, component: LayoutComponent, depth: number): string[] {
  const children = set.layout.childrenOf(component.id).map((id) => set.layout.component(id)!);
  return [
    componentLine(set, component, depth),
    ...children.flatMap((child) => componentLines(set, child, depth + 1)),
  ];
}

function layoutSetLines(set: LayoutSetMap): string[] {
  const tasks = set.tasks.length > 0 ? `, tasks: ${set.tasks.join(', ')}` : '';
  const lines = ['', `## Layout set ${set.id} (data type: ${set.dataType}${tasks})`];
  for (const name of set.pageOrder) {
    const page = set.layout.page(name);
    lines.push('', `### Page ${name}${ruleText('hidden', page?.hidden)}`);
    if (page) {
      lines.push(
        ...set.layout.topLevel(page).flatMap((component) => componentLines(set, component, 0)),
      );
    }
  }
  const unordered = set.layout.pages
    .filter((page) => !set.pageOrder.includes(page.name))
    .map((page) => page.name);
  if (unordered.length > 0) {
    lines.push(
      '',
      `Pages not in the page order, which the user never sees: ${unordered.join(', ')}`,
    );
  }
  return lines;
}

/** The app map as Markdown, for people and agents writing tests. */
export function appMapToMarkdown(map: AppMap): string {
  const findings = map.findings.map(
    (finding) =>
      `- ${finding.layoutSet}${finding.page ? `/${finding.page}` : ''}: ${finding.message}`,
  );
  return [
    `# ${map.id}`,
    ...map.layoutSets.flatMap(layoutSetLines),
    ...(findings.length > 0 ? ['', '## Findings in the app', '', ...findings] : []),
  ].join('\n');
}
