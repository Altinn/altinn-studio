import type { BusinessRegister } from '../app-map/app-files.ts';
import { organisationNumber } from './norwegian-numbers.ts';

/**
 * The Business Register (Enhetsregisteret) in each environment, and an organisation that exists there. Apps that look
 * an organisation number up call one of them, so a number the test fills in must exist in the one the app calls.
 */
export const BUSINESS_REGISTERS: Record<
  BusinessRegister,
  { address: string; organisation: { number: string; name: string } }
> = {
  // The production register. Digitaliseringsdirektoratet is also in localtest's test data, so apps that look
  // organisations up in Altinn's register find it too.
  production: {
    address: 'data.brreg.no',
    organisation: { number: '991825827', name: 'Digitaliseringsdirektoratet' },
  },
  // The test environment, which has only Tenor's synthetic organisations. Apps often call it in Development, which is
  // the environment studioctl runs them in.
  test: {
    address: 'data.ppe.brreg.no',
    organisation: { number: '310857734', name: 'AKADEMISK AKTPÅGIVENDE TIGER AS' },
  },
};

/**
 * Organisation numbers an app finds when it looks them up: the one in the register it calls first, then the one in
 * the other register, for an app whose register the test could not tell, then a synthetic one with a valid control
 * digit for apps that only check the digits.
 */
export function organisationNumbers(register?: BusinessRegister): string[] {
  const order: BusinessRegister[] =
    register === 'test' ? ['test', 'production'] : ['production', 'test'];
  return [
    ...order.map((name) => BUSINESS_REGISTERS[name].organisation.number),
    organisationNumber(),
  ];
}

/**
 * The register an app calls, from its configuration in the order the app reads it: the first source that names a
 * register's address decides. The test environment's address contains the production one, so it is looked for first.
 */
export function businessRegisterIn(sources: (string | undefined)[]): BusinessRegister | undefined {
  for (const source of sources) {
    if (source?.includes(BUSINESS_REGISTERS.test.address)) {
      return 'test';
    }
    if (source?.includes(BUSINESS_REGISTERS.production.address)) {
      return 'production';
    }
  }
  return undefined;
}
