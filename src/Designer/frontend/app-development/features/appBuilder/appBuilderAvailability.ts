import type { AppVersion } from 'app-shared/types/AppVersion';
import type { ApplicationMetadata } from 'app-shared/types/ApplicationMetadata';
import { isAtLeastV9 } from 'app-shared/utils/appVersionUtils';

/**
 * The builder is offered only for apps created from this time on, midnight in Norway. Older apps may
 * use features the builder cannot edit safely, so it is limited to new apps while it is tested.
 */
export const APP_BUILDER_MIN_CREATED_DATE = new Date('2026-11-23T00:00:00+01:00');

/** Whether the app is on v9 or later, and created recently. */
export function isAppBuilderSupported(
  version: AppVersion | undefined,
  metadata: ApplicationMetadata | undefined,
): boolean {
  return !!version && isAtLeastV9(version) && isCreatedRecently(metadata?.created);
}

function isCreatedRecently(created: string | undefined): boolean {
  if (!created) return false;
  const createdDate = new Date(created);
  return !Number.isNaN(createdDate.getTime()) && createdDate >= APP_BUILDER_MIN_CREATED_DATE;
}
