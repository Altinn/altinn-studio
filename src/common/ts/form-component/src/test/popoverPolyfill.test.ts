// The polyfill is installed by setup.ts.

function createPopover(): HTMLDivElement {
  const popover = document.createElement('div');
  popover.popover = 'auto';
  document.body.appendChild(popover);
  return popover;
}

describe('popoverPolyfill', () => {
  afterEach(() => {
    document.body.innerHTML = '';
  });

  it('matches :popover-open only while the popover is open', () => {
    const popover = createPopover();
    expect(popover.matches(':popover-open')).toBe(false);

    popover.showPopover();
    expect(popover.matches(':popover-open')).toBe(true);
    expect(popover.matches('div:popover-open')).toBe(true);

    popover.hidePopover();
    expect(popover.matches(':popover-open')).toBe(false);
  });

  it('finds an open popover with closest', () => {
    const popover = createPopover();
    const child = document.createElement('span');
    popover.appendChild(child);
    popover.showPopover();

    expect(child.closest(':popover-open')).toBe(popover);
  });

  it.each([
    ['a double-quoted attribute value', '[data-label=":popover-open"]'],
    ['a single-quoted attribute value', "[data-label=':popover-open']"],
  ])('leaves :popover-open in %s unchanged', (_, selector) => {
    const element = document.createElement('div');
    element.setAttribute('data-label', ':popover-open');

    expect(element.matches(selector)).toBe(true);
  });

  it('leaves an escaped :popover-open in a class name unchanged', () => {
    const element = document.createElement('div');
    element.className = 'a:popover-open';

    expect(element.matches('.a\\:popover-open')).toBe(true);
  });

  it('does not treat a longer pseudo-class name as :popover-open', () => {
    const popover = createPopover();
    popover.showPopover();

    expect(() => popover.matches(':popover-opened')).toThrow();
  });
});
