/**
 * What app-test reads from the page app-frontend renders. app-frontend does not document these as an API, so a change
 * to any of them breaks every test. The URLs app-frontend routes with are in routes.ts.
 */
export const appFrontend = {
  /**
   * The element of a component, by the id app-frontend renders it with, such as `name-0` in a repeating row. A
   * component that renders itself without app-frontend's wrapper, such as Likert, has no `data-componentid`, so it is
   * found by the `form-content-` id of its ComponentStructure instead, unless that is inside the wrapper.
   */
  component: (renderedId: string) =>
    `[data-componentid="${renderedId}"], [id="form-content-${renderedId}"]:not([data-componentid="${renderedId}"] *)`,
  /**
   * The errors app-frontend lists for a component whose configuration it rejects, in the box it shows in the
   * component's place: a heading that names the base id in `<code>`, and a list after it. app-frontend shows the box
   * only outside production, where the component is simply left out. Runs in the page, so it uses nothing from outside
   * it.
   */
  configErrorsOf: (baseId: string) => {
    for (const code of document.querySelectorAll('h3 code')) {
      const list = code.closest('h3')?.nextElementSibling;
      if (code.textContent === baseId && list?.tagName === 'UL') {
        return [...list.querySelectorAll('li')].map((item) => item.textContent ?? '');
      }
    }
    return [];
  },
  /**
   * A component with `renderAsSummary`, which app-frontend renders as a summary of itself. Some app-frontend versions
   * give that summary the component's own `data-componentid`, which `component` finds; others prefix it with `summary-`.
   */
  renderedAsSummary: (renderedId: string) => `[data-componentid="summary-${renderedId}"]`,
  /**
   * What a Summary2 shows, by its target, for app-frontend v4, which renders no element with the Summary2's own id: the
   * summary of a page, of every page in the layout set, or of one component.
   */
  summary2Target: (target: { type?: string; id?: string } | undefined) => {
    const type = target?.type ?? 'component';
    if (type === 'layoutSet') {
      return '[data-summary-pagekey]';
    }
    if (!target?.id) {
      return undefined;
    }
    return type === 'page'
      ? `[data-summary-pagekey="${target.id}"]`
      : type === 'component'
        ? `[data-summary-target="${target.id}"]`
        : undefined;
  },
  /** Attached when the page has loaded. */
  finishedLoading: '#finishedLoading',
  /** app-frontend's error page, shown in place of the form, such as when the app answered with a server error. */
  errorPage: '[data-testid="AltinnError"]',
  /** True while app-frontend has changes it has not saved. Runs in the page, so it uses nothing from outside it. */
  isSaved: () => document.body.dataset.unsavedChanges !== 'true',
  /** Shown when validation stops Next or submit. */
  errorReport: '[data-testid="ErrorReport"]',
  /** app-frontend's own text on the Next button, used when the app has no text of its own for it. */
  nextButtonText: /^(neste|next)$/i,
  /** app-frontend's own text on the Back button, used when the app has no text of its own for it. */
  backButtonText: /^(tilbake|forrige|førre|back|previous)$/i,
};
