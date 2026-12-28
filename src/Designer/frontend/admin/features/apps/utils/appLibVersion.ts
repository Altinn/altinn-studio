/**
 * Whether an app on this version of the app libraries (`9.0.0.175`, `8.5.1`) is on v9 or later. An unreadable
 * version counts as below v9.
 */
export function isAtLeastV9(appLibVersion: string): boolean {
  const majorVersion = Number(appLibVersion.split('.')[0]);
  return !Number.isNaN(majorVersion) && majorVersion >= 9;
}
