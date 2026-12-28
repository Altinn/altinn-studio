import { createContext, type PropsWithChildren, useContext } from 'react';

/**
 * How required fields are marked. `tag` shows a "Må fylles ut" tag after the label. `asterisk` shows `*` and
 * relies on a banner on the page that explains it, which is why it is set for a whole page and not per component.
 */
export type RequiredIndicatorStyle = 'tag' | 'asterisk';

const RequiredIndicatorStyleContext = createContext<RequiredIndicatorStyle>('tag');

export function RequiredIndicatorStyleProvider({
  value,
  children,
}: PropsWithChildren<{ value: RequiredIndicatorStyle }>) {
  return (
    <RequiredIndicatorStyleContext.Provider value={value}>
      {children}
    </RequiredIndicatorStyleContext.Provider>
  );
}

export function useRequiredIndicatorStyle(): RequiredIndicatorStyle {
  return useContext(RequiredIndicatorStyleContext);
}
