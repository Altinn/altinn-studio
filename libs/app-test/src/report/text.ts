// What the CLI prints. Pure functions from a report to text, so they can be tested without running an app, and so other
// formats, such as Markdown for a CI job summary or HTML, can sit beside them.
import type { FillReport } from '../adapters/fill-runner.ts';
import { failureLines, type ScenarioResult } from '../adapters/scenario-runner.ts';
import type { SmokeReport } from '../adapters/smoke-runner.ts';
import type { AppMap } from '../domain/app-map/app-map.ts';

/** The parts of an app map that `app-test map --json` prints. */
export function mapAsJson(map: AppMap) {
  return {
    id: map.id,
    layoutSets: map.layoutSets.map((set) => ({
      id: set.id,
      dataType: set.dataType,
      tasks: set.tasks,
      pageOrder: set.pageOrder,
      pages: set.layout.pages,
      legacyRules: set.legacyRules,
    })),
    findings: map.findings,
  };
}

/** A smoke report as text: the app's status, each page with what was checked, mismatches, problems and findings. */
export function describeReport(report: SmokeReport): string {
  const status = report.fatal ? 'FAILED TO RUN' : report.ok ? 'ok' : 'FAILED';
  const lines = [
    `${report.app}: ${status} in ${report.seconds}s${report.party ? ` as ${report.party}, instance ${report.instance}` : ''}`,
  ];
  if (report.fatal) {
    lines.push(`  ${report.fatal}`);
  }
  for (const page of report.pages) {
    const counts =
      page.status === 'checked'
        ? `${page.checked} checked, ${page.undecided} undecided`
        : `not opened: ${page.status}`;
    lines.push(
      `  ${page.mismatches.length + page.problems.length > 0 ? '✗' : '·'} ${page.page}: ${counts}`,
    );
    lines.push(...[...page.mismatches, ...page.problems].map((line) => `      ${line}`));
    lines.push(
      ...page.explainedByFindings.map((line) => `      ${line}, explained by an app finding`),
    );
  }
  lines.push(...report.findings.map((finding) => `  app finding: ${finding.message}`));
  return lines.join('\n');
}

const shortValue = (value: unknown) => {
  const text = Array.isArray(value) ? value.join(', ') : String(value);
  return text.length > 40 ? `${text.slice(0, 39)}…` : text;
};

/** A fill report as text: each page with the fields filled in, what appeared or disappeared, and how it was left. */
export function describeFill(report: FillReport): string {
  const lines = [
    `${report.app}: ${report.ok ? 'ok' : 'FAILED'} (${report.outcome}${report.endedIn ? ` in ${report.endedIn}` : ''}) in ${report.seconds}s${report.party ? ` as ${report.party}` : ''}`,
  ];
  if (report.fatal) {
    lines.push(`  ${report.fatal}`);
  }
  for (const page of report.pages) {
    const wrong = page.components.filter((component) => component.ok === false);
    lines.push(
      `  ${wrong.length || page.problems.length || !page.move.ok ? '✗' : '·'} ${page.label ?? page.page}`,
    );
    for (const event of page.filled) {
      const changes = [
        ...event.appeared.map((ref) => `+${ref.label ?? ref.id}`),
        ...event.disappeared.map((ref) => `-${ref.label ?? ref.id}`),
      ];
      lines.push(
        `      ${event.label ?? event.field} = ${event.error ? `(${event.error})` : event.via === 'api' ? `${shortValue(Object.values(event.values ?? {}).join(' / '))} (API)` : shortValue(event.value)}${changes.length ? `  ${changes.join(' ')}` : ''}`,
      );
    }
    lines.push(
      ...wrong.map((component) => `      ${component.id} should be ${component.expected}`),
    );
    lines.push(...page.problems.map((problem) => `      ${problem}`));
    lines.push(
      `      → ${page.move.action}${page.move.ok ? ` to ${page.move.to ?? '?'}` : `: ${page.move.messages?.join(' / ') ?? page.move.error ?? 'failed'}`}`,
    );
  }
  return lines.join('\n');
}

/** A test written as data as one line, with a line for each failure and problem. */
export function describeResult(result: ScenarioResult): string {
  const lines = [`${result.ok ? '✓' : '✗'} ${result.name} (${result.seconds.toFixed(1)}s)`];
  lines.push(...failureLines(result).map((line) => `    ${line.replaceAll('\n', '\n      ')}`));
  const problems = result.steps.flatMap((step) =>
    step.problems.map((p) => `step ${step.step + 1}: ${p}`),
  );
  lines.push(...problems.map((line) => `    · ${line}`));
  return lines.join('\n');
}
