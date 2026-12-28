import { getComponentDef } from 'src/layout';
import type { CompExternal, CompTypes } from 'src/layout/layout';
import type { AnyComponent } from 'src/layout/LayoutComponent';

function canBeRequired(config: Partial<CompExternal> & Pick<CompExternal, 'type'>) {
  const def: Pick<AnyComponent<CompTypes>, 'canBeRequired'> = getComponentDef(config.type);
  return def.canBeRequired(config as CompExternal);
}

describe('canBeRequired', () => {
  it.each`
    config                                                                      | expected
    ${{ type: 'Input' }}                                                        | ${false}
    ${{ type: 'Input', required: false }}                                       | ${false}
    ${{ type: 'Input', required: true }}                                        | ${true}
    ${{ type: 'Input', required: ['equals', 1, 2] }}                            | ${true}
    ${{ type: 'FileUpload', minNumberOfAttachments: 0 }}                        | ${false}
    ${{ type: 'FileUpload', minNumberOfAttachments: 1 }}                        | ${true}
    ${{ type: 'FileUpload', minNumberOfAttachments: ['dataModel', 'minimum'] }} | ${true}
    ${{ type: 'RepeatingGroup' }}                                               | ${false}
    ${{ type: 'RepeatingGroup', minCount: 1 }}                                  | ${true}
    ${{ type: 'BrokerFileTransfer' }}                                           | ${false}
    ${{ type: 'BrokerFileTransfer', checksumField: 'optional' }}                | ${false}
    ${{ type: 'BrokerFileTransfer', checksumField: 'required' }}                | ${true}
    ${{ type: 'SigningActions' }}                                               | ${true}
  `('is $expected for $config', ({ config, expected }) => {
    expect(canBeRequired(config)).toBe(expected);
  });
});
