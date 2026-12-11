/**
 * What app-test reads from the page app-frontend renders. app-frontend does not document these as an API, so a change
 * to any of them breaks every test. The URLs app-frontend routes with are in routes.ts.
 */
export const appFrontend = {
  /** The element of a component, by the id app-frontend renders it with, such as `name-0` in a repeating row. */
  component: (renderedId: string) => `[data-componentid="${renderedId}"]`,
  /** Attached when the page has loaded. */
  finishedLoading: '#finishedLoading',
  /** True while app-frontend has changes it has not saved. Runs in the page, so it uses nothing from outside it. */
  isSaved: () => document.body.dataset.unsavedChanges !== 'true',
  /** Shown when validation stops Next or submit. */
  errorReport: '[data-testid="ErrorReport"]',
  /** app-frontend's own text on the Next button, used when the app has no text of its own for it. */
  nextButtonText: /^(neste|next)$/i,
};
