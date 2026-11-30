import { useEffect, useState, type ReactNode } from 'react';
import { areas, type Area, type AreaId } from './registry';
import { buildNavigation, findPage, type NavArea } from './navigation';
import { GlanceLinks } from './GlanceLinks';
import { OpsPage } from './OpsPage';

/** The page for each built tool, keyed `<area id>/<tool id>`. A built tool without one shows its name. */
const toolPages: Record<string, () => ReactNode> = {
  'settings/glance-links': () => <GlanceLinks />,
};

/** An area's own page at /<area id>, in place of the list of its tools. Ops shows only what its locked API returns. */
const areaPages: Partial<Record<AreaId, () => ReactNode>> = {
  ops: () => <OpsPage />,
};

/**
 * The Wren shell: navigation built from the registry and the page the address points at.
 * Layout and look are provisional until Design's shell handoff lands.
 */
export function App({ registry = areas }: { registry?: Area[] }) {
  const status = useServerStatus();
  const nav = buildNavigation(registry);
  const page = findPage(registry, window.location.pathname);
  const area = nav.find((candidate) => candidate.id === page.areaId);
  const tool = area?.tools.find((candidate) => candidate.id === page.toolId);

  return (
    <div className="shell" data-area={area?.id}>
      <header className="shell-header">
        <h1>Wren</h1>
        {area && (
          <span className="area-marker" data-testid="active-area">
            {area.name}
          </span>
        )}
        <p className="status">Server: {status}</p>
      </header>

      <nav aria-label="Wren" className="shell-nav">
        {nav.map((navArea) => (
          <NavGroup key={navArea.id} area={navArea} activeAreaId={area?.id} activeToolId={tool?.id} />
        ))}
      </nav>

      <main className="shell-main">
        {page.notFound ? (
          <h2>Not found</h2>
        ) : tool && area ? (
          toolPages[`${area.id}/${tool.id}`]?.() ?? <h2>{tool.name}</h2>
        ) : area ? (
          areaPages[area.id]?.() ?? <AreaHome area={area} />
        ) : (
          <p className="muted">Pick a tool.</p>
        )}
      </main>
    </div>
  );
}

function NavGroup({ area, activeAreaId, activeToolId }: { area: NavArea; activeAreaId?: string; activeToolId?: string }) {
  const headingId = `nav-${area.id}`;
  return (
    <div role="group" aria-labelledby={headingId} className="nav-group" data-area={area.id}>
      <span id={headingId} className="nav-area" aria-current={area.id === activeAreaId && !activeToolId ? 'page' : undefined}>
        {area.name}
      </span>
      {area.tools.length === 0 ? (
        <span className="nav-coming">Coming</span>
      ) : (
        <ul>
          {area.tools.map((navTool) => (
            <li key={navTool.id}>
              <a href={navTool.href} aria-current={area.id === activeAreaId && navTool.id === activeToolId ? 'page' : undefined}>
                {navTool.name}
              </a>
            </li>
          ))}
        </ul>
      )}
    </div>
  );
}

function AreaHome({ area }: { area: NavArea }) {
  return (
    <>
      <h2>{area.name}</h2>
      {area.tools.length === 0 ? (
        <p className="muted">No tools here yet.</p>
      ) : (
        <ul>
          {area.tools.map((navTool) => (
            <li key={navTool.id}>
              <a href={navTool.href}>{navTool.name}</a>
            </li>
          ))}
        </ul>
      )}
    </>
  );
}

function useServerStatus() {
  const [status, setStatus] = useState('checking…');

  useEffect(() => {
    let cancelled = false;
    fetch('/api/health')
      .then((response) => (response.ok ? response.json() : Promise.reject(new Error(String(response.status)))))
      .then((body: { status: string }) => !cancelled && setStatus(body.status))
      .catch(() => !cancelled && setStatus('unreachable'));
    return () => {
      cancelled = true;
    };
  }, []);

  return status;
}
