// Renders each fixture the way a deploy to each of its environments does, adds the values in its setupValues, compares
// the output with its snapshot and validates it against the Kubernetes and CRD schemas. A change to the chart or to
// deploy-app.yaml shows up as a change to the snapshots. Run with UPDATE_SNAPSHOTS=1 to write them.
import assert from 'node:assert/strict';
import { spawnSync } from 'node:child_process';
import { existsSync, mkdirSync, readdirSync, writeFileSync } from 'node:fs';
import { join } from 'node:path';
import { test } from 'node:test';
import { fileURLToPath } from 'node:url';
import { buildHelmRelease, readCase, readText, renderHelmRelease } from './render.mjs';

const fixtures = fileURLToPath(new URL('fixtures', import.meta.url));
const snapshots = fileURLToPath(new URL('snapshots', import.meta.url));
const update = process.env.UPDATE_SNAPSHOTS === '1';

// The CRDs the chart renders: Traefik's IngressRoute and Middleware, and Linkerd's Server and ServerAuthorization.
const CRD_SCHEMAS =
  'https://raw.githubusercontent.com/datreeio/CRDs-catalog/main/{{.Group}}/{{.ResourceKind}}_{{.ResourceAPIVersion}}.json';

// Merges maps as Helm merges values: a map merges into a map, anything else replaces.
function merge(target, source) {
  const isMap = (value) => value !== null && typeof value === 'object' && !Array.isArray(value);
  const result = { ...target };
  for (const [key, value] of Object.entries(source)) {
    result[key] = isMap(result[key]) && isMap(value) ? merge(result[key], value) : value;
  }
  return result;
}

function validate(manifests) {
  const result = spawnSync(
    'kubeconform',
    ['-strict', '-summary', '-schema-location', 'default', '-schema-location', CRD_SCHEMAS, '-'],
    { input: manifests, encoding: 'utf8' },
  );
  assert.equal(result.status, 0, result.stdout + result.stderr);
}

for (const name of readdirSync(fixtures).sort()) {
  const dir = join(fixtures, name);
  const { org, app, environments, setupValues } = readCase(dir);
  for (const environment of environments) {
    test(`${name} deployed to ${environment}`, () => {
      const helmRelease = buildHelmRelease({ appDir: dir, org, app, environment });
      helmRelease.spec.values = merge(helmRelease.spec.values ?? {}, setupValues ?? {});
      const manifests = renderHelmRelease(helmRelease);
      const snapshot = join(snapshots, `${name}.${environment}.yaml`);
      if (update) {
        mkdirSync(snapshots, { recursive: true });
        writeFileSync(snapshot, manifests);
      } else {
        assert.ok(existsSync(snapshot), `${snapshot} is missing; run with UPDATE_SNAPSHOTS=1`);
        assert.equal(manifests, readText(snapshot));
      }
      validate(manifests);
    });
  }
}

// The HelmRelease itself, with its name, labels, chart and remediation, which the gateway, Designer and undeploy rely
// on. Only the template's, since its values are in the snapshots above.
test('HelmRelease of a deploy', () => {
  const dir = join(fixtures, 'template');
  const { org, app } = readCase(dir);
  const helmRelease = JSON.stringify(
    buildHelmRelease({ appDir: dir, org, app, environment: 'tt02' }),
    null,
    2,
  );
  const snapshot = join(snapshots, 'template.tt02.helmrelease.json');
  if (update) {
    writeFileSync(snapshot, `${helmRelease}\n`);
  } else {
    assert.equal(`${helmRelease}\n`, readText(snapshot));
  }
});
