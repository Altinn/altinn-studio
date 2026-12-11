import type { PropsWithChildren } from 'react';

import { RequiredIndicatorStyleProvider } from '@app/form-component';

import { usePageSettings } from 'src/features/form/layoutSettings/processLayoutSettings';

/**
 * Provides `requiredIndicatorStyle` from Settings.json to form-component's `RequiredIndicator`.
 */
export function AppRequiredIndicatorStyleProvider({ children }: PropsWithChildren) {
  const style = usePageSettings().requiredIndicatorStyle;
  return <RequiredIndicatorStyleProvider value={style}>{children}</RequiredIndicatorStyleProvider>;
}
