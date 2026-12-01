import { useEffect, useState } from 'react';

/**
 * The two layouts, chosen by window height alone. Below this many pixels tall (the Xeneon Edge's
 * 2560×720 strip) Wren shows the rail; at this height and above, the normal layout with a top bar.
 */
export const STRIP_BELOW_HEIGHT = 760;

export type Layout = 'strip' | 'normal';

export function layoutFor(windowHeight: number): Layout {
  return windowHeight < STRIP_BELOW_HEIGHT ? 'strip' : 'normal';
}

/** The layout for the current window, kept up to date as it is resized. */
export function useLayout(): Layout {
  const [layout, setLayout] = useState(() => layoutFor(window.innerHeight));

  useEffect(() => {
    const onResize = () => setLayout(layoutFor(window.innerHeight));
    window.addEventListener('resize', onResize);
    return () => window.removeEventListener('resize', onResize);
  }, []);

  return layout;
}
