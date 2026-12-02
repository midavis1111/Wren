import type { ReactNode } from 'react';
import type { AreaId } from './registry';

/**
 * Wren's icons, drawn inline so they ship inside the app bundle and work offline. Shapes are the ones in
 * Design's shell canvas (Lucide-style 24px strokes). Decorative: the name beside each icon carries the meaning.
 */
function Icon({ size, strokeWidth = 2, children }: { size: number; strokeWidth?: number; children: ReactNode }) {
  return (
    <svg
      aria-hidden="true"
      width={size}
      height={size}
      viewBox="0 0 24 24"
      fill="none"
      stroke="currentColor"
      strokeWidth={strokeWidth}
      strokeLinecap="round"
      strokeLinejoin="round"
      className="icon"
    >
      {children}
    </svg>
  );
}

const areaShapes: Record<AreaId, ReactNode> = {
  utilities: (
    <>
      <path d="M8 3H7a2 2 0 0 0-2 2v5a2 2 0 0 1-2 2 2 2 0 0 1 2 2v5a2 2 0 0 0 2 2h1" />
      <path d="M16 21h1a2 2 0 0 0 2-2v-5a2 2 0 0 1 2-2 2 2 0 0 1-2-2V5a2 2 0 0 0-2-2h-1" />
    </>
  ),
  ops: <path d="M22 12h-4l-3 9L9 3l-3 9H2" />,
  payments: (
    <>
      <rect x="2" y="5" width="20" height="14" rx="2" />
      <path d="M2 10h20" />
    </>
  ),
  work: (
    <>
      <path d="M3 17l2 2 4-4" />
      <path d="M3 7l2 2 4-4" />
      <path d="M13 6h8" />
      <path d="M13 12h8" />
      <path d="M13 18h8" />
    </>
  ),
  settings: (
    <>
      <path d="M4 21v-7" />
      <path d="M4 10V3" />
      <path d="M12 21v-9" />
      <path d="M12 8V3" />
      <path d="M20 21v-5" />
      <path d="M20 12V3" />
      <path d="M1 14h6" />
      <path d="M9 8h6" />
      <path d="M17 16h6" />
    </>
  ),
};

export function AreaIcon({ area, size }: { area: AreaId; size: number }) {
  return <Icon size={size}>{areaShapes[area]}</Icon>;
}

export function SearchIcon({ size }: { size: number }) {
  return (
    <Icon size={size}>
      <circle cx="11" cy="11" r="7" />
      <path d="M21 21l-4.3-4.3" />
    </Icon>
  );
}

/** Failed. */
export function CrossIcon({ size }: { size: number }) {
  return (
    <Icon size={size} strokeWidth={2.8}>
      <path d="M18 6L6 18" />
      <path d="M6 6l12 12" />
    </Icon>
  );
}

/** Done, or passed. */
export function CheckIcon({ size }: { size: number }) {
  return (
    <Icon size={size} strokeWidth={2.8}>
      <path d="M20 6L9 17l-5-5" />
    </Icon>
  );
}

/** Running: an open arc, drawn still (no animation). */
export function RunningIcon({ size }: { size: number }) {
  return (
    <Icon size={size} strokeWidth={2.6}>
      <path d="M21 12a9 9 0 1 1-6.2-8.56" />
    </Icon>
  );
}

/** Opens: a repo's drill-down. */
export function ChevronIcon({ size }: { size: number }) {
  return (
    <Icon size={size}>
      <path d="M9 6l6 6-6 6" />
    </Icon>
  );
}

/** Back: to all repos. */
export function BackIcon({ size }: { size: number }) {
  return (
    <Icon size={size}>
      <path d="M15 6l-6 6 6 6" />
    </Icon>
  );
}

/** A link that leaves Wren (GitHub, Airtable). */
export function ExternalIcon({ size }: { size: number }) {
  return (
    <Icon size={size} strokeWidth={2.4}>
      <path d="M7 17L17 7" />
      <path d="M8 7h9v9" />
    </Icon>
  );
}

/** The dashed clock: stale status, and the one-time link warning. */
export function StaleIcon({ size }: { size: number }) {
  return (
    <Icon size={size} strokeWidth={2.4}>
      <circle cx="12" cy="12" r="9" strokeDasharray="3 3" />
      <path d="M12 7v5l3 2" />
    </Icon>
  );
}
