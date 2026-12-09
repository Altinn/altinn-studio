import { expect, it } from 'vitest';

import { chooseParty, policyRoleCodes, type TestParty } from './parties.ts';

const policy = `<xacml:Rule><xacml:AllOf>
  <xacml:Match MatchId="urn:oasis:names:tc:xacml:1.0:function:string-equal">
    <xacml:AttributeValue DataType="http://www.w3.org/2001/XMLSchema#string">dagl</xacml:AttributeValue>
    <xacml:AttributeDesignator AttributeId="urn:altinn:rolecode" Category="subject" />
  </xacml:Match>
  <xacml:Match MatchId="urn:oasis:names:tc:xacml:1.0:function:string-equal">
    <xacml:AttributeValue DataType="http://www.w3.org/2001/XMLSchema#string">ttd</xacml:AttributeValue>
    <xacml:AttributeDesignator AttributeId="urn:altinn:org" Category="resource" />
  </xacml:Match>
</xacml:AllOf></xacml:Rule>`
  .replaceAll('Match MatchId', 'AttributeMatch MatchId')
  .replaceAll('</xacml:Match>', '</xacml:AttributeMatch>');

const parties: TestParty[] = [
  { userId: '1', partyId: '510001', kind: 'person', roles: ['PRIV'] },
  { userId: '1', partyId: '500000', kind: 'org', roles: ['DAGL'] },
];

it('reads the role codes from the policy, and chooses a party of an allowed type where the user has one', () => {
  expect(policyRoleCodes(policy)).toEqual(['DAGL']);
  expect(chooseParty(parties, { person: false, organisation: false }, ['DAGL'])?.partyId).toBe(
    '500000',
  );
  expect(chooseParty(parties, { person: true }, ['DAGL'])).toBeUndefined();
  expect(chooseParty(parties, {}, [], 'person')?.partyId).toBe('510001');
});
