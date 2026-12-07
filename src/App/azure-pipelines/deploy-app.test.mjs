import assert from 'node:assert/strict';
import { execFileSync, spawnSync } from 'node:child_process';
import { chmodSync, mkdtempSync, mkdirSync, readFileSync, rmSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { fileURLToPath } from 'node:url';
import { test } from 'node:test';

import { LAST_RUNTIME_RING } from '../../../.github/scripts/construct-environments.mjs';

// Run the actual pipeline step, not a second implementation of its merge logic.
const pipeline = JSON.parse(
  execFileSync('yq', ['-o=json', '.', fileURLToPath(new URL('deploy-app.yaml', import.meta.url))]),
);
const step = pipeline.steps.find(
  (step) =>
    step.displayName ===
    'Generate final helmrelease with merged values from values and overrides file',
);
assert.ok(step?.inputs.script, 'deployment values merge step must exist');

function deploy(t, files = {}, environment = 'tt02', overrides = {}, customIngress) {
  const root = mkdtempSync(join(tmpdir(), 'deployment-values-'));
  t.after(() => rmSync(root, { recursive: true, force: true }));
  const app = join(root, 'app-commit');
  const artifact = join(root, 'flux-artifact');
  mkdirSync(join(app, 'deployment'), { recursive: true });
  mkdirSync(artifact);
  if (customIngress) {
    writeFileSync(join(app, 'custom-ingress-routes.yaml'), JSON.stringify(customIngress));
  }
  for (const [name, contents] of Object.entries(files)) {
    writeFileSync(
      join(app, 'deployment', name),
      typeof contents === 'string' ? contents : JSON.stringify(contents),
    );
  }
  writeFileSync(join(artifact, pipeline.variables.HELMRELEASE_FILE), 'spec:\n  values: {}\n');
  writeFileSync(join(artifact, pipeline.variables.OVERRIDES_FILE), JSON.stringify(overrides));
  const result = spawnSync('bash', ['-c', step.inputs.script], {
    cwd: artifact,
    encoding: 'utf8',
    env: {
      ...process.env,
      ...pipeline.variables,
      APP_COMMIT_ID: 'app-commit',
      APP_ENVIRONMENT: environment,
      HAS_CUSTOM_INGRESS_ROUTES: customIngress ? 'true' : 'false',
    },
  });
  const release = JSON.parse(
    execFileSync('yq', ['-o=json', '.', join(artifact, pipeline.variables.HELMRELEASE_FILE)]),
  );
  return { ...result, values: release.spec.values };
}

function successful(result) {
  assert.equal(result.status, 0, result.stdout + result.stderr);
  return result.values;
}

for (const nested of [false, true]) {
  test(`missing environment file preserves ${nested ? 'nested' : 'flat'} shared values`, (t) => {
    const values = { replicaCount: 2, resources: { requests: { cpu: '50m' } } };
    assert.deepEqual(
      successful(deploy(t, { 'values.yaml': nested ? { deployment: values } : values })),
      values,
    );
  });
}

test('missing both files leaves platform overrides intact', (t) => {
  const overrides = { image: { tag: 'release' } };
  assert.deepEqual(successful(deploy(t, {}, 'tt02', overrides)), overrides);
});

for (const sharedNested of [false, true]) {
  for (const environmentNested of [false, true]) {
    test(`merge precedence with shared nested=${sharedNested}, environment nested=${environmentNested}`, (t) => {
      const shared = {
        replicaCount: 2,
        autoscaling: { enabled: true, replicas: { min: 2, max: 6 } },
        image: { tag: 'shared', environment: [{ name: 'SHARED', value: 'yes' }] },
        volumes: [{ name: 'shared' }],
      };
      const overlay = {
        replicaCount: 1,
        autoscaling: { replicas: { min: 1 } },
        image: { tag: 'environment', environment: [{ name: 'ENVIRONMENT', value: 'yes' }] },
        volumes: [{ name: 'environment' }],
      };
      const overrides = {
        image: { tag: 'platform', environment: [{ name: 'PLATFORM', value: 'yes' }] },
      };
      const values = successful(
        deploy(
          t,
          {
            'values.yaml': sharedNested ? { deployment: shared } : shared,
            'values.tt02.yaml': environmentNested ? { deployment: overlay } : overlay,
          },
          'tt02',
          overrides,
        ),
      );
      assert.deepEqual(values, {
        replicaCount: 1,
        autoscaling: { enabled: true, replicas: { min: 1, max: 6 } },
        image: overrides.image,
        volumes: overlay.volumes,
      });
    });
  }
}

test('only the target environment file is loaded, including production', (t) => {
  const files = {
    'values.yaml': { deployment: { replicaCount: 2 } },
    'values.tt02.yaml': { deployment: { replicaCount: 1 } },
    'values.production.yaml': { deployment: { replicaCount: 3 } },
    'values.at24.yaml': 'invalid: [',
  };
  assert.equal(successful(deploy(t, files, 'tt02')).replicaCount, 1);
  assert.equal(successful(deploy(t, files, 'production')).replicaCount, 3);
  assert.equal(successful(deploy(t, files, 'yt01')).replicaCount, 2);
});

test('an environment file works without shared values', (t) => {
  assert.deepEqual(
    successful(deploy(t, { 'values.tt02.yaml': { deployment: { replicaCount: 1 } } })),
    { replicaCount: 1 },
  );
});

test('empty environment file preserves shared values', (t) => {
  assert.deepEqual(
    successful(
      deploy(t, { 'values.yaml': { replicaCount: 2 }, 'values.tt02.yaml': '# no overrides\n' }),
    ),
    { replicaCount: 2 },
  );
});

test('platform routing and existing custom ingress handling keep their precedence', (t) => {
  const overrides = {
    service: { name: 'platform-service' },
    ingressRoute: { name: 'platform-route' },
  };
  const customIngress = [{ name: 'custom-route', routes: [] }];
  const values = successful(
    deploy(
      t,
      {
        'values.tt02.yaml': {
          deployment: {
            service: { name: 'app-service', internalPort: 5005 },
            ingressRoute: { name: 'app-route' },
            customIngressRoutes: [{ name: 'app-custom-route' }],
          },
        },
      },
      'tt02',
      overrides,
      customIngress,
    ),
  );
  assert.deepEqual(values, {
    service: { name: 'platform-service', internalPort: 5005 },
    ingressRoute: overrides.ingressRoute,
    customIngressRoutes: customIngress,
  });
});

test('root-level keys still take precedence over nested deployment keys', (t) => {
  assert.equal(
    successful(deploy(t, { 'values.yaml': { deployment: { replicaCount: 2 }, replicaCount: 4 } }))
      .replicaCount,
    4,
  );
});

for (const contents of [
  'replicaCount: [',
  '- not-a-mapping',
  'replicaCount: 1\n---\nreplicaCount: 2',
]) {
  test(`invalid environment values: ${JSON.stringify(contents)} fails before publishing values`, (t) => {
    const result = deploy(t, { 'values.tt02.yaml': contents });
    assert.notEqual(result.status, 0);
    assert.match(result.stderr, /Expected a single YAML mapping/);
    assert.deepEqual(result.values, {});
  });
}

test('environment normalization errors fail before publishing values', (t) => {
  const result = deploy(t, { 'values.tt02.yaml': { deployment: 'not-a-mapping' } });
  assert.notEqual(result.status, 0);
  assert.match(result.stderr, /Could not normalize environment values/);
  assert.deepEqual(result.values, {});
});

test('multiple shared YAML documents retain the existing merge behavior', (t) => {
  assert.deepEqual(
    successful(deploy(t, { 'values.yaml': 'replicaCount: 1\n---\nreplicaCount: 2' })),
    { replicaCount: 2 },
  );
});

test('malformed shared YAML retains the existing non-fatal error behavior', (t) => {
  const result = deploy(t, { 'values.yaml': 'replicaCount: [' });
  assert.equal(result.status, 0);
  assert.match(result.stderr, /Error/);
  assert.doesNotMatch(result.stderr, /Expected a single YAML mapping/);
});

test('reject environment names containing path separators', (t) => {
  const result = deploy(t, {}, '../production');
  assert.notEqual(result.status, 0);
  assert.match(result.stdout, /Invalid environment name/);
});

function generateOverrides(t) {
  const overridesStep = pipeline.steps.find(
    (step) => step.displayName === 'Generate overrides file.',
  );
  assert.ok(overridesStep?.inputs.script, 'overrides step must exist');
  const artifact = mkdtempSync(join(tmpdir(), 'deployment-overrides-'));
  t.after(() => rmSync(artifact, { recursive: true, force: true }));

  const result = spawnSync('bash', ['-c', overridesStep.inputs.script], {
    cwd: artifact,
    encoding: 'utf8',
    env: {
      ...process.env,
      ...pipeline.variables,
      APP_ENVIRONMENT: 'tt02',
      ALTINN_HOST: 'altinn.no',
      APP_OWNER: 'ttd',
      APP_REPO: 'my-app',
      RELEASE_NAME: 'ttd-my-app',
      TAGNAME: '9cf6fc1',
      DEPLOYMENT_ID: '42',
      BUILD_BUILDID: '1234',
      STUDIO_ENVIRONMENT: 'prod',
    },
  });
  assert.equal(result.status, 0, result.stdout + result.stderr);

  return JSON.parse(
    execFileSync('yq', ['-o=json', '.', join(artifact, pipeline.variables.OVERRIDES_FILE)]),
  );
}

test('pod annotations name the Studio deploy that runs', (t) => {
  const overrides = generateOverrides(t);
  assert.deepEqual(overrides.podAnnotations, {
    'altinn.studio/deployment-id': '42',
    'altinn.studio/build-id': '1234',
    'altinn.studio/source-environment': 'prod',
  });
});

test('apps read Application Insights from the cluster, not from the deploy', (t) => {
  const { image } = generateOverrides(t);
  assert.deepEqual(image.envFrom, [
    { configMapRef: { name: 'apps-runtime-common-config-env' } },
    { secretRef: { name: 'apps-runtime-common-secrets-env' } },
    { secretRef: { name: 'apps-runtime-telemetry-env', optional: true } },
  ]);
  // An inline variable would win over the Secret.
  assert.deepEqual(
    image.environment.map((variable) => variable.name),
    [
      'PlatformSettings__SubscriptionKey',
      'AppSettings__AppInsightsRoleName',
      'AppSettings__AppVersion',
    ],
  );
});

test('the runtime version is read from the label the contract names', (t) => {
  const labelsStep = pipeline.steps.find(
    (step) => step.displayName === 'Extract app scopes from docker image',
  );
  assert.ok(labelsStep?.inputs.inlineScript, 'the step that reads the labels must exist');
  const contract = JSON.parse(
    readFileSync(new URL('../../common/app-contract/app-contract.json', import.meta.url), 'utf8'),
  );
  const dir = mkdtempSync(join(tmpdir(), 'deployment-labels-'));
  t.after(() => rmSync(dir, { recursive: true, force: true }));
  writeFileSync(join(dir, 'az'), '#!/bin/sh\n');
  writeFileSync(
    join(dir, 'docker'),
    '#!/bin/sh\n[ "$1" = image ] && printf \'%s\\n\' "$LABELS" || true\n',
  );
  chmodSync(join(dir, 'az'), 0o755);
  chmodSync(join(dir, 'docker'), 0o755);

  const result = spawnSync('bash', ['-c', labelsStep.inputs.inlineScript], {
    cwd: dir,
    encoding: 'utf8',
    env: {
      ...process.env,
      PATH: `${dir}:${process.env.PATH}`,
      APP_OWNER: 'ttd',
      RELEASE_NAME: 'ttd-my-app',
      TAGNAME: '9cf6fc1',
      LABELS: JSON.stringify({ [contract.imageLabels.runtimeVersion]: '9' }),
    },
  });
  assert.equal(result.status, 0, result.stdout + result.stderr);
  assert.match(result.stdout, /^##vso\[task\.setvariable variable=RUNTIME_VERSION;\]9$/m);
});

// Runs the render step with a stand-in docker, which records how it was called.
function render(t, docker) {
  const renderStep = pipeline.steps.find(
    (step) => step.displayName === 'Render the HelmRelease of a release with a runtime version',
  );
  assert.ok(renderStep?.inputs.script, 'the render step must exist');
  const dir = mkdtempSync(join(tmpdir(), 'deployment-render-'));
  t.after(() => rmSync(dir, { recursive: true, force: true }));
  mkdirSync(join(dir, 'bin'));
  writeFileSync(join(dir, 'bin', 'docker'), `#!/bin/sh\n${docker}\n`);
  chmodSync(join(dir, 'bin', 'docker'), 0o755);
  const result = spawnSync('bash', ['-c', renderStep.inputs.script], {
    cwd: dir,
    encoding: 'utf8',
    env: {
      ...process.env,
      ...pipeline.variables,
      PATH: `${join(dir, 'bin')}:${process.env.PATH}`,
      CALLS: join(dir, 'calls'),
      SUBSCRIPTION_KEY: 'the-key',
      APP_OWNER: 'ttd',
      APP_REPO: 'my-app',
      APP_ENVIRONMENT: 'tt02',
      STUDIO_ENVIRONMENT: 'prod',
      RELEASE_NAME: 'ttd-my-app',
      TAGNAME: '9cf6fc1',
      DEPLOYMENT_ID: '42',
      BUILD_BUILDID: '1234',
    },
  });
  const calls = readFileSync(join(dir, 'calls'), 'utf8').trim().split('\n');
  return { ...result, calls };
}

test("the last ring's renderer renders offline, with the key only in its environment", (t) => {
  const result = render(
    t,
    `echo "$* key=\${SUBSCRIPTION_KEY:-}" >> "$CALLS"
case "$1" in
  image) echo "\${APPRELEASE_IMAGE%:*}@sha256:abc" ;;
  run) mkdir -p "$FLUX_ARTIFACT_DIR" && printf 'spec:\\n  values:\\n    platformProxy:\\n      subscriptionKey: the-key\\n' > "$FLUX_ARTIFACT_DIR/$HELMRELEASE_FILE" ;;
esac`,
  );
  assert.equal(result.status, 0, result.stdout + result.stderr);
  const image = `ghcr.io/altinn/altinn-studio/runtime-apprelease:${LAST_RUNTIME_RING}`;
  assert.equal(pipeline.variables.APPRELEASE_IMAGE, image);
  assert.match(
    result.stdout,
    /^Renderer: ghcr\.io\/altinn\/altinn-studio\/runtime-apprelease@sha256:abc$/m,
  );
  const run = result.calls.find((call) => call.startsWith('run '));
  assert.ok(run, result.calls.join('\n'));
  assert.match(run, new RegExp(` --network none .* --env SUBSCRIPTION_KEY .* ${image} render `));
  assert.match(run, / key=the-key$/);
  assert.equal(run.replace(/ key=the-key$/, '').includes('the-key'), false);
  assert.equal((result.stdout + result.stderr).includes('the-key'), false);
});

test('before the last ring has a renderer, a release with a runtime version fails and says why', (t) => {
  const result = render(t, `echo "$*" >> "$CALLS"; [ "$1" != pull ]`);
  assert.notEqual(result.status, 0);
  assert.match(result.stdout, /is not published\. .* has tagged the last ring\./);
  assert.equal(
    result.calls.some((call) => call.startsWith('run ')),
    false,
  );
});
