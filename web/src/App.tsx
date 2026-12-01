import { useEffect, useState } from 'react';
import { areas, type Area } from './registry';
import { buildNavigation, findPage, landingHref } from './navigation';
import { readLastTool, rememberLastTool } from './lastTool';
import { OpsGate } from './OpsGate';
import { Shell } from './Shell';

/**
 * Which address to show. Opening Wren at / lands on the last tool used (JSON the first time), and a built
 * area's own address goes to its first tool; both swap the address in place, without a reload.
 */
function resolveStartPath(registry: Area[]): string {
  const path = window.location.pathname;
  let target = path;

  if (path === '/') {
    target = landingHref(registry, readLastTool());
  } else {
    const page = findPage(registry, path);
    const area = buildNavigation(registry).find((candidate) => candidate.id === page.areaId);
    if (area?.href && !page.toolId && !page.notFound && area.id !== 'ops') target = area.href;
  }

  if (target !== path) window.history.replaceState(null, '', target + window.location.hash);
  return target;
}

/** The Wren app: the shell around the page the address points at, with Ops behind its Glance lock. */
export function App({ registry = areas }: { registry?: Area[] }) {
  const [path] = useState(() => resolveStartPath(registry));
  const page = findPage(registry, path);

  useEffect(() => {
    if (page.toolId) rememberLastTool(path);
  }, [path, page.toolId]);

  const shell = <Shell registry={registry} page={page} />;
  // Every Ops address is locked, so nothing under /ops shows without a working Glance link.
  return page.areaId === 'ops' ? <OpsGate>{shell}</OpsGate> : shell;
}
