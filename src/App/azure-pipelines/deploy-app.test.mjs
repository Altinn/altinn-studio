import assert from 'node:assert/strict';
import { execFileSync, spawnSync } from 'node:child_process';
import {
  chmodSync,
  existsSync,
  mkdtempSync,
  mkdirSync,
  readFileSync,
  readdirSync,
  rmSync,
  writeFileSync,
} from 'node:fs';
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

// The platform default for tt02, merged below the app's own values.
const tt02Defaults = { autoscaling: { replicas: { min: 1 } } };

for (const nested of [false, true]) {
  test(`missing environment file preserves ${nested ? 'nested' : 'flat'} shared values`, (t) => {
    const values = { replicaCount: 2, resources: { requests: { cpu: '50m' } } };
    assert.deepEqual(
      successful(deploy(t, { 'values.yaml': nested ? { deployment: values } : values })),
      { ...tt02Defaults, ...values },
    );
  });
}

test('missing both files leaves platform overrides intact', (t) => {
  const overrides = { image: { tag: 'release' } };
  assert.deepEqual(successful(deploy(t, {}, 'tt02', overrides)), {
    ...tt02Defaults,
    ...overrides,
  });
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
    { ...tt02Defaults, replicaCount: 1 },
  );
});

test('empty environment file preserves shared values', (t) => {
  assert.deepEqual(
    successful(
      deploy(t, { 'values.yaml': { replicaCount: 2 }, 'values.tt02.yaml': '# no overrides\n' }),
    ),
    { ...tt02Defaults, replicaCount: 2 },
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
    ...tt02Defaults,
    service: { name: 'platform-service', internalPort: 5005 },
    ingressRoute: overrides.ingressRoute,
    customIngressRoutes: customIngress,
  });
});

for (const [environment, files, replicas] of [
  ['tt02', {}, { min: 1 }],
  [
    'tt02',
    { 'values.yaml': { deployment: { autoscaling: { replicas: { min: 2 } } } } },
    { min: 2 },
  ],
  [
    'tt02',
    { 'values.tt02.yaml': { autoscaling: { replicas: { min: 3, max: 4 } } } },
    { min: 3, max: 4 },
  ],
  ['tt02', { 'values.yaml': { autoscaling: { replicas: { max: 1 } } } }, { min: 1, max: 1 }],
  ['production', {}, undefined],
  ['yt01', {}, undefined],
]) {
  test(`${environment} with ${Object.keys(files).join(', ') || 'no values files'} gets ${replicas ? `replicas ${JSON.stringify(replicas)}` : 'no replicas default'}`, (t) => {
    assert.deepEqual(successful(deploy(t, files, environment)).autoscaling?.replicas, replicas);
  });
}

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
    { ...tt02Defaults, replicaCount: 2 },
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

function generateOverrides(t, variables = {}) {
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
      APP_COMMIT_ID: '4b825dc642cb6eb9a060e54bf8d69288fbee4904',
      DEPLOYMENT_ID: '42',
      BUILD_BUILDID: '1234',
      STUDIO_ENVIRONMENT: 'prod',
      SUBSCRIPTION_KEY: 'made-up-subscription-key',
      ...variables,
    },
  });
  assert.equal(result.status, 0, result.stdout + result.stderr);
  const key = variables.SUBSCRIPTION_KEY ?? 'made-up-subscription-key';
  if (key) {
    assert.equal((result.stdout + result.stderr).includes(key), false, 'the log shows the key');
  }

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

for (const environment of ['tt02', 'production']) {
  test(`a release without a runtime version names the app as one with a runtime version does: ${environment}`, (t) => {
    const expected = {
      org: 'ttd',
      name: 'my-app',
      version: '9cf6fc1',
      environment,
      commit: '4b825dc642cb6eb9a060e54bf8d69288fbee4904',
    };
    const overrides = generateOverrides(t, { APP_ENVIRONMENT: environment });
    assert.deepEqual(overrides.app, expected);
    // The app's own values cannot change them.
    const own = {
      app: { org: 'other', name: 'other', version: 'other', environment: 'other', commit: 'other' },
    };
    for (const values of [own, { deployment: own }]) {
      const files = { 'values.yaml': values, [`values.${environment}.yaml`]: values };
      assert.deepEqual(successful(deploy(t, files, environment, overrides)).app, expected);
    }
  });
}

