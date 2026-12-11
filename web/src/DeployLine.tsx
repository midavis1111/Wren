import type { ReactNode } from 'react';
import { CheckIcon, CrossIcon } from './icons';
import { deployComplete, deployMarks, shortDeployError, type BeanstalkDeploy } from './opsModel';
import { formatAge, formatTime } from './time';

/*
 * The deploy progress line (spec #62, Design's "Ops · deploy progress", chosen A): one line under a Beanstalk deploy's
 * run, the same on the Edge strip and on the normal page, only its size differs. Awareness only: no buttons in it.
 */

/** The count beside the marks: "1 of 3" new servers up, or "2 of 3 old shut down". */
function count(deploy: BeanstalkDeploy): string {
  return deploy.step === 2 ? `${deploy.healthy} of ${deploy.target}` : `${deploy.shutDown} of ${deploy.target} old shut down`;
}

/**
 * Where a deploy is, in one row that never grows: the step, its marks and count on steps 2 and 4, and the finish time at
 * the right. The row is one line high and wraps what doesn't fit out of sight, so the finish time, last, is the first to
 * go. Failed: where it stopped, that the old servers are still live, and (normal page only) Beanstalk's first sentence,
 * all of it on hover. Finished: Complete, and how long it took.
 */
export function DeployLine({ deploy, size, children }: { deploy: BeanstalkDeploy; size: 'edge' | 'normal'; children?: ReactNode }) {
  const icon = size === 'edge' ? 17 : 13;
  let parts: ReactNode;
  if (deploy.failed) {
    parts = (
      <>
        <span className="deploy-stopped">
          <CrossIcon size={icon} />
          Stopped at {deploy.stepName}
        </span>
        <span className="deploy-still-live">old servers still live</span>
        {size === 'normal' && deploy.error && (
          <span className="deploy-error" title={deploy.error}>
            “{shortDeployError(deploy.error)}”
          </span>
        )}
      </>
    );
  } else if (deployComplete(deploy)) {
    const took = deploy.startedAt && deploy.finishedAt ? new Date(deploy.finishedAt).getTime() - new Date(deploy.startedAt).getTime() : null;
    parts = (
      <>
        <span className="deploy-complete">
          <CheckIcon size={icon} />
          Complete
        </span>
        {took !== null && <span className="deploy-took">took {formatAge(took)}</span>}
      </>
    );
  } else {
    const marks = deployMarks(deploy);
    const live = deploy.steps === 5 && deploy.step === 4;
    parts = (
      <>
        <span className="deploy-step">
          Step {deploy.step} of {deploy.steps}
        </span>
        {live ? (
          <>
            <span className="deploy-live">Live</span>
            <span className="deploy-cleaning">· cleaning up</span>
          </>
        ) : (
          <span className="deploy-name">{deploy.stepName}</span>
        )}
        {marks && (
          <span className="deploy-marks" aria-hidden="true">
            {marks.map((mark, index) => (
              <span key={index} className="deploy-mark" data-mark={mark} />
            ))}
          </span>
        )}
        {marks && <span className="deploy-count">{count(deploy)}</span>}
        {deploy.finishAt && <span className="deploy-finish">done ~{formatTime(new Date(deploy.finishAt))}</span>}
      </>
    );
  }
  return (
    <div className="deploy-line" data-size={size} data-failed={deploy.failed ? 'true' : undefined}>
      <div className="deploy-line-row">{parts}</div>
      {children}
    </div>
  );
}
