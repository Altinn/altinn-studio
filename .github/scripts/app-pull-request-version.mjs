// Prints the version of a pull request build of the app libraries, from the commit and the last app release tag
// before it: the patch after the tag's version, with a prerelease that names the pull request and the commit.
//
//   node app-pull-request-version.mjs --pull-request 22471 --commit 4918d52e82...   ->  9.0.1-pr.22471.g4918d52e
//
// The patch after the tag sorts after every prerelease of the tag's version. A runtime version's library versions
// start at a prerelease or a release of the major, so a pull request build lands in the runtime version of the
// libraries it is built from. Any 9.0.0-pr.* would sort before 9.0.0-rc.1, where runtime version 9 starts.
//
// The commit is prefixed with g, as git describe does, since NuGet refuses an identifier of only digits that starts
// with a zero.
//
// Runs git in the working directory, which needs the commit's history and the app tags.

import { execFileSync } from 'node:child_process';
import { parseArgs } from 'node:util';

const tagPrefix = 'app/v';

function pullRequestVersion({ releaseTag, pullRequest, commit }) {
  const core = /^app\/v(\d+)\.(\d+)\.(\d+)(?:[-+].*)?$/.exec(releaseTag);
  if (!core) {
    throw new Error(`${releaseTag} is not an app release tag`);
  }
  if (!/^[1-9]\d*$/.test(pullRequest)) {
    throw new Error(`${pullRequest} is not a pull request number`);
  }
  if (!/^[0-9a-f]{40}$/.test(commit)) {
    throw new Error(`${commit} is not a full commit hash`);
  }

  const [, major, minor, patch] = core;
  return `${major}.${minor}.${Number(patch) + 1}-pr.${pullRequest}.g${commit.slice(0, 8)}`;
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
