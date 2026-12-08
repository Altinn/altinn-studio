import { componentConfig } from '@app/layout-contract/generated/components/UnstableLikert/config.generated';

import { UnstableLikert } from 'src/layout/UnstableLikert/index';

export function getConfig() {
  return {
    def: new UnstableLikert(),
    ...componentConfig,
  };
}

// Source hash: f9e6868bd970e6c23ffc1a1f58a388ae66d371f4c754c0a301465e47c082f0d3
