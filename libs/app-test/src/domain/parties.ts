export type PartyKind = 'person' | 'org';

/** A test user acting for a party, with the roles and access packages the user has for it. */
export interface TestParty {
  userId: string;
  partyId: string;
  kind: PartyKind;
  roles: string[];
  /** Access package identifiers, such as `lonn`. */
  accessPackages: string[];
}

/** What an app's policy grants rights to: role codes, such as DAGL, and access packages, such as `lonn`. */
export interface PolicyGrants {
  roles: string[];
  accessPackages: string[];
}

/** The users localtest has test data for in an app, as its DebugUsers endpoint lists them. */
export interface LocalTestUsers {
  persons: {
    userId: number;
    partyId: number;
    partyRoles?: Record<string, { value: string }[]>;
    accessPackages?: Record<string, string[]>;
  }[];
}

const ACCESS_PACKAGE_PREFIX = 'urn:altinn:accesspackage:';
const packageId = (accessPackage: string) =>
  accessPackage.trim().toLowerCase().replace(ACCESS_PACKAGE_PREFIX, '');

/**
 * Every party a test user can act for, with the user's roles for it. A party is a person only when it is the user's
 * own party: localtest's list of organizations leaves some of them out.
 */
export function testPartiesOf({ persons }: LocalTestUsers): TestParty[] {
  const personPartyIds = new Set(persons.map((person) => String(person.partyId)));
  return persons.flatMap((person) =>
    Object.entries(person.partyRoles ?? {}).map(([partyId, roles]) => ({
      userId: String(person.userId),
      partyId,
      kind: personPartyIds.has(partyId) ? ('person' as const) : ('org' as const),
      roles: roles.map((role) => role.value),
      accessPackages: (person.accessPackages?.[partyId] ?? []).map(packageId),
    })),
  );
}

/** A match in a rule's target: `Match` in XACML 3.0, which app policies use, or `AttributeMatch`. */
const matches = /<(?:\w+:)?(?:Attribute)?Match\b[\s\S]*?<\/(?:\w+:)?(?:Attribute)?Match>/g;
const attributeValue = /<(?:\w+:)?AttributeValue\b[^>]*>([^<]*)</;
const assignments =
  /<(?:\w+:)?AttributeAssignmentExpression\b([^>]*)>([\s\S]*?)<\/(?:\w+:)?AttributeAssignmentExpression>/g;

function valuesMatched(policyXml: string, attributeId: string): string[] {
  const values = [...policyXml.matchAll(matches)]
    .map(([match]) => match)
    .filter((match) => match.includes(`AttributeId="${attributeId}"`))
    .map((match) => attributeValue.exec(match)?.[1]?.trim())
    .filter((value): value is string => Boolean(value));
  return [...new Set(values)];
}

/** The role codes and access packages an app's XACML policy grants rights to. */
export const policyGrants = (policyXml: string): PolicyGrants => ({
  roles: valuesMatched(policyXml, 'urn:altinn:rolecode').map((role) => role.toUpperCase()),
  accessPackages: valuesMatched(policyXml, 'urn:altinn:accesspackage').map(packageId),
});

/**
 * The authentication level a user needs, from the policy's `urn:altinn:minimum-authenticationlevel` obligation.
 * Undefined when the policy sets none. The `-org` obligation is for organizations and systems, not for users.
 */
export function minimumAuthenticationLevel(policyXml: string): number | undefined {
  const levels = [...policyXml.matchAll(assignments)]
    .filter(([, attributes]) =>
      /Category="urn:altinn:minimum-authenticationlevel"/.test(attributes),
    )
    .map(([, , body]) => Number(attributeValue.exec(body)?.[1]))
    .filter(Number.isFinite);
  return levels.length > 0 ? Math.max(...levels) : undefined;
}

const allowsKind = (allowed: Record<string, boolean>, kind: PartyKind) =>
  kind === 'org' ? Boolean(allowed.organisation || allowed.subUnit) : Boolean(allowed.person);

export const holdsGrant = (
  candidate: TestParty,
  { roles, accessPackages }: PolicyGrants,
): boolean =>
  candidate.roles.some((role) => roles.includes(role.toUpperCase())) ||
  candidate.accessPackages.some((accessPackage) => accessPackages.includes(accessPackage));

/**
 * The parties the app may let a user instantiate for, in the order to try them: those of a type
 * applicationmetadata.json allows, where all false means any, with a user who holds a role or an access package the
 * policy names first. The others follow, since localtest, like the platform, also gives access packages through roles
 * the test data does not list as packages, and since an app can refuse a party in its own code, such as for its
 * organisation form, so the next one is tried.
 */
export function partiesInOrder(
  candidates: TestParty[],
  partyTypesAllowed: Record<string, boolean> = {},
  grants: PolicyGrants,
  kind?: PartyKind,
): TestParty[] {
  const anyType = !Object.values(partyTypesAllowed).some(Boolean);
  const allowed = candidates.filter(
    (candidate) =>
      (kind === undefined || candidate.kind === kind) &&
      (anyType || allowsKind(partyTypesAllowed, candidate.kind)),
  );
  return [
    ...allowed.filter((candidate) => holdsGrant(candidate, grants)),
    ...allowed.filter((candidate) => !holdsGrant(candidate, grants)),
  ];
}

/** The party to try first: see `partiesInOrder`. */
export const chooseParty = (...args: Parameters<typeof partiesInOrder>): TestParty | undefined =>
  partiesInOrder(...args)[0];

const RULE = /<xacml:Rule\b[\s\S]*?<\/xacml:Rule>/g;

/**
 * Whether only the service owner may create instances: the policy has rules that grant `instantiate`, and none of them
 * names a role or an access package, only the organisation. Such an app is instantiated by the service owner through
 * the API, and its users fill the instance in afterwards.
 */
export function instantiatedByServiceOwner(policyXml: string): boolean {
  const granting = (policyXml.match(RULE) ?? []).filter((rule) =>
    valuesMatched(rule, 'urn:oasis:names:tc:xacml:1.0:action:action-id').includes('instantiate'),
  );
  return (
    granting.length > 0 &&
    granting.every(
      (rule) =>
        valuesMatched(rule, 'urn:altinn:rolecode').length === 0 &&
        valuesMatched(rule, 'urn:altinn:accesspackage').length === 0 &&
        valuesMatched(rule, 'urn:altinn:org').length > 0,
    )
  );
}

/**
 * Why no test user may act for the app, when none holds a role the policy names or one of its access packages directly:
 * what the test data may lack, for the app's testData.json. Undefined when a user holds one, or the policy names none.
 */
export function missingGrants(candidates: TestParty[], grants: PolicyGrants): string | undefined {
  const named = [
    ...grants.roles.map((role) => `role ${role}`),
    ...grants.accessPackages.map((pkg) => `access package ${pkg}`),
  ];
  if (named.length === 0 || candidates.some((candidate) => holdsGrant(candidate, grants))) {
    return undefined;
  }
  return (
    `No test user holds a role the policy names, or one of its access packages directly (${named.join(', ')}). ` +
    'A role can also give a package, as localtest gives them by role-packages.json. If none does, give a user one ' +
    "of them for a party in the app's testData.json, such as with accessPackages."
  );
}
