import type { Area, AreaId } from './registry';

export interface NavTool {
  id: string;
  name: string;
  href: string;
}

export interface NavArea {
  id: AreaId;
  name: string;
  /** Only built tools. An area with none has an empty list and nothing to link to. */
  tools: NavTool[];
}

/** What the current address points at. */
export interface Page {
  areaId?: AreaId;
  toolId?: string;
  notFound?: true;
}

export function toolHref(areaId: AreaId, toolId: string): string {
  return `/${areaId}/${toolId}`;
}

/** The navigation for a registry: every area, each listing only its built tools. */
export function buildNavigation(areas: Area[]): NavArea[] {
  return areas.map((area) => ({
    id: area.id,
    name: area.name,
    tools: area.tools
      .filter((tool) => tool.built)
      .map((tool) => ({ id: tool.id, name: tool.name, href: toolHref(area.id, tool.id) })),
  }));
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
