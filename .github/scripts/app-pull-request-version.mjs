// Prints the version of a pull request build of the app libraries, from the commit and the last app release tag
// before it. The version sorts after that release and before the next, as PackageVersioning.props does for local
// builds, with a prerelease that names the pull request and the commit:
//
//   after app/v9.0.0-preview.17   9.0.0-preview.17.pr.22471.g4918d52e
//   after app/v9.0.0              9.0.1-pr.22471.g4918d52e
//
// The commit is prefixed with g, as git describe does, since NuGet refuses an identifier of only digits that starts
// with a zero.
//
// Runs git in the working directory, which needs the commit's history and the app tags.

import { execFileSync } from 'node:child_process';
import { parseArgs } from 'node:util';

const tagPrefix = 'app/v';

function pullRequestVersion({ releaseTag, pullRequest, commit }) {
  const release = /^app\/v(\d+)\.(\d+)\.(\d+)(?:-([0-9A-Za-z.-]+))?$/.exec(releaseTag);
  if (!release) {
    throw new Error(`${releaseTag} is not an app release tag`);
  }
  if (!/^[1-9]\d*$/.test(pullRequest)) {
    throw new Error(`${pullRequest} is not a pull request number`);
  }
  if (!/^[0-9a-f]{40}$/.test(commit)) {
    throw new Error(`${commit} is not a full commit hash`);
  }

  const [, major, minor, patch, preRelease] = release;
  const build = `pr.${pullRequest}.g${commit.slice(0, 8)}`;
  return preRelease
    ? `${major}.${minor}.${patch}-${preRelease}.${build}`
    : `${major}.${minor}.${Number(patch) + 1}-${build}`;
}

function git(...args) {
  return execFileSync('git', args, { encoding: 'utf8' }).trim();
}

function main() {
  const { values } = parseArgs({
    options: {
      'pull-request': { type: 'string' },
      commit: { type: 'string' },
    },
  });
  if (!values['pull-request'] || !values.commit) {
    throw new Error('usage: app-pull-request-version.mjs --pull-request <number> --commit <sha>');
  }

  const commit = git('rev-parse', '--verify', `${values.commit}^{commit}`);
  const releaseTag = git(
    'describe',
    '--tags',
    '--abbrev=0',
    '--match',
    `${tagPrefix}[0-9]*`,
    commit,
  );
  console.log(pullRequestVersion({ releaseTag, pullRequest: values['pull-request'], commit }));
}

main();
