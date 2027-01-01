import { readFileSync } from 'node:fs';
import { resolve } from 'node:path';
import { LOOK_METADATA, LOOKS } from './looks';

describe('LOOK_METADATA', () => {
  it('gives every look a unique id, a label and both previews', () => {
    const ids = LOOK_METADATA.map((look) => look.id);

    expect(ids).toEqual([...LOOKS]);
    expect(new Set(ids).size).toBe(LOOK_METADATA.length);

    for (const look of LOOK_METADATA) {
      expect(look.label.trim().length, look.id).toBeGreaterThan(0);
      for (const theme of ['dark', 'light'] as const) {
        const palette = look.preview[theme];
        expect(palette.ground.trim().length, `${look.id} ${theme} ground`).toBeGreaterThan(0);
        expect(palette.surface.trim().length, `${look.id} ${theme} surface`).toBeGreaterThan(0);
        expect(palette.accent.trim().length, `${look.id} ${theme} accent`).toBeGreaterThan(0);
        expect(palette.edge.trim().length, `${look.id} ${theme} edge`).toBeGreaterThan(0);
      }
    }
  });

  it('matches the look list index.html reads before Angular boots', () => {
    const html = readFileSync(resolve((globalThis as unknown as { process: { cwd(): string } }).process.cwd(), 'src/index.html'), 'utf8');
    const match = /if \(!\[([^\]]*)\]\.includes\(look\)\)/.exec(html);

    expect(match).not.toBeNull();
    const htmlLooks = Array.from(match![1].matchAll(/'([^']+)'/g), (entry) => entry[1]);

    expect(htmlLooks).toEqual([...LOOKS]);
  });
});
