import { useCallback } from 'react';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { typedLocalStorage } from '@designer/pure-functions';
import type { PreviewParty, PreviewPartyChoice } from 'app-shared/types/api/PreviewSession';
import type { PartyTypesAllowed } from 'app-shared/types/ApplicationMetadata';
import { QueryKey } from 'app-shared/types/QueryKey';
import { useAppMetadataQuery } from 'app-shared/hooks/queries/useAppMetadataQuery';

/** The parties the user in preview may act for, in the order `automatic` tries them. */
export const previewParties: PreviewParty[] = [
  'person',
  'organization',
  'subunit',
  'bankruptcyEstate',
];

const storageKey = (org: string, app: string): string => `previewParty:${org}/${app}`;

const storedChoice = (org: string, app: string): PreviewPartyChoice => {
  const stored = typedLocalStorage.getItem<PreviewPartyChoice>(storageKey(org, app));
  return previewParties.find((party) => party === stored) ?? 'automatic';
};

// As the app library decides: an app that allows no party type lets any party start it, and a bankruptcy estate is a
// main unit too, so an app that allows organizations lets it start the app.
const appLetsPartyStart = (
  partyTypesAllowed: PartyTypesAllowed | undefined,
  party: PreviewParty,
): boolean => {
  if (!partyTypesAllowed || !Object.values(partyTypesAllowed).some(Boolean)) return true;
  switch (party) {
    case 'person':
      return partyTypesAllowed.person;
    case 'organization':
      return partyTypesAllowed.organisation;
    case 'subunit':
      return partyTypesAllowed.subUnit;
    case 'bankruptcyEstate':
      return partyTypesAllowed.bankruptcyEstate || partyTypesAllowed.organisation;
  }
};

export type UsePreviewPartyResult = {
  /** Whom the developer chose that the user in preview acts for, `automatic` unless they chose. */
  choice: PreviewPartyChoice;
  /** The party the user in preview acts for: the chosen one, or the one `automatic` stands for. */
  party: PreviewParty;
  /** The first party the app lets start it, which `automatic` stands for. */
  automaticParty: PreviewParty;
  /** Whether the app lets the party start it, as the app's settings have it. */
  isAllowed: (party: PreviewParty) => boolean;
  /** Whether the app's settings are still being read. */
  isPending: boolean;
  setChoice: (choice: PreviewPartyChoice) => void;
};

/**
 * Whom the user in preview acts for in the app, as the developer chose it in this browser. Every preview of the app on
 * the page follows the choice, since a session acts for one party and a new choice starts a new session. Unless the
 * developer chooses, the user acts for a party the app lets start it, so preview shows the form.
 */
export const usePreviewParty = (org: string, app: string): UsePreviewPartyResult => {
  const queryClient = useQueryClient();
  const { data: choice } = useQuery<PreviewPartyChoice>({
    queryKey: [QueryKey.PreviewParty, org, app],
    queryFn: () => storedChoice(org, app),
    initialData: () => storedChoice(org, app),
    staleTime: Infinity,
  });
  const { data: appMetadata, isLoading } = useAppMetadataQuery(org, app);
  const setChoice = useCallback(
    (newChoice: PreviewPartyChoice): void => {
      // The choice applies before it is stored, so a browser that can't store it still uses it on this page.
      queryClient.setQueryData([QueryKey.PreviewParty, org, app], newChoice);
      if (newChoice === 'automatic') typedLocalStorage.removeItem(storageKey(org, app));
      else typedLocalStorage.setItem(storageKey(org, app), newChoice);
    },
    [queryClient, org, app],
  );

  const isAllowed = (party: PreviewParty): boolean =>
    appLetsPartyStart(appMetadata?.partyTypesAllowed, party);
  const automaticParty = previewParties.find(isAllowed) ?? 'person';
  const party = choice === 'automatic' ? automaticParty : choice;
  return { choice, party, automaticParty, isAllowed, isPending: isLoading, setChoice };
};

/**
 * Whether preview shows a form, which it does when the app lets the party start it. Otherwise preview shows the app's
 * start page, where the app frontend says why the user can't start the app, as it does in a running app. Undefined
 * while the app's settings are being read.
 */
export const usePreviewShowsForm = (org: string, app: string): boolean | undefined => {
  const { party, isAllowed, isPending } = usePreviewParty(org, app);
  return isPending ? undefined : isAllowed(party);
};
