import { useEffect, useState } from 'react';
import { areas, type Area } from './registry';
import { buildNavigation, findPage, landingHref } from './navigation';
import { readLastTool, rememberLastTool } from './lastTool';
import { OpsGate } from './OpsGate';
import { Shell } from './Shell';

/**
 * Which address to show. Every address that isn't a built tool's goes somewhere that is, so Wren never shows
 * an empty frame or a "Not found" page: a built area's own address goes to its first tool, and anything else
 * (/, an unbuilt area, an unbuilt or unknown tool, an unknown address) to the landing tool, the last tool
 * used or JSON. Ops is the exception: any Ops address is /ops, which opens only with a working Glance link.
 * The address is swapped in place, without a reload.
 */
function resolveStartPath(registry: Area[]): string {
  const path = window.location.pathname;
  const page = findPage(registry, path);
  const area = buildNavigation(registry).find((candidate) => candidate.id === page.areaId);
  let target = path;

  if (area?.id === 'ops') {
    if (!page.toolId) target = '/ops';
  } else if (!page.toolId) {
    target = area?.href && !page.notFound ? area.href : landingHref(registry, readLastTool());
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
