// Compare functions to use with Array.prototype.sort().
// They should return a positive number if A should be sorted after B, a negative number if B should be sorted after A or 0 if there is no preference.

export type CompareFunction<T> = (a: T, b: T) => number;

export const alphabeticalCompareFunction: CompareFunction<string> = (a, b) => {
  if (a < b) return -1;
  if (a > b) return 1;
  return 0;
};

export const isBelowSupportedVersion = (currentVersion: string, supportedVersion: number) => {
  if (!currentVersion || !supportedVersion) return true;

  const majorVersion = parseInt(currentVersion.split('.')[0]);
  return majorVersion < supportedVersion;
};

/**
 * Whether a semantic version, such as `9.0.0-preview.16`, comes before the minimum version. A release comes after its
 * prereleases, and build metadata is ignored. A missing or unreadable version counts as below.
 */
export const isBelowMinimumVersion = (
  currentVersion: string | undefined,
  minimumVersion: string,
) => {
  const current = parseSemanticVersion(currentVersion);
  const minimum = parseSemanticVersion(minimumVersion);
  if (!current || !minimum) return true;

  for (let i = 0; i < 3; i++) {
    if (current.core[i] !== minimum.core[i]) return current.core[i] < minimum.core[i];
  }
  return comparePrerelease(current.prerelease, minimum.prerelease) < 0;
};

type SemanticVersion = { core: number[]; prerelease: string[] };

const parseSemanticVersion = (version: string | undefined): SemanticVersion | undefined => {
  const match = /^(\d+)\.(\d+)\.(\d+)(?:-([0-9A-Za-z.-]+))?(?:\+[0-9A-Za-z.-]+)?$/.exec(
    version?.trim() ?? '',
  );
  if (!match) return undefined;
  return {
    core: [match[1], match[2], match[3]].map(Number),
    prerelease: match[4] ? match[4].split('.') : [],
  };
};

const comparePrerelease = (a: string[], b: string[]): number => {
  if (a.length === 0 || b.length === 0) return b.length - a.length;
  for (let i = 0; i < Math.min(a.length, b.length); i++) {
    const result = comparePrereleaseIdentifier(a[i], b[i]);
    if (result !== 0) return result;
  }
  return a.length - b.length;
};

const comparePrereleaseIdentifier = (a: string, b: string): number => {
  const aIsNumber = /^\d+$/.test(a);
  const bIsNumber = /^\d+$/.test(b);
  if (aIsNumber && bIsNumber) return Number(a) - Number(b);
  if (aIsNumber !== bIsNumber) return aIsNumber ? -1 : 1;
  return a < b ? -1 : a > b ? 1 : 0;
};
