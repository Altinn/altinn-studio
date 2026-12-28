import { useRef } from 'react';
import type { ReactElement } from 'react';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { render, screen } from '@testing-library/react';
import type { RenderResult } from '@testing-library/react';
import { useInputHeightProperty } from './useInputHeightProperty';

// Test data
const inputHeight = 180;

describe('useInputHeightProperty', () => {
  afterEach(() => {
    vi.restoreAllMocks();
    vi.unstubAllGlobals();
  });

  it('puts the height of the input on the scroll area', () => {
    stubResizeObserver();
    vi.spyOn(HTMLElement.prototype, 'offsetHeight', 'get').mockReturnValue(inputHeight);

    renderScrollArea();

    expect(screen.getByRole('main').style.getPropertyValue('--input-height')).toBe(
      `${inputHeight}px`,
    );
  });

  it('stops observing the input when it is removed', () => {
    const disconnect = stubResizeObserver();
    const { unmount } = renderScrollArea();

    unmount();

    expect(disconnect).toHaveBeenCalledTimes(1);
  });
});

function ScrollArea(): ReactElement {
  const scrollRef = useRef<HTMLDivElement>(null);
  const inputRef = useInputHeightProperty(scrollRef);
  return (
    <div role='main' ref={scrollRef}>
      <div ref={inputRef} />
    </div>
  );
}

function stubResizeObserver(): () => void {
  const disconnect = vi.fn();
  vi.stubGlobal(
    'ResizeObserver',
    class {
      callback: () => void;
      constructor(callback: () => void) {
        this.callback = callback;
      }
      observe = (): void => this.callback();
      unobserve = vi.fn();
      disconnect = disconnect;
    },
  );
  return disconnect;
}

const renderScrollArea = (): RenderResult => render(<ScrollArea />);
