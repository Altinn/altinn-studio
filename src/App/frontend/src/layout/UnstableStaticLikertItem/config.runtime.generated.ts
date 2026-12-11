import { componentConfig } from '@app/layout-contract/generated/components/UnstableStaticLikertItem/config.generated';

import { UnstableStaticLikertItem } from 'src/layout/UnstableStaticLikertItem/index';

export function getConfig() {
  return {
    def: new UnstableStaticLikertItem(),
    ...componentConfig,
  };
}

// Source hash: 55ba18e9c01f884932b2e38bea2fe9935edf96ad1f6e4996ce400d91e24184b4
