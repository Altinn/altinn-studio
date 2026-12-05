// The harness has to run the steps a deploy runs, the way Azure Pipelines runs them.
import assert from 'node:assert/strict';
import { mkdirSync, mkdtempSync, rmSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { test } from 'node:test';
import { buildHelmRelease, conditionHolds } from './render.mjs';

test('conditions evaluate as Azure Pipelines does', () => {
  const env = { PUSH_APPS_OCI_IMAGE: 'false', APP_OWNER: 'staf' };
  assert.equal(conditionHolds(undefined, env), true);
  assert.equal(conditionHolds("eq('yes', 'no')", env), false);
  assert.equal(
    conditionHolds("and(succeeded(), ne(variables['PUSH_APPS_OCI_IMAGE'], 'false'))", env),
    false,
  );
  assert.equal(conditionHolds("and(succeeded(), eq(variables['APP_OWNER'], 'STAF'))", env), true);
  assert.equal(conditionHolds("eq(variables['UNSET'], '')", env), true);
  assert.equal(conditionHolds("or(eq('a', 'b'), not(eq('a', 'b')))", env), true);
});

test('conditions the harness does not know fail', () => {
  for (const condition of [
    "startsWith(variables['APP_OWNER'], 's')",
    "eq(variables['APP_OWNER'], 'staf')) garbage",
    "variables['APP_OWNER']",
    "eq('a')",
  ]) {
    assert.throws(() => conditionHolds(condition, {}), /unsupported condition/, condition);
  }
});

// The merge step logs malformed shared values and goes on, so the deploy publishes a HelmRelease without them.
test('malformed shared values do not fail the build, as in a deploy', (t) => {
  const dir = mkdtempSync(join(tmpdir(), 'app-chart-malformed-'));
  t.after(() => rmSync(dir, { recursive: true, force: true }));
  mkdirSync(join(dir, 'deployment'));
  writeFileSync(join(dir, 'deployment', 'values.yaml'), 'replicaCount: [');
  const helmRelease = buildHelmRelease({
    appDir: dir,
    org: 'ttd',
    app: 'malformed',
    environment: 'tt02',
  });
  assert.equal(helmRelease.spec.releaseName, 'ttd-malformed');
});
