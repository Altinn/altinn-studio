import { compare } from 'compare-versions';

export const isVersionAtLeast = (
  version: string | undefined,
  major: number,
  minor: number,
  patch: number,
): boolean => {
  const [actualMajor = 0, actualMinor = 0, actualPatch = 0] = (version ?? '')
    .split(/[.-]/)
    .map((part) => Number(part));

  if ([actualMajor, actualMinor, actualPatch].some(Number.isNaN)) {
    return false;
  }

  if (actualMajor !== major) return actualMajor > major;
  if (actualMinor !== minor) return actualMinor > minor;
  return actualPatch >= patch;
};

const maskinportenScopesSupportedVersion = [8, 3, 0] as const;
const maskinportenDefaultScopesOptInCutoffVersion = [9, 0, 0] as const;

export const isMaskinportenScopesSupportedVersion = (version: string | undefined): boolean =>
  isVersionAtLeast(version, ...maskinportenScopesSupportedVersion);

export const isMaskinportenDefaultScopesOptInVersion = (version: string | undefined): boolean =>
  isMaskinportenScopesSupportedVersion(version) &&
  !isVersionAtLeast(version, ...maskinportenDefaultScopesOptInCutoffVersion);

// The first Altinn.App release that reads showFullNationalIdentityNumber. Earlier v9 previews ignore it, so the
// comparison includes the preview number.
const showFullNationalIdentityNumberSupportedVersion = '9.0.0-preview.20';

export const isShowFullNationalIdentityNumberSupportedVersion = (
  version: string | undefined,
): boolean => !!version && compare(version, showFullNationalIdentityNumberSupportedVersion, '>=');
