import { componentConfig } from '@app/layout-contract/generated/components/UnstableStaticLikert/config.generated';

import { UnstableStaticLikert } from 'src/layout/UnstableStaticLikert/index';

export function getConfig() {
  return {
    def: new UnstableStaticLikert(),
    ...componentConfig,
  };
}

// Source hash: bb43fe1879b059d418c9d6bf151a921e46e803948b744ef7653aa9d8beee1993
