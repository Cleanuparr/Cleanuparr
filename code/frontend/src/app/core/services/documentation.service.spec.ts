import { readFileSync, readdirSync, Dirent } from 'node:fs';
import { resolve } from 'node:path';
import { TestBed } from '@angular/core/testing';
import { DocumentationService } from './documentation.service';

interface ServiceWithMappings {
  fieldMappings: Record<string, Record<string, string>>;
}

function cwd(): string {
  return (globalThis as unknown as { process: { cwd(): string } }).process.cwd();
}

function templateFiles(directory: string): string[] {
  const files: string[] = [];
  for (const entry of readdirSync(directory, { withFileTypes: true }) as Dirent[]) {
    const path = `${directory}/${entry.name}`;
    if (entry.isDirectory()) {
      files.push(...templateFiles(path));
    } else if (entry.name.endsWith('.html')) {
      files.push(path);
    }
  }
  return files;
}

function helpKeys(): string[] {
  const keys = new Set<string>();
  for (const file of templateFiles(resolve(cwd(), 'src'))) {
    const content = readFileSync(file, 'utf8');
    for (const match of content.matchAll(/helpKey="([^"]+)"/g)) {
      keys.add(match[1]);
    }
  }
  return [...keys];
}

function attribute(attributes: string, name: string): string | undefined {
  return new RegExp(`\\b${name}="([^"]*)"`).exec(attributes)?.[1];
}

function slug(title: string, prefix?: string): string {
  const base = title
    .toLowerCase()
    .replace(/[^a-z0-9\s-]/g, '')
    .replace(/\s+/g, '-')
    .replace(/-+/g, '-')
    .trim();
  return prefix ? `${prefix}-${base}` : base;
}

function docsContent(section: string): string {
  const paths = [
    resolve(cwd(), '../../docs/docs/configuration', section, 'index.mdx'),
    resolve(cwd(), '../../docs/docs/configuration', `${section}.mdx`),
  ];
  for (const path of paths) {
    try {
      return readFileSync(path, 'utf8');
    } catch {
      // try the next layout
    }
  }
  throw new Error(`No docs page found for ${section}`);
}

function headingIds(section: string): Set<string> {
  const content = docsContent(section);
  const ids = new Set<string>();
  for (const match of content.matchAll(/\bid="([^"]+)"/g)) {
    ids.add(match[1]);
  }
  const token = /<(\/?)PrefixedSection([^>]*)>|<ConfigSection([^>]*)>|<SectionTitle([^>]*)>([\s\S]*?)<\/SectionTitle>/g;
  const prefixes: string[] = [];
  for (const match of content.matchAll(token)) {
    if (match[2] !== undefined) {
      if (match[1] === '/') {
        prefixes.pop();
      } else {
        prefixes.push(attribute(match[2], 'prefix') ?? '');
      }
      continue;
    }
    const prefix = prefixes.filter((value) => value !== '').at(-1);
    if (match[3] !== undefined) {
      const title = attribute(match[3], 'title');
      if (!title) {
        continue;
      }
      ids.add(attribute(match[3], 'id') ?? slug(title, prefix));
    } else if (match[4] !== undefined) {
      ids.add(attribute(match[4], 'id') ?? slug(match[5].trim()));
    }
  }
  return ids;
}

describe('DocumentationService', () => {
  function setup(): { service: DocumentationService; mappings: Record<string, Record<string, string>>; open: ReturnType<typeof vi.fn> } {
    TestBed.configureTestingModule({});
    const service = TestBed.inject(DocumentationService);
    const mappings = (service as unknown as ServiceWithMappings).fieldMappings;
    const open = vi.fn(() => null);
    vi.spyOn(window, 'open').mockImplementation(open);
    return { service, mappings, open };
  }

  afterEach(() => {
    vi.restoreAllMocks();
  });

  it('maps every help key used in the templates', () => {
    const { mappings } = setup();
    const keys = helpKeys();

    expect(keys.length).toBeGreaterThan(0);
    for (const key of keys) {
      const separator = key.indexOf(':');
      const section = key.slice(0, separator);
      const field = key.slice(separator + 1);
      expect(mappings[section]?.[field], key).toBeTruthy();
    }
  });

  it('points every mapped field at a heading id that exists in the docs', () => {
    const { mappings } = setup();

    for (const [section, fields] of Object.entries(mappings)) {
      const ids = headingIds(section);
      for (const [field, anchor] of Object.entries(fields)) {
        expect(ids.has(anchor), `${section}:${field} -> ${anchor}`).toBe(true);
      }
    }
  });

  it('opens the docs for the download cleaner client field', () => {
    const { service, open } = setup();

    service.openFieldDocumentation('download-cleaner', 'downloadClient');

    expect(open).toHaveBeenLastCalledWith(expect.stringContaining('/docs/configuration/download-cleaner?seeding-rules'), '_blank', 'noopener,noreferrer');
  });

  it('opens the docs for the download client API key field', () => {
    const { service, open } = setup();

    service.openFieldDocumentation('download-client', 'apiKey');

    expect(open).toHaveBeenLastCalledWith(expect.stringContaining('/docs/configuration/download-client?api-key'), '_blank', 'noopener,noreferrer');
  });

  it('opens the docs for the scheduling fields of the malware blocker and queue cleaner', () => {
    const { service, open } = setup();

    service.openFieldDocumentation('malware-blocker', 'scheduleEvery');
    expect(open).toHaveBeenLastCalledWith(expect.stringContaining('/docs/configuration/malware-blocker?scheduling-mode'), '_blank', 'noopener,noreferrer');

    service.openFieldDocumentation('malware-blocker', 'scheduleUnit');
    expect(open).toHaveBeenLastCalledWith(expect.stringContaining('/docs/configuration/malware-blocker?scheduling-mode'), '_blank', 'noopener,noreferrer');

    service.openFieldDocumentation('queue-cleaner', 'scheduleEvery');
    expect(open).toHaveBeenLastCalledWith(expect.stringContaining('/docs/configuration/queue-cleaner?scheduling-mode'), '_blank', 'noopener,noreferrer');

    service.openFieldDocumentation('queue-cleaner', 'scheduleUnit');
    expect(open).toHaveBeenLastCalledWith(expect.stringContaining('/docs/configuration/queue-cleaner?scheduling-mode'), '_blank', 'noopener,noreferrer');
  });
});
