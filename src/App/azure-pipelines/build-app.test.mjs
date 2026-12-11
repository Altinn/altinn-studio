import assert from 'node:assert/strict';
import { execFileSync, spawnSync } from 'node:child_process';
import {
  chmodSync,
  cpSync,
  existsSync,
  mkdirSync,
  mkdtempSync,
  readFileSync,
  rmSync,
  writeFileSync,
} from 'node:fs';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { fileURLToPath } from 'node:url';
import { after, test } from 'node:test';

// Runs the pipeline's own step, with a docker that records its arguments and directory and gives the image the base
// image's labels and those it was given. Needs yq, jq and git.
const pipeline = JSON.parse(
  execFileSync('yq', ['-o=json', '.', fileURLToPath(new URL('build-app.yaml', import.meta.url))]),
);
const build = pipeline.jobs[0].steps.find((s) => s.displayName === 'Build docker image');
assert.ok(build?.inputs.script, 'the build step must exist');
const contract = JSON.parse(
  readFileSync(new URL('../../common/app-contract/app-contract.json', import.meta.url), 'utf8'),
);
const baseImages = fileURLToPath(new URL('../base-images', import.meta.url));
const runtimeVersionLabel = contract.imageLabels.runtimeVersion;
const libraryVersionLabel = contract.imageLabels.formsAppLibraryVersion;
const appSpecLabel = contract.imageLabels.appSpec;
const packagingLabel = contract.imageLabels.formsAppPackaging;
const spec =
  '{"apiVersion":"altinn.studio/v1","kind":"App","spec":{"scaling":{"horizontal":{"fixed":{"replicas":2}}}}}';

// The pipeline's repository, as a commit with this checkout's base images, which the build fetches from as it would
// from GitHub.
const studio = mkdtempSync(join(tmpdir(), 'build-app-studio-'));
after(() => rmSync(studio, { recursive: true, force: true }));
cpSync(baseImages, join(studio, 'src', 'App', 'base-images'), { recursive: true });
const git = (...args) => execFileSync('git', ['-C', studio, ...args], { encoding: 'utf8' }).trim();
git('init', '-q');
git('config', 'uploadpack.allowFilter', 'true');
git('add', '.');
git(
  '-c',
  'user.name=test',
  '-c',
  'user.email=test@example.com',
  'commit',
  '-q',
  '-m',
  'base images',
);
const studioCommit = git('rev-parse', 'HEAD');

const fakeDocker = `#!/usr/bin/env node
const { readFileSync, writeFileSync } = require('node:fs');
const [command, ...args] = process.argv.slice(2);
const image = process.env.FAKE_DOCKER_IMAGE;
if (command === 'build') {
  writeFileSync(process.env.FAKE_DOCKER_ARGS, [command, ...args].join('\\n'));
  writeFileSync(process.env.FAKE_DOCKER_DIRECTORY, process.cwd());
  const labels = JSON.parse(process.env.FAKE_BASE_LABELS || '{}');
  args.forEach((arg, i) => {
    if (arg === '--label') {
      const [name, ...value] = args[i + 1].split('=');
      labels[name] = value.join('=');
    }
  });
  writeFileSync(image, Object.keys(labels).length > 0 ? JSON.stringify(labels) : 'null');
} else if (command === 'image' && args[0] === 'inspect') {
  process.stdout.write((process.env.FAKE_INSPECT ?? readFileSync(image, 'utf8')) + '\\n');
}
`;

