import { useEffect, useRef, useState, type KeyboardEvent, type RefObject } from 'react';

const FOCUSABLE = 'a[href], button:not([disabled]), input:not([disabled]), textarea:not([disabled]), select:not([disabled]), [tabindex]:not([tabindex="-1"])';

/** Where each open dialog sends focus back to when it closes. */
const returnTargets = new WeakMap<Element, HTMLElement>();

/**
 * Focus for a modal dialog: Tab and Shift Tab wrap inside it, and closing it puts focus back where it was
 * before it opened. A dialog opened from inside another one (the shown-once link replacing the new-link
 * dialog) sends focus to where that one would have.
 */
export function useDialogFocus(): { ref: RefObject<HTMLDivElement | null>; onKeyDown: (event: KeyboardEvent) => void } {
  const ref = useRef<HTMLDivElement>(null);
  // Read during the first render, before an autoFocus child inside the dialog takes focus.
  const [opener] = useState(() => {
    const active = document.activeElement instanceof HTMLElement ? document.activeElement : null;
    const outer = active?.closest('[aria-modal="true"]');
    return (outer && returnTargets.get(outer)) ?? active;
  });

  useEffect(() => {
    const dialog = ref.current;
    if (dialog && opener) returnTargets.set(dialog, opener);
    return () => {
      // Still in the page: StrictMode's rehearsal unmount, not a real close.
      if (dialog?.isConnected) return;
      // Replaced by another dialog, which has already taken focus.
      if (document.activeElement?.closest('[aria-modal="true"]')) return;
      if (opener?.isConnected) opener.focus();
    };
  }, [opener]);

  function onKeyDown(event: KeyboardEvent) {
    if (event.key !== 'Tab' || !ref.current) return;
    const focusable = Array.from(ref.current.querySelectorAll<HTMLElement>(FOCUSABLE));
    if (focusable.length === 0) return;
    const first = focusable[0];
    const last = focusable[focusable.length - 1];
    const active = document.activeElement;
    const inside = active instanceof Node && ref.current.contains(active);
    if (event.shiftKey && (active === first || !inside)) {
      event.preventDefault();
      last.focus();
    } else if (!event.shiftKey && (active === last || !inside)) {
      event.preventDefault();
      first.focus();
    }
  }

  return { ref, onKeyDown };
}