// The value stays a string, also when YAML would read the key as a number or a boolean. An empty key gives no Secret.
for (const key of [
  '0a1b2c3d4e5f60718293a4b5c6d7e8f9',
  '12e45678901234567890123456789012',
  '1234',
  'true',
  '',
]) {
  test(`a release without a runtime version gives the platform proxy its key: ${JSON.stringify(key)}`, (t) => {
    const overrides = generateOverrides(t, { SUBSCRIPTION_KEY: key });
    assert.deepEqual(overrides.platformProxy, { subscriptionKey: key });
    // The app's own values cannot change it.
    const own = { platformProxy: { subscriptionKey: 'made-up-app-key' } };
    for (const values of [own, { deployment: own }]) {
      const result = deploy(
        t,
        { 'values.yaml': values, 'values.tt02.yaml': values },
        'tt02',
        overrides,
      );
      assert.deepEqual(successful(result).platformProxy, { subscriptionKey: key });
      if (key) {
        assert.equal((result.stdout + result.stderr).includes(key), false, 'the log shows the key');
      }
    }
  });
}

// Azure Pipelines writes the value of a $(NAME) macro into the script, which the log can show. A script reads the key
// from its environment instead.
test('no step writes the subscription key into its script', () => {
  for (const step of pipeline.steps) {
    const script = step.inputs?.script ?? step.inputs?.inlineScript ?? step.inputs?.Inline ?? '';
    assert.equal(script.includes('$(SUBSCRIPTION_KEY)'), false, step.displayName);
  }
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

// Exercise the pipeline's shell with a registry client double. Docker is deliberately unusable.
const labelsStep = pipeline.steps.find(
  (s) => s.displayName === 'Read app image labels from registry',
);
const renderStep = pipeline.steps.find(
  (s) => s.displayName === 'Render the HelmRelease of a release with a runtime version',
);
assert.ok(labelsStep?.inputs.inlineScript);
assert.ok(renderStep?.inputs.script);

function registryFixture(t) {
  const dir = mkdtempSync(join(tmpdir(), 'deployment-registry-'));
  t.after(() => rmSync(dir, { recursive: true, force: true }));
  const bin = join(dir, 'bin');
  mkdirSync(bin);
  const writeTool = (name, script) => {
    writeFileSync(join(bin, name), script);
    chmodSync(join(bin, name), 0o755);
  };
  writeTool('docker', '#!/bin/sh\necho "Docker must not be called" >&2\nexit 99\n');
  writeTool(
    'az',
    `#!/usr/bin/env node
const fs = require('node:fs');
const args = process.argv.slice(2);
fs.appendFileSync(process.env.CALLS, JSON.stringify(['az', ...args]) + '\\n');
if (!args.includes('--expose-token') || process.env.FAIL_AZ === 'true') process.exit(1);
process.stdout.write('test-access-token\\n');
`,
  );
  writeTool(
    'crane',
    `#!/usr/bin/env node
const fs = require('node:fs');
const args = process.argv.slice(2);
fs.appendFileSync(process.env.CALLS, JSON.stringify(['crane', ...args]) + '\\n');
if (process.env.FAIL_CRANE === args[0]) process.exit(1);
switch (args[0]) {
  case 'auth':
    if (!args.includes('--password-stdin')) process.exit(2);
    if (fs.readFileSync(0, 'utf8').trim() !== 'test-access-token') process.exit(3);
    fs.writeFileSync(process.env.DOCKER_CONFIG + '/config.json', '{}');
    fs.writeFileSync('auth-dir', process.env.DOCKER_CONFIG);
    break;
  case 'config': process.stdout.write(process.env.IMAGE_CONFIG); break;
  case 'digest': process.stdout.write('ghcr.io/altinn/altinn-studio/runtime-apprelease@sha256:abc'); break;
  case 'export': process.stdout.write(fs.readFileSync(process.env.RENDERER_TAR)); break;
  default: process.exit(4);
}
`,
  );
  function run(script, overrides = {}) {
    const result = spawnSync('bash', ['-c', script], {
      cwd: dir,
      encoding: 'utf8',
      env: {
        ...process.env,
        ...pipeline.variables,
        PATH: `${bin}:${process.env.PATH}`,
        DOCKER_HOST: 'unix:///no-docker-daemon.sock',
        AGENT_TEMPDIRECTORY: dir,
        DEPLOY_AGENT_PLATFORM: 'linux/amd64',
        CALLS: join(dir, 'calls'),
        APP_OWNER: 'ttd',
        APP_REPO: 'my-app',
        RELEASE_NAME: 'ttd-my-app',
        TAGNAME: '9cf6fc1',
        APP_COMMIT_ID: '4b825dc642cb6eb9a060e54bf8d69288fbee4904',
        APP_ENVIRONMENT: 'tt02',
        STUDIO_ENVIRONMENT: 'prod',
        DEPLOYMENT_ID: '42',
        BUILD_BUILDID: '1234',
        IMAGE_CONFIG: JSON.stringify({ config: {} }),
        ...overrides,
      },
    });
    const calls = existsSync(join(dir, 'calls'))
      ? readFileSync(join(dir, 'calls'), 'utf8').trim().split('\n').map(JSON.parse)
      : [];
    return { ...result, calls, dir };
  }
  return { dir, run, writeTool };
}

function readLabels(t, config, overrides = {}) {
  const fixture = registryFixture(t);
  return fixture.run(labelsStep.inputs.inlineScript, {
    IMAGE_CONFIG: JSON.stringify(config),
    ...overrides,
  });
}

test('labels come from the image config without downloading app layers or using Docker', (t) => {
  const contract = JSON.parse(
    readFileSync(new URL('../../common/app-contract/app-contract.json', import.meta.url), 'utf8'),
  );
  const labels = {
    [contract.imageLabels.runtimeVersion]: '9',
    'studio.altinn.maskinporten.scopes': '["altinn:serviceowner/instances.read"]',
  };
  const result = readLabels(t, { config: { Labels: labels } });
  assert.equal(result.status, 0, result.stdout + result.stderr);
  assert.match(result.stdout, /^##vso\[task\.setvariable variable=RUNTIME_VERSION;\]9$/m);
  assert.deepEqual(JSON.parse(readFileSync(join(result.dir, 'image-labels.json'))), labels);
  assert.deepEqual(
    result.calls.filter(([tool]) => tool === 'crane'),
    [
      [
        'crane',
        'auth',
        'login',
        'ttdaltinnregistry01.azurecr.io',
        '--username',
        '00000000-0000-0000-0000-000000000000',
        '--password-stdin',
      ],
      [
        'crane',
        'config',
        '--platform',
        'linux/amd64',
        'ttdaltinnregistry01.azurecr.io/ttd-my-app:9cf6fc1',
      ],
    ],
  );
  assert.ok(result.calls.find(([tool]) => tool === 'az').includes('--expose-token'));
  assert.equal((result.stdout + result.stderr).includes('test-access-token'), false);
  assert.equal(existsSync(readFileSync(join(result.dir, 'auth-dir'), 'utf8')), false);
});

for (const config of [
  { config: {} },
  { config: { Labels: null } },
  { config: { Labels: {} } },
  { config: { Labels: { 'studio.altinn.maskinporten.scopes': '' } } },
]) {
  test(`older images retain empty scopes: ${JSON.stringify(config)}`, (t) => {
    const result = readLabels(t, config);
    assert.equal(result.status, 0, result.stdout + result.stderr);
    assert.match(result.stdout, /variable=APP_MASKINPORTEN_SCOPES_JSON;\]\[\]/);
  });
}

for (const overrides of [
  { FAIL_AZ: 'true' },
  { FAIL_CRANE: 'auth' },
  { FAIL_CRANE: 'config' },
  { IMAGE_CONFIG: 'not-json' },
  { IMAGE_CONFIG: 'null' },
  { IMAGE_CONFIG: '{"config":{"Labels":false}}' },
]) {
  test(`registry failures stop deployment instead of dropping scopes: ${JSON.stringify(overrides)}`, (t) => {
    const result = readLabels(t, { config: {} }, overrides);
    assert.notEqual(result.status, 0);
    assert.doesNotMatch(result.stdout, /task.setvariable variable=APP_MASKINPORTEN_SCOPES_JSON/);
    assert.equal(existsSync(join(result.dir, 'image-labels.json')), false);
    if (existsSync(join(result.dir, 'auth-dir'))) {
      assert.equal(existsSync(readFileSync(join(result.dir, 'auth-dir'), 'utf8')), false);
    }
  });
}

for (const scopes of ['null', '{}', '[""]', '["has whitespace"]', '[] []', '[1]']) {
  test(`invalid scopes still fail: ${scopes}`, (t) => {
    const result = readLabels(t, {
      config: { Labels: { 'studio.altinn.maskinporten.scopes': scopes } },
    });
    assert.notEqual(result.status, 0);
    assert.doesNotMatch(result.stdout, /task.setvariable variable=APP_MASKINPORTEN_SCOPES_JSON/);
  });
}

function render(t, overrides = {}, binary) {
  const fixture = registryFixture(t);
  const renderer = join(fixture.dir, 'apprelease');
  writeFileSync(
    renderer,
    binary ??
      `#!/bin/sh
printf '%s\\n' "$@" > renderer-args
printf '%s' "$SUBSCRIPTION_KEY" > renderer-key
[ -z "\${SHOULD_NOT_REACH_RENDERER:-}" ] || exit 2
[ -z "\${DOCKER_CONFIG:-}" ] || exit 3
mkdir -p flux-artifact
printf 'spec:\\n  values:\\n    platformProxy:\\n      subscriptionKey: the-key\\n' > flux-artifact/helmrelease.yaml
`,
  );
  const archive = join(fixture.dir, 'renderer.tar');
  execFileSync('tar', ['-cf', archive, '-C', fixture.dir, 'apprelease']);
  return fixture.run(renderStep.inputs.script, {
    IMAGE_CONFIG: JSON.stringify({ os: 'linux', architecture: 'amd64' }),
    RENDERER_TAR: archive,
    SUBSCRIPTION_KEY: 'the-key',
    SHOULD_NOT_REACH_RENDERER: 'agent-credential',
    ...overrides,
  });
}

test("the ring's renderer is extracted by digest and run with only its required environment", (t) => {
  const result = render(t);
  assert.equal(result.status, 0, result.stdout + result.stderr);
  const image = `ghcr.io/altinn/altinn-studio/runtime-apprelease:${LAST_RUNTIME_RING}`;
  const ref = 'ghcr.io/altinn/altinn-studio/runtime-apprelease@sha256:abc';
  assert.equal(pipeline.variables.APPRELEASE_IMAGE, image);
  assert.deepEqual(result.calls, [
    ['crane', 'digest', '--full-ref', '--platform', 'linux/amd64', image],
    ['crane', 'config', ref],
    ['crane', 'export', ref, '-'],
  ]);
  assert.ok(result.stdout.includes(`Renderer: ${ref}`));
  const args = readFileSync(join(result.dir, 'renderer-args'), 'utf8').trim().split('\n');
  assert.equal(args[0], 'render');
  assert.ok(args.includes('image-labels.json'));
  assert.ok(args.includes('--deployment-id'));
  assert.equal(args[args.indexOf('--commit') + 1], '4b825dc642cb6eb9a060e54bf8d69288fbee4904');
  assert.equal(readFileSync(join(result.dir, 'renderer-key'), 'utf8'), 'the-key');
  assert.equal(args.includes('the-key'), false);
  assert.equal((result.stdout + result.stderr).includes('the-key'), false);
  assert.deepEqual(
    readdirSync(result.dir).filter((name) => name.startsWith('apprelease.')),
    [],
  );
});

// The renderer gets the service owners' other names only when the pipeline has them, so a renderer without the flag
// still runs.
test("the renderer gets the service owners' other names when the pipeline has them", (t) => {
  const names = '{"ttd":["example-owner"]}';
  const withNames = render(t, { SERVICE_OWNER_HOST_NAMES: names });
  assert.equal(withNames.status, 0, withNames.stdout + withNames.stderr);
  const args = readFileSync(join(withNames.dir, 'renderer-args'), 'utf8').trim().split('\n');
  assert.equal(args[args.indexOf('--service-owner-host-names') + 1], names);

  const without = render(t);
  assert.equal(without.status, 0, without.stdout + without.stderr);
  const plain = readFileSync(join(without.dir, 'renderer-args'), 'utf8').trim().split('\n');
  assert.equal(plain.includes('--service-owner-host-names'), false);
});

test('an unpublished renderer fails before rendering', (t) => {
  const result = render(t, { FAIL_CRANE: 'digest' });
  assert.notEqual(result.status, 0);
  assert.match(result.stdout, /is not available\. .* has tagged the last ring\./);
  assert.equal(existsSync(join(result.dir, 'renderer-args')), false);
});

for (const overrides of [
  { FAIL_CRANE: 'export' },
  { IMAGE_CONFIG: '{"os":"linux","architecture":"arm64"}' },
]) {
  test(`an unusable renderer fails before execution: ${JSON.stringify(overrides)}`, (t) => {
    const result = render(t, overrides);
    assert.notEqual(result.status, 0);
    assert.equal(existsSync(join(result.dir, 'renderer-args')), false);
  });
}

test('renderer validation errors fail the deployment', (t) => {
  const result = render(t, {}, '#!/bin/sh\nexit 7\n');
  assert.equal(result.status, 7);
});

for (const name of ['Push OCI artifact to ACR', 'Push sync-root OCI artifact to ACR']) {
  for (const failPush of [false, true]) {
    test(`${name} uses registry credentials and cleans up (failPush=${failPush})`, (t) => {
      const fixture = registryFixture(t);
      mkdirSync(join(fixture.dir, 'gitops'));
      fixture.writeTool('rsync', '#!/bin/sh\nexit 0\n');
      fixture.writeTool('git', '#!/bin/sh\necho test-commit\n');
      fixture.writeTool(
        'flux',
        `#!/bin/sh
set -eu
test -f "$DOCKER_CONFIG/config.json"
case " $* " in *" --provider azure "*) exit 2;; esac
echo "$1" >> operations
if [ "$1" = push ] && [ "$FAIL_PUSH" = true ]; then exit 7; fi
`,
      );
      const step = pipeline.steps.find((s) => s.displayName === name);
      const result = fixture.run(step.inputs.inlineScript, {
        FAIL_PUSH: String(failPush),
        GITEA_ENVIRONMENT: 'gitea.example',
      });
      assert.equal(result.status, failPush ? 7 : 0, result.stderr);
      assert.equal(
        readFileSync(join(result.dir, 'operations'), 'utf8'),
        failPush ? 'push\n' : 'push\ntag\n',
      );
      assert.equal(existsSync(readFileSync(join(result.dir, 'auth-dir'), 'utf8')), false);
    });
  }
}

for (const name of ['Install registry client', 'Install Flux CLI']) {
  test(`${name} rejects a corrupt download before adding it to PATH`, (t) => {
    const fixture = registryFixture(t);
    fixture.writeTool('curl', '#!/bin/sh\nfor last; do :; done\nprintf corrupt > "$last"\n');
    const installer = pipeline.steps.find((step) => step.displayName === name);
    const result = fixture.run(installer.inputs.script);
    assert.notEqual(result.status, 0);
    assert.doesNotMatch(result.stdout, /task.prependpath/);
  });
}

test('deploy steps do not invoke Docker or daemon-based ACR login', () => {
  for (const step of pipeline.steps) {
    assert.doesNotMatch(step.task ?? '', /^Docker@/);
    const script = step.inputs?.script ?? step.inputs?.inlineScript ?? '';
    assert.doesNotMatch(script, /^\s*docker\s/m);
    for (const line of script.split('\n').filter((line) => /^\s*az acr login\b/.test(line))) {
      assert.ok(line.includes('--expose-token'));
    }
  }
});
