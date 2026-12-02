import { useEffect, type ButtonHTMLAttributes, type ReactNode } from 'react';
import { BackIcon, BranchIcon, CheckIcon, ChevronIcon, CloudIcon, CrossIcon, ArrowRightIcon } from './icons';
import { useDialogFocus } from './dialogFocus';
import {
  REPO_STATUS_LABELS,
  findAccount,
  pipelineCount,
  repoSettingsHref,
  repoStatus,
  type Provider,
  type Settings,
  type WatchedRepo,
} from './settingsModel';
import './settings.css';

/**
 * The pieces every Settings page is drawn with, from Design's round 3 boards. Sizes and colors are in
 * settings.css; each page's own layout is in its own stylesheet.
 */

export type ButtonKind = 'primary' | 'secondary' | 'ghost' | 'amber';

interface ButtonProps extends ButtonHTMLAttributes<HTMLButtonElement> {
  /** primary: light, the one thing to do; secondary: outlined; ghost: muted, no border; amber: an expiring token's. */
  kind?: ButtonKind;
  icon?: ReactNode;
  /** 36px by default; 34px beside a section title; 44px on the strip. */
  size?: 'normal' | 'small' | 'large';
}

export function Button({ kind = 'secondary', icon, size = 'normal', children, className, type = 'button', ...rest }: ButtonProps) {
  return (
    <button type={type} className={`set-button${className ? ` ${className}` : ''}`} data-kind={kind} data-size={size} {...rest}>
      {icon}
      {children}
    </button>
  );
}

/** A link drawn as a button, for "Pick repos" and the like, which go to another Settings page. */
export function LinkButton({ href, kind = 'secondary', icon, size = 'normal', children }: { href: string; kind?: ButtonKind; icon?: ReactNode; size?: ButtonProps['size']; children: ReactNode }) {
  return (
    <a href={href} className="set-button" data-kind={kind} data-size={size}>
      {icon}
      {children}
    </a>
  );
}

/** "< Settings" or "< Watched repos": back to where this page came from. */
export function BackLink({ href, children }: { href: string; children: ReactNode }) {
  return (
    <a href={href} className="set-back">
      <BackIcon size={16} />
      {children}
    </a>
  );
}

/** GitHub's or AWS's mark, in a dark tile: 36px in lists, 47px on an account's own page. */
export function ProviderTile({ provider, size = 36 }: { provider: Provider; size?: 36 | 47 }) {
  const icon = size === 36 ? 19 : 25;
  return (
    <span className="set-tile" data-size={size} aria-hidden="true">
      {provider === 'github' ? <BranchIcon size={icon} /> : <CloudIcon size={icon} />}
    </span>
  );
}

export function ProviderIcon({ provider, size }: { provider: Provider; size: number }) {
  return provider === 'github' ? <BranchIcon size={size} /> : <CloudIcon size={size} />;
}

export type Tone = 'failed' | 'waiting' | 'neutral' | 'ok';

/**
 * A status as a pill. failed: red tint with a cross ("Expired 2 days ago", "Can’t be read"); waiting: amber
 * ("Expires in 6 days"); neutral: dashed ("Not on this PC"). `solid` is the large heading badge on an
 * account's page.
 */
export function StatusPill({ tone, solid = false, children }: { tone: Exclude<Tone, 'ok'>; solid?: boolean; children: ReactNode }) {
  return (
    <span className="set-pill" data-tone={tone} data-solid={solid || undefined}>
      {tone === 'failed' && !solid && <CrossIcon size={12} />}
      {children}
    </span>
  );
}

/** OK: a green dot and the word, quiet. */
export function OkStatus({ children = 'OK' }: { children?: ReactNode }) {
  return (
    <span className="set-ok">
      <span className="set-dot" data-tone="ok" />
      {children}
    </span>
  );
}

/** A small round dot: green live, red broken, gray none. */
export function Dot({ tone }: { tone: Tone }) {
  return <span className="set-dot" data-tone={tone} aria-hidden="true" />;
}

/**
 * One thing that needs Mike, with a colored bar on its left edge: red broken, amber expiring, gray a repo not
 * on this PC, green a check that passed. Its actions sit on the right.
 */
export function Notice({ tone, title, children, actions, role }: { tone: Tone; title: ReactNode; children?: ReactNode; actions?: ReactNode; role?: 'alert' | 'status' }) {
  return (
    <div className="set-notice" data-tone={tone} role={role}>
      <div className="set-notice-text">
        <span className="set-notice-title">{title}</span>
        {children && <span className="set-notice-detail">{children}</span>}
      </div>
      {actions && <div className="set-notice-actions">{actions}</div>}
    </div>
  );
}

/** A command to run in a terminal, in a mono box. Selectable, so it can be copied. */
export function Command({ children }: { children: string }) {
  return <code className="set-command">{children}</code>;
}

/** The dark rounded panel lists and detail grids sit in. */
export function Panel({ children, className, label }: { children: ReactNode; className?: string; label?: string }) {
  return (
    <div className={`set-panel${className ? ` ${className}` : ''}`} role={label ? 'group' : undefined} aria-label={label}>
      {children}
    </div>
  );
}

