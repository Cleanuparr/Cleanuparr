export const LOOK_IDS = [
  'clear-glass',
  'accent-light',
  'accent-edges',
  'cool-slate',
  'classic',
  'retro',
  'christmas',
  'terminal',
  'paper',
  'midnight',
  'blueprint',
  'halloween',
  'high-contrast',
] as const;

export type Look = (typeof LOOK_IDS)[number];

export const LOOKS = LOOK_IDS;

export interface LookPreviewPalette {
  readonly ground: string;
  readonly surface: string;
  readonly accent: string;
  readonly edge: string;
}

export interface LookPreview {
  readonly dark: LookPreviewPalette;
  readonly light: LookPreviewPalette;
}

export interface LookMetadata {
  readonly id: Look;
  readonly label: string;
  readonly preview: LookPreview;
}

const BRAND_ACCENT = 'var(--brand-500)';

type PaletteColors = readonly [ground: string, surface: string, accent: string, edge: string];

function palette([ground, surface, accent, edge]: PaletteColors): LookPreviewPalette {
  return { ground, surface, accent, edge };
}

function look(id: Look, label: string, dark: PaletteColors, light: PaletteColors): LookMetadata {
  return { id, label, preview: { dark: palette(dark), light: palette(light) } };
}

export const LOOK_METADATA: readonly LookMetadata[] = [
  look('clear-glass', 'Clear glass', ['#141415', '#3b3b40', BRAND_ACCENT, '#3b3b40'], ['#eeeef0', '#ffffff', BRAND_ACCENT, '#ffffff']),
  look('accent-light', 'Accent light', ['#121213', '#2e2e32', BRAND_ACCENT, '#2e2e32'], ['#f3f3f5', '#ffffff', BRAND_ACCENT, '#ffffff']),
  look('accent-edges', 'Accent edges', ['#131314', '#303035', BRAND_ACCENT, '#303035'], ['#f1f1f3', '#ffffff', BRAND_ACCENT, '#ffffff']),
  look('cool-slate', 'Cool slate', ['#101318', '#323944', BRAND_ACCENT, '#323944'], ['#e9edf2', '#ffffff', BRAND_ACCENT, '#ffffff']),
  look('classic', 'Classic', ['#202124', '#2a2b2f', BRAND_ACCENT, '#3c3e44'], ['#f4f5f7', '#ffffff', BRAND_ACCENT, '#dde0e5']),
  look('retro', 'Retro', ['#0b3a3e', '#3a3a3f', '#2a3fd0', '#55555c'], ['#008080', '#c3c3c3', '#2a3fd0', '#8a8a8a']),
  look('christmas', 'Christmas', ['#0c1a2b', '#15293f', '#d3343a', '#2c4a68'], ['#dcebf6', '#ffffff', '#d3343a', '#bcd3e5']),
  look('terminal', 'Terminal', ['#050805', '#080d09', '#22c55e', '#1c4a24'], ['#f3f1e7', '#f3f1e7', '#22c55e', '#0e5327']),
  look('paper', 'Paper', ['#1b1a18', '#1b1a18', '#a63a2b', '#4b4740'], ['#f6f1e6', '#f6f1e6', '#a63a2b', '#cdc3ae']),
  look('midnight', 'Midnight', ['#000000', '#000000', BRAND_ACCENT, '#262626'], ['#ffffff', '#ffffff', BRAND_ACCENT, '#dedede']),
  look('blueprint', 'Blueprint', ['#0d2f5a', '#0f3565', '#2c8cd6', '#5f8fc4'], ['#f5f9fd', '#ffffff', '#2c8cd6', '#6f9cc8']),
  look('halloween', 'Halloween', ['#100d14', '#1c1722', '#e26812', '#42364f'], ['#f6ead9', '#fffaf2', '#e26812', '#e0c5a3']),
  look('high-contrast', 'High contrast', ['#000000', '#000000', BRAND_ACCENT, '#ffffff'], ['#ffffff', '#ffffff', BRAND_ACCENT, '#000000']),
];

export function lookMetadata(look: Look): LookMetadata {
  const entry = LOOK_METADATA.find((item) => item.id === look);
  if (!entry) {
    throw new Error(`Unknown look: ${look}`);
  }
  return entry;
}
