import { Fragment } from 'react';
import { DeployLine } from './DeployLine';
import { breakPoints, type RunLine } from './edgeModel';
import type { BeanstalkDeploy } from './opsModel';
import { CheckIcon, ClockIcon, CrossIcon, ExternalIcon, HandIcon, RunningIcon } from './icons';

/*
 * One run line, as an Edge column draws it (#48) and as the open card's Moving lists it (item 9 of the spec #42
 * review-3 walk): the same line in both places.
 */

function LineIcon({ line }: { line: RunLine }) {
  switch (line.state) {
    case 'failed':
      return <CrossIcon size={20} />;
    case 'waiting':
      return <HandIcon size={20} />;
    case 'queued':
      return <ClockIcon size={20} />;
    case 'passed':
      return <CheckIcon size={20} />;
    default:
      return <RunningIcon size={20} />;
  }
}

/** A name that wraps after its "-", ".", "/" and "_" before anywhere else, never cut (item 8). */
function Breakable({ text }: { text: string }) {
  return (
    <>
      {breakPoints(text).map((piece, index) => (
        <Fragment key={index}>
          {index > 0 && <wbr />}
          {piece}
        </Fragment>
      ))}
    </>
  );
}

/**
 * One run or walk, one line: icon, name, kind, state word, time; a failed or waiting run opens its page. Never Approve.
 * A walk (#49) has no page to open, and names its issue on hover.
 */
export function EdgeLine({ line }: { line: RunLine }) {
  const open = (line.state === 'failed' || line.state === 'waiting') && line.url;
  if (line.deploy) return <DeployingLine line={line} deploy={line.deploy} open={open ? line.url : null} />;
  return (
    <li className="edge-line" data-kind={line.kind} data-state={line.state} title={line.issue ? `Issue #${line.issue}` : undefined}>
      <span className="edge-line-icon">
        <LineIcon line={line} />
      </span>
      <span className="edge-line-name">
        <Breakable text={line.name} />
        {line.repo && (
          <span className="edge-line-repo">
            {' · '}
            <Breakable text={line.repo} />
          </span>
        )}
      </span>
      {/* A walk's name already says Walk. */}
      {line.kind !== 'walk' && <span className="edge-line-kind">{line.kind === 'action' ? 'Action' : 'Pipeline'}</span>}
      <span className="edge-line-word">{line.word}</span>
      <span className="edge-line-time">{line.time}</span>
      {open && (
        <a className="edge-open" href={line.url!} target="_blank" rel="noreferrer" aria-label={`Open ${line.name}`}>
          Open
          <ExternalIcon size={16} />
        </a>
      )}
    </li>
  );
}

/**
 * A Beanstalk deploy's run, always exactly two lines (Design's boards 1 to 3): the run, its full name on one line, cut
 * rather than wrapped; then where the deploy is, with a failed run's Open at its end.
 */
function DeployingLine({ line, deploy, open }: { line: RunLine; deploy: BeanstalkDeploy; open: string | null }) {
  return (
    <li className="edge-line edge-line-deploying" data-kind={line.kind} data-state={line.state}>
      <div className="edge-line-head">
        <span className="edge-line-icon">
          <LineIcon line={line} />
        </span>
        <span className="edge-line-name" title={line.name}>
          {line.name}
        </span>
        <span className="edge-line-kind">Pipeline</span>
        <span className="edge-line-time">{line.time}</span>
      </div>
      <div className="edge-line-progress">
        <DeployLine deploy={deploy} size="edge">
          {open && (
            <a className="edge-open" href={open} target="_blank" rel="noreferrer" aria-label={`Open ${line.name}`}>
              Open
              <ExternalIcon size={15} />
            </a>
          )}
        </DeployLine>
      </div>
    </li>
  );
}
