/**
 * Every area of Wren and every tool known so far (docs/design/REQUIREMENTS.md §4), each marked built or not.
 * The navigation shows only built tools, so marking a tool `built: true` here is all it takes to make it appear.
 * Each area's color is one CSS token, `--area-<id>`, defined in styles.css.
 * Settings is not one of the four areas: the shell shows it apart, as a button on the top bar or the rail,
 * once it has a built tool. It draws its own page (sections: 'page'); its tools are the sections of that page,
 * listed here so Jump to a tool finds them.
 */

export type AreaId = 'utilities' | 'ops' | 'payments' | 'work' | 'settings';

export interface Tool {
  /** The tool's path segment: the tool lives at /<area id>/<tool id>. */
  id: string;
  name: string;
  built: boolean;
  /** One line under the tool's name in its page header. */
  description?: string;
}

/**
 * How the normal layout shows an area's tools: a list on the left side, or a row of section pills
 * above the content; or, for 'page', neither and no page header: the area draws its own page, at /<area id>.
 * The strip layout shows no list or pills.
 */
export type Sections = 'list' | 'pills' | 'page';

export interface Area {
  id: AreaId;
  name: string;
  sections: Sections;
  /**
   * The area's own address is a built page of its own (Ops' session board), so the area is built, in its
   * color and linking there, before any of its tools is.
   */
  home?: true;
  tools: Tool[];
}

export const areas: Area[] = [
  {
    id: 'utilities',
    name: 'Utilities',
    sections: 'list',
    tools: [
      {
        id: 'json',
        name: 'JSON',
        built: true,
        description: 'Validate, format and explore. Nothing leaves this machine.',
      },
      { id: 'jwt', name: 'JWT decoder', built: false },
      { id: 'base64-url', name: 'Base64 and URL encode/decode', built: false },
      { id: 'query-string', name: 'Query-string parser', built: false },
      { id: 'json-diff', name: 'JSON diff', built: false },
      { id: 'json-to-csharp', name: 'JSON to C# classes', built: false },
      { id: 'timestamps', name: 'Timestamp converter', built: false },
      { id: 'generators', name: 'Generators (GUIDs, hashes)', built: false },
      { id: 'formatters', name: 'Formatters (text diff, XML, SQL, CSV to JSON)', built: false },
      { id: 'regex', name: 'Regex tester', built: false },
      { id: 'cron', name: 'Cron explainer', built: false },
    ],
  },
  {
    id: 'ops',
    name: 'Ops',
    sections: 'pills',
    home: true,
    tools: [
      { id: 'aws-pipelines', name: 'AWS pipelines', built: false },
      { id: 'github-actions', name: 'GitHub Actions', built: false },
      { id: 'cache-health', name: 'Cache health', built: false },
    ],
  },
  {
    id: 'payments',
    name: 'Payments',
    sections: 'list',
    tools: [
      { id: 'transactions', name: 'Transaction lookup', built: false },
      { id: 'reference', name: 'Reference library', built: false },
    ],
  },
  {
    id: 'work',
    name: 'Work',
    sections: 'pills',
    tools: [
      { id: 'specs', name: 'Specs', built: false },
      { id: 'ready', name: 'Ready to start', built: false },
      { id: 'pull-requests', name: 'Pull requests', built: false },
    ],
  },
  {
    id: 'settings',
    name: 'Settings',
    sections: 'page',
    tools: [
      { id: 'accounts', name: 'Accounts', built: true },
      { id: 'watched-repos', name: 'Watched repos', built: true },
      // Test mode (#34): its own page, where Ops is switched to simulated data and simulations are fired.
      { id: 'test', name: 'Test', built: true },
    ],
  },
];
