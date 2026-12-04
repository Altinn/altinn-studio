// Renders each fixture the way a deploy to each of its environments does, adds the values in its setupValues, compares
// the output with its snapshot and validates it against the Kubernetes and CRD schemas. A change to the chart or to
// deploy-app.yaml shows up as a change to the snapshots. Run with UPDATE_SNAPSHOTS=1 to write them.
import assert from 'node:assert/strict';
import { execFileSync, spawnSync } from 'node:child_process';
import { existsSync, mkdirSync, readdirSync, writeFileSync } from 'node:fs';
import { join } from 'node:path';
import { test } from 'node:test';
import { fileURLToPath } from 'node:url';
import {
  buildHelmRelease,
  buildRuntimeHelmRelease,
  readCase,
  readText,
  renderHelmRelease,
} from './render.mjs';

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
  const { org, app, environments, setupValues, runtimeVersion } = readCase(dir);
  for (const environment of environments) {
    test(`${name} deployed to ${environment}`, () => {
      const helmRelease = runtimeVersion
        ? buildRuntimeHelmRelease({ appDir: dir, org, app, environment, runtimeVersion })
        : buildHelmRelease({ appDir: dir, org, app, environment });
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

// A release moves between v8 and v9 in place only if both setups write the same HelmRelease apart from its values.
test('HelmRelease of a deploy with a runtime version', () => {
  const dir = join(fixtures, 'runtime-version-9');
  const { org, app } = readCase(dir);
  const v8 = buildHelmRelease({ appDir: dir, org, app, environment: 'tt02' });
  const v9 = buildRuntimeHelmRelease({
    appDir: dir,
    org,
    app,
    environment: 'tt02',
    runtimeVersion: 9,
  });
  // Go writes 5m as 5m0s.
  const withoutValues = ({
    spec: { values, ...spec },
    metadata: { annotations, ...metadata },
    ...rest
  }) => ({
    ...rest,
    metadata,
    spec: { ...spec, interval: spec.interval.replace(/^(\d+m)0s$/, '$1') },
  });
  assert.deepEqual(withoutValues(v9), withoutValues(v8));
});

// Version 9's setup gives what the contract says: every startup value, from the pod or from the runtime syncroot's
// ConfigMap, and the runtime directory with its subdirectories.
test('runtime version 9 setup matches the contract', () => {
  const root = fileURLToPath(new URL('../../../', import.meta.url));
  const contract = JSON.parse(readText(join(root, 'src/common/app-contract/app-contract.json')));
  const setup = contract.runtimeVersions.find((version) => version.version === 9).setup;
  const dir = join(fixtures, 'runtime-version-9');
  const { org, app } = readCase(dir);
  const manifests = renderHelmRelease(
    buildRuntimeHelmRelease({ appDir: dir, org, app, environment: 'tt02', runtimeVersion: 9 }),
  );
  const deployment = JSON.parse(
    execFileSync('yq', ['-o=json', 'select(.kind == "Deployment")'], {
      input: manifests,
      encoding: 'utf8',
    }),
  );
  const configMap = JSON.parse(
    execFileSync('yq', ['-o=json', 'select(.metadata.name == "app-runtime-9")'], {
      input: execFileSync('kubectl', ['kustomize', join(root, 'infra/runtime/syncroot/at22')], {
        encoding: 'utf8',
      }),
      encoding: 'utf8',
    }),
  );
  const pod = deployment.spec.template.spec;
  const container = pod.containers[0];
  assert.deepEqual(container.envFrom, [{ configMapRef: { name: 'app-runtime-9' } }]);

  const given = [...container.env.map((variable) => variable.name), ...Object.keys(configMap.data)];
  assert.deepEqual(given.toSorted(), setup.startupValues.toSorted());
  for (const [name, value] of Object.entries(configMap.data)) {
    const expected = contract.startupValues[name].deployed;
    if (expected.value) assert.equal(value, expected.value, name);
  }

  const mounts = Object.fromEntries(
    container.volumeMounts.map((mount) => [mount.name, mount.mountPath]),
  );
  assert.equal(
    mounts['runtime-directory'],
    contract.startupValues.ALTINN_RUNTIME_DIRECTORY.deployed.value,
  );
  assert.equal(mounts.datakeys, contract.startupValues.ALTINN_KEYS_DIRECTORY.deployed.value);

  const paths = pod.volumes
    .find((volume) => volume.name === 'runtime-directory')
    .projected.sources.flatMap((source) =>
      (source.configMap ?? source.secret).items.map((item) => item.path),
    );
  const expected = setup.runtimeDirectory.flatMap((kind) =>
    contract.runtimeDirectory[kind].files
      .filter((file) => file.name !== '30-service-owner.json')
      .map((file) => `${contract.runtimeDirectory[kind].name}/${file.name}`),
  );
  assert.deepEqual(paths.toSorted(), expected.toSorted());
});
