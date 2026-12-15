import type { APIRequestContext } from '@playwright/test';

import { type LocalTestUsers, type TestParty, testPartiesOf } from '../domain/parties.ts';

export const DEFAULT_LOCALTEST_URL = 'http://local.altinn.cloud:8000';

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
  return testPartiesOf((await response.json()) as LocalTestUsers);
}

/** Logs in as a test user acting for a party at an authentication level, the way localtest's own login page does. */
export async function logIn(
  request: APIRequestContext,
  localtestUrl: string,
  party: TestParty,
  appId: string,
  authenticationLevel: number,
): Promise<void> {
  const response = await request.post(`${localtestUrl}/Home/LogInTestUser`, {
    form: {
      action: 'reauthenticate',
      UserSelect: `${party.userId}.${party.partyId}`,
      AuthenticationLevel: String(authenticationLevel),
      AppPathSelection: appId,
    },
  });
  if (!response.ok()) {
    throw new Error(
      `localtest refused to log in user ${party.userId} for party ${party.partyId}: ${response.status()}`,
    );
  }
}

// The scopes a service owner's system has to create and change instances.
const SERVICE_OWNER_SCOPES =
  'altinn:serviceowner/instances.read altinn:serviceowner/instances.write';

/**
 * A token for the service owner, as localtest makes one for tests, to call the app as the service owner does. It names
 * the app, as a user's login does, so the app's calls with it see the app's own test data.
 */
export async function serviceOwnerToken(localtestUrl: string, appId: string): Promise<string> {
  const [org] = appId.split('/');
  const query = new URLSearchParams({ app: appId, scopes: SERVICE_OWNER_SCOPES });
  const response = await fetch(`${localtestUrl}/Home/GetTestOrgToken/${org}?${query}`);
  if (!response.ok) {
    throw new Error(`localtest gave no token for the service owner ${org}: ${response.status}`);
  }
  return (await response.text()).trim().replace(/^"|"$/g, '');
}
