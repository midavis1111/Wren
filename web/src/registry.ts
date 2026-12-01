/**
 * Every area of Wren and every tool known so far (docs/design/REQUIREMENTS.md §4), each marked built or not.
 * The navigation shows only built tools, so marking a tool `built: true` here is all it takes to make it appear.
 * Each area's color is one CSS token, `--area-<id>`, defined in styles.css.
 * Settings is not one of the four areas: the shell shows it apart, as a button on the top bar or the rail,
 * once it has a built tool.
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
 * above the content. The strip layout shows neither.
 */
export type Sections = 'list' | 'pills';

export interface Area {
  id: AreaId;
  name: string;
  sections: Sections;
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
    sections: 'list',
    // Nothing built yet, so the shell shows no Settings button.
    tools: [],
  },
];
