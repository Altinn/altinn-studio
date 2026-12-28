import assert from 'node:assert/strict';
import { execFileSync, spawn } from 'node:child_process';
import { once } from 'node:events';
import {
  existsSync,
  mkdirSync,
  mkdtempSync,
  readdirSync,
  readFileSync,
  rmSync,
  writeFileSync,
} from 'node:fs';
import { createServer } from 'node:https';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { fileURLToPath } from 'node:url';
import { after, test } from 'node:test';

// Runs the pipelines' own steps that authenticate with the deploy token, with git against a local Gitea and another
// host. Needs yq, git and openssl.
const pipeline = (name) =>
  JSON.parse(
    execFileSync('yq', ['-o=json', '.', fileURLToPath(new URL(name, import.meta.url))], {
      encoding: 'utf8',
    }),
  );
const deployPipeline = pipeline('deploy-app.yaml');
const steps = Object.entries({
  build: pipeline('build-app.yaml').jobs[0].steps,
  deploy: deployPipeline.steps,
}).flatMap(([name, all]) =>
  all
    .filter((step) => step.inputs?.script?.includes('$(APP_DEPLOY_TOKEN)'))
    .map((step) => ({ name: `${name}: ${step.displayName}`, script: step.inputs.script })),
);

const root = mkdtempSync(join(tmpdir(), 'git-auth-'));
after(() => rmSync(root, { recursive: true, force: true }));

const [key, cert] = ['key.pem', 'cert.pem'].map((file) => join(root, file));
const request = 'req -x509 -newkey rsa:2048 -nodes -days 1 -subj /CN=localhost'.split(' ');
execFileSync('openssl', [...request, '-keyout', key, '-out', cert], { stdio: 'ignore' });

// Serves a folder of bare repositories as static files, which git can clone from.
const token = 'deploy-token';
async function serve(folder, { authenticate }) {
  const tokens = [];
  const server = createServer({ key: readFileSync(key), cert: readFileSync(cert) }, (req, res) => {
    tokens.push(req.headers['x-api-key']);
    const file = join(folder, new URL(req.url, 'https://localhost').pathname);
    if (authenticate && req.headers['x-api-key'] !== token) res.writeHead(401).end();
    else if (!existsSync(file)) res.writeHead(404).end();
    else res.end(readFileSync(file));
  });
  server.listen(0);
  await once(server, 'listening');
  after(() => server.close());
  return { tokens, port: server.address().port };
}

// A bare repository with the submodules given as { path: { url, commit } }. Returns the commit before the latest one,
// which the steps have to fetch after they clone.
function repository(path, submodules = {}) {
  const work = mkdtempSync(join(root, 'work-'));
  const git = (...args) => execFileSync('git', ['-C', work, ...args], { encoding: 'utf8' }).trim();
  git('init', '-q');
  writeFileSync(join(work, 'file'), path);
  for (const [name, { url }] of Object.entries(submodules)) {
    git('config', '-f', '.gitmodules', `submodule.${name}.path`, name);
    git('config', '-f', '.gitmodules', `submodule.${name}.url`, url);
  }
  git('add', '.');
  for (const [name, { commit }] of Object.entries(submodules)) {
    git('update-index', '--add', '--cacheinfo', `160000,${commit},${name}`);
  }
  const identity = ['-c', 'user.name=test', '-c', 'user.email=test@example.com'];
  git(...identity, 'commit', '-q', '-m', 'first');
  git(...identity, 'commit', '-q', '--allow-empty', '-m', 'latest');
  execFileSync('git', ['clone', '-q', '--bare', work, path]);
  execFileSync('git', ['-C', path, 'update-server-info']);
  return git('rev-parse', 'HEAD~1');
}

// The steps below run only the git calls their variables lead to, so this reads every line of every pipeline here.
test('the pipelines use the deploy token only in the ways that keep it to Gitea', () => {
  const allowed = [
    'git -c http.https://$GITEA_ENVIRONMENT/.extraHeader="$(APP_AUTH_HEADER_NAME): $(APP_DEPLOY_TOKEN)" ',
    ' https://$(APP_DEPLOY_TOKEN)@$GITEA_ENVIRONMENT/',
  ];
  const folder = fileURLToPath(new URL('.', import.meta.url));
  const others = readdirSync(folder)
    .filter((file) => /\.ya?ml$/.test(file))
    .flatMap((file) =>
      readFileSync(join(folder, file), 'utf8')
        .split('\n')
        .map((line, i) => ({ line: line.trim(), at: `${file}:${i + 1}` })),
    )
    .filter(({ line }) => !line.startsWith('#'))
    .filter(({ line }) =>
      /APP_DEPLOY_TOKEN|http\.extraHeader/i.test(
        allowed.reduce((rest, use) => rest.replaceAll(use, ''), line),
      ),
    );

  assert.deepEqual(
    others,
    [],
    `Git sends http.extraHeader to every host, submodules' too. Give git the token in one of these ways:\n${allowed.join('\n')}`,
  );
});

test('the steps that use the deploy token are the ones tested here', () => {
  assert.deepEqual(
    steps.map((step) => step.name),
    ['build: Pull Repo', 'deploy: Pull Repo', 'deploy: Pull GitOps directory'],
  );
});

for (const { name, script } of steps) {
  test(`${name} gives the deploy token to Gitea, and not to the host of a submodule`, async () => {
    const folder = mkdtempSync(join(root, 'hosts-'));
    const gitea = await serve(join(folder, 'gitea'), { authenticate: true });
    const other = await serve(join(folder, 'other'), { authenticate: false });
    const onGitea = repository(join(folder, 'gitea/repos/ttd/shared'));
    const onOther = repository(join(folder, 'other/library'));
    const commit = repository(join(folder, 'gitea/repos/ttd/app'), {
      shared: { url: '../shared', commit: onGitea },
      library: { url: `https://127.0.0.1:${other.port}/library`, commit: onOther },
    });
    repository(join(folder, 'gitea/repos/als/ttd-gitops'));

    const variables = {
      ...deployPipeline.variables,
      APP_AUTH_HEADER_NAME: 'X-Api-Key',
      APP_DEPLOY_TOKEN: token,
      APP_COMMIT_ID: commit,
      APP_OWNER: 'ttd',
      APP_REPO: 'app',
      GITEA_ENVIRONMENT: `localhost:${gitea.port}/repos`,
    };
    const cwd = join(folder, 'job');
    mkdirSync(cwd);
    const child = spawn(
      'bash',
      ['-c', script.replace(/\$\(([A-Z_]+)\)/g, (macro, variable) => variables[variable] ?? macro)],
      {
        cwd,
        env: {
          ...process.env,
          ...variables,
          GIT_SSL_NO_VERIFY: 'true',
          GIT_TERMINAL_PROMPT: '0',
          NO_PROXY: '*',
          no_proxy: '*',
        },
      },
    );
    let output = '';
    child.stdout.on('data', (data) => (output += data));
    child.stderr.on('data', (data) => (output += data));
    const [status] = await once(child, 'close');

    assert.equal(status, 0, output);
    assert.ok(gitea.tokens.length > 0);
    assert.deepEqual([...new Set(gitea.tokens)], [token]);
    if (name.endsWith('Pull Repo')) {
      assert.ok(existsSync(join(cwd, commit, 'shared', 'file')), output);
      assert.ok(existsSync(join(cwd, commit, 'library', 'file')), output);
      assert.deepEqual([...new Set(other.tokens)], [undefined]);
    }
  });
}
