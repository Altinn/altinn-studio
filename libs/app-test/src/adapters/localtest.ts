import type { APIRequestContext } from '@playwright/test';

import type { TestParty } from '../domain/parties.ts';

export const DEFAULT_LOCALTEST_URL = 'http://local.altinn.cloud:8000';

const AUTHENTICATION_LEVEL = '2';

interface LocalTestUsers {
  persons: { userId: number; partyId: number; partyRoles?: Record<string, { value: string }[]> }[];
  orgs: { partyId: number }[];
}

/** Every user and party localtest has test data for in the app, with the user's roles for the party. */
export async function testParties(
  request: APIRequestContext,
  localtestUrl: string,
  appId: string,
): Promise<TestParty[]> {
  const response = await request.get(`${localtestUrl}/Home/DebugUsers/LocalTestUsers`, {
    params: { app: appId },
  });
  if (!response.ok()) {
    throw new Error(
      `localtest did not list its test users: ${response.status()} ${response.url()}`,
    );
  }
  const { persons, orgs } = (await response.json()) as LocalTestUsers;
  const orgPartyIds = new Set(orgs.map((org) => String(org.partyId)));
  return persons.flatMap((person) =>
    Object.entries(person.partyRoles ?? {}).map(([partyId, roles]) => ({
      userId: String(person.userId),
      partyId,
      kind: orgPartyIds.has(partyId) ? ('org' as const) : ('person' as const),
      roles: roles.map((role) => role.value),
    })),
  );
}

/** Logs in as a test user acting for a party, the way localtest's own login page does. */
export async function logIn(
  request: APIRequestContext,
  localtestUrl: string,
  party: TestParty,
  appId: string,
): Promise<void> {
  const response = await request.post(`${localtestUrl}/Home/LogInTestUser`, {
    form: {
      action: 'reauthenticate',
      UserSelect: `${party.userId}.${party.partyId}`,
      AuthenticationLevel: AUTHENTICATION_LEVEL,
      AppPathSelection: appId,
    },
  });
  if (!response.ok()) {
    throw new Error(
      `localtest refused to log in user ${party.userId} for party ${party.partyId}: ${response.status()}`,
    );
  }
}