// The image gets baseLabels, as from a LABEL in the Dockerfile or the base image, unless inspect gives what docker
// image inspect prints instead. The app's Dockerfile is at its root, in App, or missing (null).
function run(t, variables, { baseLabels = {}, inspect, dockerfile = 'Dockerfile' } = {}) {
  const root = mkdtempSync(join(tmpdir(), 'build-app-'));
  t.after(() => rmSync(root, { recursive: true, force: true }));
  mkdirSync(join(root, 'app', 'App'), { recursive: true });
  mkdirSync(join(root, 'agent-temp'));
  if (dockerfile) writeFileSync(join(root, 'app', dockerfile), 'FROM scratch');
  writeFileSync(join(root, 'docker'), fakeDocker);
  chmodSync(join(root, 'docker'), 0o755);

  const macros = {
    APP_COMMIT_ID: join(root, 'app'),
    'Agent.TempDirectory': join(root, 'agent-temp'),
    'Build.Repository.Uri': `file://${studio}`,
    'Build.SourceVersion': studioCommit,
  };
  const script = build.inputs.script.replace(
    /\$\(([A-Za-z_.]+)\)/g,
    (_, name) => macros[name] ?? name,
  );
  const result = spawnSync('bash', ['-c', script], {
    encoding: 'utf8',
    env: {
      ...process.env,
      PATH: `${root}:${process.env.PATH}`,
      APP_MASKINPORTEN_SCOPES: '[]',
      FAKE_DOCKER_ARGS: join(root, 'docker-args'),
      FAKE_DOCKER_DIRECTORY: join(root, 'docker-directory'),
      FAKE_DOCKER_IMAGE: join(root, 'image.json'),
      FAKE_BASE_LABELS: JSON.stringify(baseLabels),
      ...(inspect === undefined ? {} : { FAKE_INSPECT: inspect }),
      ...variables,
    },
  });
  const fetched = existsSync(join(root, 'agent-temp', 'studio'));
  if (result.status !== 0) {
    return { status: result.status, fetched, output: result.stdout + result.stderr };
  }

  const args = readFileSync(join(root, 'docker-args'), 'utf8').trim().split('\n');
  const labels = {};
  args.forEach((arg, i) => {
    if (arg === '--label') {
      const [name, ...value] = args[i + 1].split('=');
      labels[name] = value.join('=');
    }
  });
  const directory = readFileSync(join(root, 'docker-directory'), 'utf8');
  const app = join(root, 'app');
  return {
    status: 0,
    labels,
    args,
    fetched,
    directory: directory === app ? '.' : directory.slice(app.length + 1),
    output: result.stdout + result.stderr,
  };
}

const scopes = { 'studio.altinn.maskinporten.scopes': '[]' };

for (const [release, variables, labels] of [
  ['a Studio from before the runtime versions', {}, {}],
  [
    'a release without a runtime version',
    { APP_FORMS_APP_LIBRARY_VERSION: '8.11.0' },
    { [libraryVersionLabel]: '8.11.0' },
  ],
  [
    'a release with a runtime version',
    { APP_RUNTIME_VERSION: '9', APP_FORMS_APP_LIBRARY_VERSION: '9.0.0', APP_SPEC: spec },
    { [runtimeVersionLabel]: '9', [libraryVersionLabel]: '9.0.0', [appSpecLabel]: spec },
  ],
]) {
  test(`${release} gets the labels Studio gives`, (t) => {
    const result = run(t, variables);

    assert.equal(result.status, 0, result.output);
    assert.deepEqual(result.labels, { ...scopes, ...labels });
  });
}

test('the build stops for a label that the Dockerfile or the base image gives and Studio does not', (t) => {
  const result = run(
    t,
    { APP_FORMS_APP_LIBRARY_VERSION: '8.11.0' },
    { baseLabels: { [runtimeVersionLabel]: '9' } },
  );

  assert.equal(result.status, 1);
  assert.match(
    result.output,
    new RegExp(
      `label ${runtimeVersionLabel.replaceAll('.', '\\.')} .*Dockerfile or the base image`,
    ),
  );
});

test('a label Studio gives replaces the one the Dockerfile or the base image gives', (t) => {
  const result = run(
    t,
    { APP_RUNTIME_VERSION: '9', APP_FORMS_APP_LIBRARY_VERSION: '9.0.0', APP_SPEC: spec },
    { baseLabels: { [runtimeVersionLabel]: '8', [appSpecLabel]: '{}' } },
  );

  assert.equal(result.status, 0, result.output);
  assert.equal(result.labels[runtimeVersionLabel], '9');
});

test('an image without labels passes only when Studio gives none', (t) => {
  assert.equal(run(t, {}, { inspect: 'null' }).status, 0);
  assert.equal(run(t, { APP_FORMS_APP_LIBRARY_VERSION: '8.11.0' }, { inspect: 'null' }).status, 1);
});

