import { describe, expect, it } from 'vitest';

import {
  chooseParty,
  instantiatedByServiceOwner,
  minimumAuthenticationLevel,
  missingGrants,
  partiesInOrder,
  policyGrants,
  type TestParty,
  testPartiesOf,
} from './parties.ts';

// The shape of an app's policy.xml, as Altinn Studio writes it.
const policy = `<xacml:Policy>
  <xacml:Rule><xacml:Target><xacml:AnyOf><xacml:AllOf>
    <xacml:Match MatchId="urn:oasis:names:tc:xacml:3.0:function:string-equal-ignore-case">
      <xacml:AttributeValue DataType="http://www.w3.org/2001/XMLSchema#string">dagl</xacml:AttributeValue>
      <xacml:AttributeDesignator AttributeId="urn:altinn:rolecode" Category="urn:oasis:names:tc:xacml:1.0:subject-category:access-subject" />
    </xacml:Match>
    <xacml:Match MatchId="urn:oasis:names:tc:xacml:1.0:function:string-equal">
      <xacml:AttributeValue DataType="http://www.w3.org/2001/XMLSchema#string">ttd</xacml:AttributeValue>
      <xacml:AttributeDesignator AttributeId="urn:altinn:org" Category="urn:oasis:names:tc:xacml:3.0:attribute-category:resource" />
    </xacml:Match>
  </xacml:AllOf><xacml:AllOf>
    <xacml:Match MatchId="urn:oasis:names:tc:xacml:3.0:function:string-equal-ignore-case">
      <xacml:AttributeValue DataType="http://www.w3.org/2001/XMLSchema#string">urn:altinn:accesspackage:Lonn</xacml:AttributeValue>
      <xacml:AttributeDesignator AttributeId="urn:altinn:accesspackage" Category="urn:oasis:names:tc:xacml:1.0:subject-category:access-subject" />
    </xacml:Match>
  </xacml:AllOf></xacml:AnyOf></xacml:Target></xacml:Rule>
  <xacml:ObligationExpressions>
    <xacml:ObligationExpression ObligationId="urn:altinn:obligation:authenticationLevel1" FulfillOn="Permit">
      <xacml:AttributeAssignmentExpression AttributeId="urn:altinn:obligation1-assignment1" Category="urn:altinn:minimum-authenticationlevel">
        <xacml:AttributeValue DataType="http://www.w3.org/2001/XMLSchema#integer">3</xacml:AttributeValue>
      </xacml:AttributeAssignmentExpression>
    </xacml:ObligationExpression>
    <xacml:ObligationExpression ObligationId="urn:altinn:obligation:authenticationLevel2" FulfillOn="Permit">
      <xacml:AttributeAssignmentExpression AttributeId="urn:altinn:obligation2-assignment2" Category="urn:altinn:minimum-authenticationlevel-org">
        <xacml:AttributeValue DataType="http://www.w3.org/2001/XMLSchema#integer">4</xacml:AttributeValue>
      </xacml:AttributeAssignmentExpression>
    </xacml:ObligationExpression>
  </xacml:ObligationExpressions>
</xacml:Policy>`;

const parties: TestParty[] = [
  { userId: '1', partyId: '510001', kind: 'person', roles: ['PRIV'], accessPackages: [] },
  { userId: '1', partyId: '500000', kind: 'org', roles: ['DAGL'], accessPackages: [] },
  { userId: '2', partyId: '500001', kind: 'org', roles: [], accessPackages: ['lonn'] },
];
const none = { roles: [], accessPackages: [] };

describe('parties', () => {
  it('reads the role codes from the policy, and chooses a party of an allowed type where the user has one', () => {
    expect(policyGrants(policy)).toEqual({ roles: ['DAGL'], accessPackages: ['lonn'] });
    const dagl = { roles: ['DAGL'], accessPackages: [] };
    expect(chooseParty(parties, { person: false, organisation: false }, dagl)?.partyId).toBe(
      '500000',
    );
    expect(chooseParty(parties, { person: true }, dagl)?.partyId).toBe('510001');
    expect(chooseParty(parties, { person: true }, dagl, 'org')).toBeUndefined();
    expect(chooseParty(parties, {}, none, 'person')?.partyId).toBe('510001');
  });

  it('orders the parties to try: those with a role the policy names first, then the rest of an allowed type', () => {
    const dagl = { roles: ['DAGL'], accessPackages: [] };
    expect(partiesInOrder(parties, {}, dagl).map(({ partyId }) => partyId)).toEqual([
      '500000',
      '510001',
      '500001',
    ]);
    expect(
      partiesInOrder(parties, { organisation: true }, none).map(({ partyId }) => partyId),
    ).toEqual(['500000', '500001']);
  });

  it('chooses a party where the user holds an access package the policy names, when no role is named', () => {
    expect(chooseParty(parties, {}, { roles: [], accessPackages: ['lonn'] })?.partyId).toBe(
      '500001',
    );
  });

  it("reads the authentication level a user needs, not the organisations' level", () => {
    expect(minimumAuthenticationLevel(policy)).toBe(3);
    expect(minimumAuthenticationLevel('<xacml:Policy />')).toBeUndefined();
  });

  it("sees a party as a person only when it is a user's own party", () => {
    const users = {
      persons: [
        {
          userId: 1337,
          partyId: 501337,
          partyRoles: { 501337: [{ value: 'PRIV' }], 500802: [{ value: 'MEDL' }] },
          accessPackages: { 500802: ['urn:altinn:accesspackage:lonn'] },
        },
      ],
    };
    expect(testPartiesOf(users)).toEqual([
      { userId: '1337', partyId: '500802', kind: 'org', roles: ['MEDL'], accessPackages: ['lonn'] },
      { userId: '1337', partyId: '501337', kind: 'person', roles: ['PRIV'], accessPackages: [] },
    ]);
  });

  it('tells an app that only the service owner instantiates from the rules that grant instantiate', () => {
    const match = (attributeId: string, value: string) =>
      `<xacml:Match><xacml:AttributeValue>${value}</xacml:AttributeValue><xacml:AttributeDesignator AttributeId="${attributeId}" /></xacml:Match>`;
    const rule = (...matches: string[]) =>
      `<xacml:Rule RuleId="r"><xacml:Target><xacml:AnyOf><xacml:AllOf>${matches.join('')}</xacml:AllOf></xacml:AnyOf></xacml:Target></xacml:Rule>`;
    const action = (id: string) => match('urn:oasis:names:tc:xacml:1.0:action:action-id', id);
    const org = match('urn:altinn:org', '[org]');
    const users = match('urn:altinn:rolecode', 'utinn');
    // Users read and write; only the service owner instantiates.
    expect(
      instantiatedByServiceOwner(
        `<xacml:Policy>${rule(users, action('read'), action('write'))}${rule(org, action('instantiate'))}</xacml:Policy>`,
      ),
    ).toBe(true);
    expect(
      instantiatedByServiceOwner(
        `<xacml:Policy>${rule(users, action('instantiate'))}</xacml:Policy>`,
      ),
    ).toBe(false);
    expect(instantiatedByServiceOwner(policy)).toBe(false);
  });

  it('says what the test data lacks when no user holds a role or an access package the policy names', () => {
    const estate = { roles: [], accessPackages: ['konkursbo-skrivetilgang'] };
    expect(missingGrants(parties, estate)).toContain('access package konkursbo-skrivetilgang');
    expect(missingGrants(parties, { roles: ['DAGL'], accessPackages: [] })).toBeUndefined();
    expect(missingGrants(parties, none)).toBeUndefined();
  });
});
