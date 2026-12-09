export type PartyKind = 'person' | 'org';

/** A test user acting for a party, with the roles the user has for it. */
export interface TestParty {
  userId: string;
  partyId: string;
  kind: PartyKind;
  roles: string[];
}

const roleCodeAttribute = 'urn:altinn:rolecode';
const attributeMatches = /<(?:\w+:)?AttributeMatch\b[\s\S]*?<\/(?:\w+:)?AttributeMatch>/g;
const attributeValue = /<(?:\w+:)?AttributeValue\b[^>]*>([^<]*)</;

/** The role codes an app's XACML policy grants rights to, such as DAGL or PRIV. */
export function policyRoleCodes(policyXml: string): string[] {
  const codes = [...policyXml.matchAll(attributeMatches)]
    .map(([match]) => match)
    .filter((match) => match.includes(roleCodeAttribute))
    .map((match) => attributeValue.exec(match)?.[1]?.trim().toUpperCase())
    .filter((code): code is string => Boolean(code));
  return [...new Set(codes)];
}

const allowsKind = (allowed: Record<string, boolean>, kind: PartyKind) =>
  kind === 'org' ? Boolean(allowed.organisation || allowed.subUnit) : Boolean(allowed.person);

/**
 * A party the app lets a user instantiate for: the party type is allowed by applicationmetadata.json, where all
 * false means any, and the user holds a role the policy names.
 */
export function chooseParty(
  candidates: TestParty[],
  partyTypesAllowed: Record<string, boolean> = {},
  roleCodes: string[],
  kind?: PartyKind,
): TestParty | undefined {
  const anyType = !Object.values(partyTypesAllowed).some(Boolean);
  return candidates.find(
    (candidate) =>
      (kind === undefined || candidate.kind === kind) &&
      (anyType || allowsKind(partyTypesAllowed, candidate.kind)) &&
      (roleCodes.length === 0 ||
        candidate.roles.some((role) => roleCodes.includes(role.toUpperCase()))),
  );
}
