import assert from 'node:assert/strict';
import { execFileSync, spawnSync } from 'node:child_process';
import { chmodSync, mkdirSync, mkdtempSync, readFileSync, rmSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { fileURLToPath } from 'node:url';
import { test } from 'node:test';

// Runs the pipeline's own step, with a docker that records its arguments. Needs yq.
const pipeline = JSON.parse(
  execFileSync('yq', ['-o=json', '.', fileURLToPath(new URL('build-app.yaml', import.meta.url))]),
);
const build = pipeline.jobs[0].steps.find((s) => s.displayName === 'Build docker image');
assert.ok(build?.inputs.script, 'the build step must exist');
const contract = JSON.parse(
  readFileSync(new URL('../../common/app-contract/app-contract.json', import.meta.url), 'utf8'),
);
const runtimeVersionLabel = contract.imageLabels.runtimeVersion;
const libraryVersionLabel = contract.imageLabels.formsAppLibraryVersion;
const appSpecLabel = contract.imageLabels.appSpec;
const spec =
  '{"apiVersion":"altinn.studio/v1","kind":"App","spec":{"scaling":{"horizontal":{"fixed":{"replicas":2}}}}}';

function run(t, variables) {
  const root = mkdtempSync(join(tmpdir(), 'build-app-'));
  t.after(() => rmSync(root, { recursive: true, force: true }));
  mkdirSync(join(root, 'app'));
  writeFileSync(join(root, 'app', 'Dockerfile'), 'FROM scratch');
  writeFileSync(join(root, 'docker'), `#!/bin/sh\nprintf '%s\\n' "$@" > "${root}/docker-args"\n`);
  chmodSync(join(root, 'docker'), 0o755);

  const script = build.inputs.script.replace(/\$\(([A-Za-z_.]+)\)/g, (_, name) =>
    name === 'APP_COMMIT_ID' ? join(root, 'app') : name,
  );
  const result = spawnSync('bash', ['-c', script], {
    encoding: 'utf8',
    env: {
      ...process.env,
      PATH: `${root}:${process.env.PATH}`,
      APP_MASKINPORTEN_SCOPES: '[]',
      ...variables,
    },
  });
  if (result.status !== 0) {
    return { status: result.status, output: result.stdout + result.stderr };
  }

  const args = readFileSync(join(root, 'docker-args'), 'utf8').trim().split('\n');
  const labels = {};
  args.forEach((arg, i) => {
    if (arg === '--label') {
      const [name, ...value] = args[i + 1].split('=');
      labels[name] = value.join('=');
    }
  });
  return { status: 0, labels };
}

test('a release without a runtime version gets no runtime version label', (t) => {
  const result = run(t, { APP_FORMS_APP_LIBRARY_VERSION: '8.11.0' });

  assert.deepEqual(result.labels, {
    'studio.altinn.maskinporten.scopes': '[]',
    [libraryVersionLabel]: '8.11.0',
  });
});

test('a build that Studio gives a runtime version records it and the app spec', (t) => {
  const result = run(t, {
    APP_RUNTIME_VERSION: '9',
    APP_FORMS_APP_LIBRARY_VERSION: '9.0.0',
    APP_SPEC: spec,
  });

  assert.equal(result.labels[runtimeVersionLabel], '9');
  assert.equal(result.labels[libraryVersionLabel], '9.0.0');
  assert.equal(result.labels[appSpecLabel], spec);
});

test('the build stops for a runtime version without an app spec', (t) => {
  const result = run(t, { APP_RUNTIME_VERSION: '9' });

  assert.equal(result.status, 1);
  assert.match(result.output, /##\[error\]A release with a runtime version needs its app spec/);
});

test('the build stops for an app spec without a runtime version', (t) => {
  const result = run(t, { APP_SPEC: spec });

  assert.equal(result.status, 1);
  assert.match(result.output, /##\[error\]A release without a runtime version has no app spec/);
});

test('a build from an older Studio, without the variables, gets only the scopes', (t) => {
  const result = run(t, {});

  assert.deepEqual(result.labels, { 'studio.altinn.maskinporten.scopes': '[]' });
});

test('the build stops for a runtime version that is not a number', (t) => {
  const result = run(t, { APP_RUNTIME_VERSION: '9 --label x=y', APP_SPEC: spec });

  assert.equal(result.status, 1);
  assert.match(result.output, /##\[error\]Invalid runtime version/);
});
