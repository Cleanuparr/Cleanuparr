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

export const LOOK_METADATA: readonly LookMetadata[] = [
  {
    id: 'clear-glass',
    label: 'Clear glass',
    preview: {
      dark: { ground: '#141415', surface: '#3b3b40', accent: BRAND_ACCENT, edge: '#3b3b40' },
      light: { ground: '#eeeef0', surface: '#ffffff', accent: BRAND_ACCENT, edge: '#ffffff' },
    },
  },
  {
    id: 'accent-light',
    label: 'Accent light',
    preview: {
      dark: { ground: '#121213', surface: '#2e2e32', accent: BRAND_ACCENT, edge: '#2e2e32' },
      light: { ground: '#f3f3f5', surface: '#ffffff', accent: BRAND_ACCENT, edge: '#ffffff' },
    },
  },
  {
    id: 'accent-edges',
    label: 'Accent edges',
    preview: {
      dark: { ground: '#131314', surface: '#303035', accent: BRAND_ACCENT, edge: '#303035' },
      light: { ground: '#f1f1f3', surface: '#ffffff', accent: BRAND_ACCENT, edge: '#ffffff' },
    },
  },
  {
    id: 'cool-slate',
    label: 'Cool slate',
    preview: {
      dark: { ground: '#101318', surface: '#323944', accent: BRAND_ACCENT, edge: '#323944' },
      light: { ground: '#e9edf2', surface: '#ffffff', accent: BRAND_ACCENT, edge: '#ffffff' },
    },
  },
  {
    id: 'classic',
    label: 'Classic',
    preview: {
      dark: { ground: '#202124', surface: '#2a2b2f', accent: BRAND_ACCENT, edge: '#3c3e44' },
      light: { ground: '#f4f5f7', surface: '#ffffff', accent: BRAND_ACCENT, edge: '#dde0e5' },
    },
  },
  {
    id: 'retro',
    label: 'Retro',
    preview: {
      dark: { ground: '#0b3a3e', surface: '#3a3a3f', accent: '#2a3fd0', edge: '#55555c' },
      light: { ground: '#008080', surface: '#c3c3c3', accent: '#2a3fd0', edge: '#8a8a8a' },
    },
  },
  {
    id: 'christmas',
    label: 'Christmas',
    preview: {
      dark: { ground: '#0c1a2b', surface: '#15293f', accent: '#d3343a', edge: '#2c4a68' },
      light: { ground: '#dcebf6', surface: '#ffffff', accent: '#d3343a', edge: '#bcd3e5' },
    },
  },
  {
    id: 'terminal',
    label: 'Terminal',
    preview: {
      dark: { ground: '#050805', surface: '#080d09', accent: '#22c55e', edge: '#1c4a24' },
      light: { ground: '#f3f1e7', surface: '#f3f1e7', accent: '#22c55e', edge: '#0e5327' },
    },
  },
  {
    id: 'paper',
    label: 'Paper',
    preview: {
      dark: { ground: '#1b1a18', surface: '#1b1a18', accent: '#a63a2b', edge: '#4b4740' },
      light: { ground: '#f6f1e6', surface: '#f6f1e6', accent: '#a63a2b', edge: '#cdc3ae' },
    },
  },
  {
    id: 'midnight',
    label: 'Midnight',
    preview: {
      dark: { ground: '#000000', surface: '#000000', accent: BRAND_ACCENT, edge: '#262626' },
      light: { ground: '#ffffff', surface: '#ffffff', accent: BRAND_ACCENT, edge: '#dedede' },
    },
  },
  {
    id: 'blueprint',
    label: 'Blueprint',
    preview: {
      dark: { ground: '#0d2f5a', surface: '#0f3565', accent: '#2c8cd6', edge: '#5f8fc4' },
      light: { ground: '#f5f9fd', surface: '#ffffff', accent: '#2c8cd6', edge: '#6f9cc8' },
    },
  },
  {
    id: 'halloween',
    label: 'Halloween',
    preview: {
      dark: { ground: '#100d14', surface: '#1c1722', accent: '#e26812', edge: '#42364f' },
      light: { ground: '#f6ead9', surface: '#fffaf2', accent: '#e26812', edge: '#e0c5a3' },
    },
  },
  {
    id: 'high-contrast',
    label: 'High contrast',
    preview: {
      dark: { ground: '#000000', surface: '#000000', accent: BRAND_ACCENT, edge: '#ffffff' },
      light: { ground: '#ffffff', surface: '#ffffff', accent: BRAND_ACCENT, edge: '#000000' },
    },
  },
];

export function lookMetadata(look: Look): LookMetadata {
  const entry = LOOK_METADATA.find((item) => item.id === look);
  if (!entry) {
    throw new Error(`Unknown look: ${look}`);
  }
  return entry;
}
