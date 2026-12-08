import { componentConfig } from '@app/layout-contract/generated/components/UnstableLikertItem/config.generated';

import { UnstableLikertItem } from 'src/layout/UnstableLikertItem/index';

export function getConfig() {
  return {
    def: new UnstableLikertItem(),
    ...componentConfig,
  };
}

// Source hash: 5adefd7f5c82eeb414807281be65dee45fdb484c2f3a4a9b7f42085832c7510e