/** A section's title, its count, and its action on the right. */
export function SectionTitle({ title, count, action, id }: { title: string; count?: ReactNode; action?: ReactNode; id?: string }) {
  return (
    <div className="set-section-title">
      <h2 id={id}>{title}</h2>
      {count !== undefined && <span className="set-count">{count}</span>}
      <span className="spacer" />
      {action}
    </div>
  );
}

/** Branch names in a row with arrows between: master → staging → production. */
export function BranchChain({ branches }: { branches: string[] }) {
  return (
    // Each arrow stays with the branch before it, so a long path wraps after an arrow, never between a branch and it.
    <span className="set-chain">
      {branches.map((branch, index) => (
        <span key={branch} className="set-chain-item">
          <span className="set-mono">{branch}</span>
          {index < branches.length - 1 && <ArrowRightIcon size={13} />}
        </span>
      ))}
    </span>
  );
}

/** The chevron at the end of a row that opens something. */
export function RowChevron() {
  return (
    <span className="set-row-chevron" aria-hidden="true">
      <ChevronIcon size={18} />
    </span>
  );
}

/** A step in a running check: done (green check), running (spinner arc), or not started (hollow). */
export function CheckStepRow({ state, children }: { state: 'done' | 'running' | 'pending'; children: ReactNode }) {
  return (
    <li className="set-step" data-state={state}>
      <span className="set-step-icon" aria-hidden="true">
        {state === 'done' ? <CheckIcon size={14} /> : state === 'running' ? <span className="set-spinner" /> : <span className="set-hollow" />}
      </span>
      {children}
    </li>
  );
}

/** A label and its value in a two-column grid ("Signed in as · mdavis-lh"). */
export function Facts({ rows }: { rows: [string, ReactNode][] }) {
  return (
    <dl className="set-facts">
      {rows.map(([label, value]) => (
        <div key={label} className="set-fact">
          <dt>{label}</dt>
          <dd>{value}</dd>
        </div>
      ))}
    </dl>
  );
}

/**
 * A modal over the Settings page: the page dims behind it, Tab stays inside, Escape and the scrim close it,
 * and focus goes back where it was.
 */
export function SettingsDialog({ label, onClose, children, footer, width = 560 }: { label: string; onClose: () => void; children: ReactNode; footer?: ReactNode; width?: number }) {
  const focus = useDialogFocus();
  // Focus moves into the dialog as it opens (unless a field inside took it), so Escape and Tab work at once.
  useEffect(() => {
    const dialog = focus.ref.current;
    if (dialog && !dialog.contains(document.activeElement)) dialog.focus();
  }, [focus.ref]);
  return (
    <div className="set-overlay" onMouseDown={(event) => event.target === event.currentTarget && onClose()}>
      <div
        ref={focus.ref}
        role="dialog"
        aria-modal="true"
        aria-label={label}
        tabIndex={-1}
        className="set-dialog"
        style={{ width }}
        onKeyDown={(event) => {
          if (event.key === 'Escape') {
            event.stopPropagation();
            onClose();
          }
          focus.onKeyDown(event);
        }}
      >
        <div className="set-dialog-body">{children}</div>
        {footer && <div className="set-dialog-footer">{footer}</div>}
      </div>
    </div>
  );
}

/** The page frame: centered, padded, with the board's gaps. Strip pages use their own frame. */
export function SettingsFrame({ children, narrow = false }: { children: ReactNode; narrow?: boolean }) {
  return (
    <div className="set-page" data-narrow={narrow || undefined}>
      {children}
    </div>
  );
}

/** A watched repo's status: OK quietly, the rest as pills (not on this PC dashed). */
export function RepoStatusBadge({ repo, settings }: { repo: WatchedRepo; settings: Settings }) {
  const status = repoStatus(repo, settings);
  if (status === 'ok') return <OkStatus />;
  return <StatusPill tone={status === 'notOnPc' ? 'neutral' : 'failed'}>{REPO_STATUS_LABELS[status]}</StatusPill>;
}

/**
 * One watched repo in a list (Settings home, an account's page): its name, which accounts read it, its deploy
 * branches, and its status. Opens the repo's page.
 */
export function WatchedRepoRow({ repo, settings }: { repo: WatchedRepo; settings: Settings }) {
  const github = findAccount(settings, repo.githubAccountId);
  const pipelines = pipelineCount(repo);
  const sub = [github?.name ?? 'GitHub', pipelines === 0 ? 'no pipelines' : pipelines === 1 ? '1 pipeline' : `${pipelines} pipelines`].join(' · ');
  return (
    <a href={repoSettingsHref(repo.repo)} className="set-repo-row">
      <span className="set-repo-row-name">
        <span className="set-repo-row-title">{repo.repo}</span>
        <span className="set-repo-row-sub">{sub}</span>
      </span>
      <span className="set-repo-row-branches">
        <BranchChain branches={repo.deployBranches.map((branch) => branch.name)} />
      </span>
      <span className="set-repo-row-status">
        <RepoStatusBadge repo={repo} settings={settings} />
      </span>
      <RowChevron />
    </a>
  );
}
