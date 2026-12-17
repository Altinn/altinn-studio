import { useLayoutEffect, useRef } from 'react';
import type { RefObject } from 'react';

/** Puts the height of the input in the CSS property --input-height on the scroll area. */
export function useInputHeightProperty(
  scrollRef: RefObject<HTMLElement | null>,
): RefObject<HTMLDivElement | null> {
  const inputRef = useRef<HTMLDivElement>(null);

  useLayoutEffect(() => {
    const scrollArea = scrollRef.current;
    const input = inputRef.current;
    if (!scrollArea || !input) return undefined;

    const observer = new ResizeObserver(() =>
      scrollArea.style.setProperty('--input-height', `${input.offsetHeight}px`),
    );
    observer.observe(input, { box: 'border-box' });
    return (): void => observer.disconnect();
  }, [scrollRef]);

  return inputRef;
}