test('the app spec on the image is compared exactly', (t) => {
  const tricky =
    '{"apiVersion":"altinn.studio/v1","kind":"App","spec":{"secrets":{"names":["a-$HOME","b\\\\c","\\"q\\"","æ"]}}}';
  const variables = {
    APP_RUNTIME_VERSION: '9',
    APP_FORMS_APP_LIBRARY_VERSION: '9.0.0',
    APP_SPEC: tricky,
  };

  assert.equal(run(t, variables).status, 0);
  const spaced = JSON.stringify({
    ...scopes,
    [runtimeVersionLabel]: '9',
    [libraryVersionLabel]: '9.0.0',
    [appSpecLabel]: tricky.replace(',', ', '),
  });
  assert.equal(run(t, variables, { inspect: spaced }).status, 1);
});

const version9 = {
  APP_RUNTIME_VERSION: '9',
  APP_FORMS_APP_LIBRARY_VERSION: '9.0.0',
  APP_SPEC: spec,
  APP_FORMS_APP_BASE_IMAGE_LINE: '9-11.0',
};

// The job checks nothing out, so its working directory is empty, as before apps could leave out the Dockerfile.
test('the job checks out no repository', () => {
  assert.deepEqual(pipeline.jobs[0].steps[0], { checkout: 'none' });
  assert.equal(pipeline.jobs[0].steps.filter((step) => 'checkout' in step).length, 1);
});

test('an app with a Dockerfile builds with it, and fetches nothing', (t) => {
  for (const [dockerfile, directory] of [
    ['Dockerfile', '.'],
    [join('App', 'Dockerfile'), 'App'],
  ]) {
    const result = run(t, version9, { dockerfile });

    assert.equal(result.status, 0, result.output);
    assert.equal(result.directory, directory);
    assert.equal(result.fetched, false);
    assert.deepEqual(result.args, [
      'build',
      ...Object.entries({
        ...scopes,
        [runtimeVersionLabel]: '9',
        [libraryVersionLabel]: '9.0.0',
        [appSpecLabel]: spec,
      }).flatMap(([name, value]) => ['--label', `${name}=${value}`]),
      '-t',
      'APP_OWNERaltinnregistry01.azurecr.io/APP_OWNER-APP_REPO:TAGNAME',
      '.',
    ]);
  }
});

test("an app on a runtime version without a Dockerfile builds with its line's default, from the pipeline's commit", (t) => {
  const result = run(t, version9, { dockerfile: null });

  assert.equal(result.status, 0, result.output);
  assert.equal(result.directory, '.');
  const file = result.args[result.args.indexOf('--file') + 1];
  assert.ok(
    file.endsWith(join('studio', 'src', 'App', 'base-images', '9-11.0', 'app.Dockerfile')),
    file,
  );
  assert.equal(
    readFileSync(file, 'utf8'),
    readFileSync(join(baseImages, '9-11.0', 'app.Dockerfile'), 'utf8'),
  );
  assert.ok(existsSync(`${file}.dockerignore`));
  assert.equal(result.labels[packagingLabel], 'default');
});

test("an app's own Dockerfile cannot say that the image has the default packaging", (t) => {
  for (const dockerfile of ['Dockerfile', join('App', 'Dockerfile')]) {
    const result = run(t, version9, { dockerfile, baseLabels: { [packagingLabel]: 'default' } });

    assert.equal(result.status, 1, dockerfile);
    assert.match(
      result.output,
      new RegExp(`label ${packagingLabel.replaceAll('.', '\\.')} .*Dockerfile or the base image`),
    );
  }
});

test('an app without a Dockerfile stops the build when Studio has no default for its line', (t) => {
  const result = run(
    t,
    { ...version9, APP_FORMS_APP_BASE_IMAGE_LINE: '9-99.0' },
    { dockerfile: null },
  );

  assert.equal(result.status, 1);
  assert.match(result.output, /no default one for 9-99\.0/);
});

// Designer refuses such a release. A Designer from before it gives no line.
test('an app without a Dockerfile stops the build when Designer gives no line', (t) => {
  const result = run(t, { ...version9, APP_FORMS_APP_BASE_IMAGE_LINE: '' }, { dockerfile: null });

  assert.equal(result.status, 1);
  assert.equal(result.fetched, false);
  assert.match(result.output, /The app has no Dockerfile\./);
});

test('an app without a runtime version and without a Dockerfile stops the build', (t) => {
  const result = run(t, { APP_FORMS_APP_LIBRARY_VERSION: '8.11.0' }, { dockerfile: null });

  assert.equal(result.status, 1);
  assert.match(result.output, /The app has no Dockerfile\./);
});
