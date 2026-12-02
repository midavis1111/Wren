import type { Area, AreaId, Sections } from './registry';

export interface NavTool {
  id: string;
  name: string;
  href: string;
}

export interface NavArea {
  id: AreaId;
  name: string;
  sections: Sections;
  /** True once the area has a built tool or a home page. An area with neither shows dimmed and can't be clicked. */
  built: boolean;
  /** Where clicking the area goes: its own page ('page' areas and a home), else its first built tool. None while nothing is built. */
  href: string | undefined;
  /** Only built tools. */
  tools: NavTool[];
}

/** What the current address points at. */
export interface Page {
  areaId?: AreaId;
  toolId?: string;
  notFound?: true;
}

/** Where Wren opens the first time, before any tool has been used. */
export const FIRST_RUN_HREF = '/utilities/json';

export function toolHref(areaId: AreaId, toolId: string): string {
  return `/${areaId}/${toolId}`;
}

/** The navigation for a registry: every area, each listing only its built tools. */
export function buildNavigation(areas: Area[]): NavArea[] {
  return areas.map((area) => {
    const tools = area.tools
      .filter((tool) => tool.built)
      .map((tool) => ({ id: tool.id, name: tool.name, href: toolHref(area.id, tool.id) }));
    const built = tools.length > 0 || area.home === true;
    const ownPage = area.home === true || area.sections === 'page';
    const href = !built ? undefined : ownPage ? `/${area.id}` : tools[0].href;
    return { id: area.id, name: area.name, sections: area.sections, built, href, tools };
  });
}

/** Resolves an address (/<area> or /<area>/<tool>) against the registry. Unbuilt tools are not pages. */
export function findPage(areas: Area[], pathname: string): Page {
  const [areaSegment, toolSegment, ...rest] = pathname.split('/').filter(Boolean);
  if (!areaSegment) return {};

  const area = areas.find((candidate) => candidate.id === areaSegment);
  if (!area) return { notFound: true };
  if (!toolSegment) return { areaId: area.id };

  const tool = area.tools.find((candidate) => candidate.id === toolSegment && candidate.built);
  if (!tool || rest.length > 0) return { areaId: area.id, notFound: true };
  return { areaId: area.id, toolId: tool.id };
}

/** Where opening Wren lands: the last tool used while it is still a built tool, else JSON. */
export function landingHref(areas: Area[], lastToolHref: string | null): string {
  if (lastToolHref?.startsWith('/')) {
    const page = findPage(areas, lastToolHref);
    if (page.toolId && !page.notFound) return lastToolHref;
  }
  return FIRST_RUN_HREF;
}
