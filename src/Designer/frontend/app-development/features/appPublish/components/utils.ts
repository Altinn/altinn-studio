import type { AppRelease } from 'app-shared/types/AppRelease';
import { BuildResult, BuildStatus } from 'app-shared/types/Build';
import type { BuildAppStatus } from 'app-shared/types/AppStatus';

export const appStatusTextKeys: Record<BuildAppStatus, string> = {
  UnderDevelopment: 'app_create_release.app_status_under_development',
  Completed: 'app_create_release.app_status_completed',
};

export function versionNameValid(releases: AppRelease[], tagName: string): boolean {
  if (
    releases.find(
      (r) =>
        r.tagName.toLowerCase() === tagName.trim() &&
        (r.build.result === BuildResult.succeeded || r.build.status === BuildStatus.inProgress),
    )
  ) {
    return false;
  }

  if (tagName[0] === '.' || tagName[0] === '-') {
    return false;
  }
  if (!tagName.match(new RegExp('^[a-z0-9.-]*$'))) {
    return false;
  }
  return tagName.length <= 128;
}
