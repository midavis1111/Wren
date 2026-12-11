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

/** A file read or written: a glance's tool row. */
export function FileIcon({ size }: { size: number }) {
  return (
    <Icon size={size}>
      <path d="M14 3H6a2 2 0 0 0-2 2v14a2 2 0 0 0 2 2h12a2 2 0 0 0 2-2V9z" />
      <path d="M14 3v6h6" />
    </Icon>
  );
}

/** A web page: a glance's tool row for a fetch or a browser step. */
export function GlobeIcon({ size }: { size: number }) {
  return (
    <Icon size={size}>
      <circle cx="12" cy="12" r="9" />
      <path d="M3 12h18" />
      <path d="M12 3a14 14 0 0 1 0 18a14 14 0 0 1 0-18" />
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

/** Check again: a circling arrow. */
export function RefreshIcon({ size }: { size: number }) {
  return (
    <Icon size={size}>
      <path d="M21 12a9 9 0 1 1-2.64-6.36" />
      <path d="M21 3v6h-6" />
    </Icon>
  );
}

/** Add. */
export function PlusIcon({ size }: { size: number }) {
  return (
    <Icon size={size}>
      <path d="M12 5v14" />
      <path d="M5 12h14" />
    </Icon>
  );
}

/** A token: replace it. */
export function KeyIcon({ size }: { size: number }) {
  return (
    <Icon size={size}>
      <circle cx="8" cy="15" r="4" />
      <path d="M10.8 12.2L20 3" />
      <path d="M17 6l3 3" />
      <path d="M15 8l2 2" />
    </Icon>
  );
}

/** GitHub, in Settings: branches. */
export function BranchIcon({ size }: { size: number }) {
  return (
    <Icon size={size}>
      <circle cx="6" cy="6" r="2.5" />
      <circle cx="6" cy="18" r="2.5" />
      <circle cx="18" cy="8" r="2.5" />
      <path d="M6 8.5v7" />
      <path d="M18 10.5c0 4-6 3.5-11 6" />
    </Icon>
  );
}

/** A glance with no feed: the transcript couldn't be read (walk item 16). */
export function EyeOffIcon({ size }: { size: number }) {
  return (
    <Icon size={size} strokeWidth={1.8}>
      <path d="M3 3l18 18" />
      <path d="M10.6 5.1A10 10 0 0 1 12 5c6 0 9.5 7 9.5 7a17 17 0 0 1-3 3.8" />
      <path d="M6.6 6.6A17 17 0 0 0 2.5 12S6 19 12 19a9.6 9.6 0 0 0 5.4-1.6" />
    </Icon>
  );
}

/** AWS, in Settings: the cloud. */
export function CloudIcon({ size }: { size: number }) {
  return (
    <Icon size={size}>
      <path d="M17.5 19H8a5 5 0 1 1 1.2-9.86A6 6 0 0 1 20.6 12 3.5 3.5 0 0 1 17.5 19z" />
    </Icon>
  );
}

/** Remove. */
export function TrashIcon({ size }: { size: number }) {
  return (
    <Icon size={size}>
      <path d="M3 6h18" />
      <path d="M8 6V4h8v2" />
      <path d="M6 6l1 14h10l1-14" />
    </Icon>
  );
}

/** Rename. */
export function PencilIcon({ size }: { size: number }) {
  return (
    <Icon size={size}>
      <path d="M4 20h4L19 9l-4-4L4 16v4z" />
      <path d="M13 7l4 4" />
    </Icon>
  );
}

/** Move up. */
export function ChevronUpIcon({ size }: { size: number }) {
  return (
    <Icon size={size}>
      <path d="M6 15l6-6 6 6" />
    </Icon>
  );
}

/** Move down, or open a list. */
export function ChevronDownIcon({ size }: { size: number }) {
  return (
    <Icon size={size}>
      <path d="M6 9l6 6 6-6" />
    </Icon>
  );
}

/** Work moves on: between branches on the path of work. */
export function ArrowRightIcon({ size }: { size: number }) {
  return (
    <Icon size={size}>
      <path d="M5 12h14" />
      <path d="M13 6l6 6-6 6" />
    </Icon>
  );
}

/** A note. */
export function InfoIcon({ size }: { size: number }) {
  return (
    <Icon size={size}>
      <circle cx="12" cy="12" r="9" />
      <path d="M12 11v5" />
      <path d="M12 8h.01" />
    </Icon>
  );
}

/** A command to run. */
export function TerminalIcon({ size }: { size: number }) {
  return (
    <Icon size={size}>
      <path d="M4 17l6-6-6-6" />
      <path d="M12 19h8" />
    </Icon>
  );
}

/** Waiting on someone's hand: an approval. */
export function HandIcon({ size }: { size: number }) {
  return (
    <Icon size={size}>
      <path d="M18 11V6a2 2 0 0 0-4 0v5" />
      <path d="M14 10V4a2 2 0 0 0-4 0v6" />
      <path d="M10 10.5V6a2 2 0 0 0-4 0v8" />
      <path d="M18 8a2 2 0 1 1 4 0v6a8 8 0 0 1-8 8h-2c-2.8 0-4.5-.86-5.99-2.34l-3.6-3.6a2 2 0 0 1 2.83-2.82L7 15" />
    </Icon>
  );
}

/** Queued: a clock. */
export function ClockIcon({ size }: { size: number }) {
  return (
    <Icon size={size}>
      <circle cx="12" cy="12" r="9" />
      <path d="M12 7v5l3 2" />
    </Icon>
  );
}
