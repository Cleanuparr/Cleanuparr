import { DestroyRef, Injectable, inject, signal, computed, effect } from '@angular/core';

export type Theme = 'dark' | 'light';
export type ThemePreference = Theme | 'system';

export enum RootDataKey {
  Theme = 'theme',
  PerformanceMode = 'performanceMode',
  FullWidth = 'fullWidth',
  Accent = 'accent',
  Look = 'look',
}

export const LOOKS = [
  'clear-glass',
  'accent-light',
  'accent-edges',
  'cool-slate',
] as const;
export type Look = (typeof LOOKS)[number];

const THEME_PREFERENCE_ORDER: readonly ThemePreference[] = ['dark', 'light', 'system'];

export const ACCENT_PRESETS = [
  'default',
  'blue',
  'green',
  'rose',
  'amber',
  'teal',
] as const;
export type AccentPreset = (typeof ACCENT_PRESETS)[number];
export type Accent = AccentPreset | 'custom';

// Preview swatch colors for each preset. These mirror the --brand-500 stop
// declared in styles/_accents.scss (and styles/_tokens.scss for 'default').
// Keep the two in sync — there is no SCSS-from-TS import path.
export const ACCENT_PRESET_HEX: Record<AccentPreset, string> = {
  default: '#8f45e6',
  blue:    '#3b82f6',
  green:   '#10b981',
  rose:    '#f43f5e',
  amber:   '#f59e0b',
  teal:    '#14b8a6',
};

// index.html reads the theme and look keys before Angular boots.
const THEME_KEY = 'cleanuparr-theme';
const PERFORMANCE_MODE_KEY = 'cleanuparr-performance-mode';
const FULL_WIDTH_KEY = 'cleanuparr-full-width';
const ACCENT_KEY = 'cleanuparr-accent';
const CUSTOM_ACCENT_KEY = 'cleanuparr-custom-accent';
const LOOK_KEY = 'cleanuparr-look';

// White text on a brighter fill drops below 4.5:1
const WHITE_TEXT_MAX_LUMINANCE = 1.05 / 4.5 - 0.05;

const DEFAULT_CUSTOM_ACCENT = '#8f45e6';
const DEFAULT_LOOK: Look = 'accent-light';
const HEX_COLOR_REGEX = /^#[0-9a-f]{6}$/i;
const BRAND_SHADES = [50, 100, 200, 300, 400, 500, 600, 700, 800, 900, 950] as const;

// Lightness stops per shade, tuned to match the visual weight of the default purple scale.
const LIGHTNESS_STOPS: Record<(typeof BRAND_SHADES)[number], number> = {
  50: 97,
  100: 93,
  200: 86,
  300: 75,
  400: 62,
  500: 50,
  600: 42,
  700: 34,
  800: 27,
  900: 20,
  950: 12,
};

@Injectable({ providedIn: 'root' })
export class ThemeService {
  private readonly root = document.documentElement;
  private readonly destroyRef = inject(DestroyRef);
  private readonly _preference = signal<ThemePreference>('system');
  private readonly _systemDark = signal(false);
  private readonly _performanceMode = signal(false);
  private readonly _fullWidth = signal(false);
  private readonly _accent = signal<Accent>('default');
  private readonly _customAccent = signal<string>(DEFAULT_CUSTOM_ACCENT);
  private readonly _look = signal<Look>(DEFAULT_LOOK);

  readonly theme = computed<Theme>(() => {
    const preference = this._preference();
    if (preference === 'dark' || preference === 'light')
    {
      return preference;
    }
    return this._systemDark() ? 'dark' : 'light';
  });
  readonly preference = this._preference.asReadonly();
  readonly performanceMode = this._performanceMode.asReadonly();
  readonly fullWidth = this._fullWidth.asReadonly();
  readonly accent = this._accent.asReadonly();
  readonly customAccent = this._customAccent.asReadonly();
  readonly look = this._look.asReadonly();

  constructor() {
    this.restoreFromStorage();
    this.watchSystemTheme();
    this.detectSystemPreferences();
    this.bindToDom();
  }

  cycleTheme(): void {
    const index = THEME_PREFERENCE_ORDER.indexOf(this._preference());
    const next = THEME_PREFERENCE_ORDER[(index + 1) % THEME_PREFERENCE_ORDER.length];
    this.setTheme(next);
  }

  setTheme(preference: ThemePreference): void {
    this._preference.set(preference);
    localStorage.setItem(THEME_KEY, preference);
  }

  togglePerformanceMode(): void {
    const next = !this._performanceMode();
    this._performanceMode.set(next);
    localStorage.setItem(PERFORMANCE_MODE_KEY, String(next));
  }

  toggleFullWidth(): void {
    const next = !this._fullWidth();
    this._fullWidth.set(next);
    localStorage.setItem(FULL_WIDTH_KEY, String(next));
  }

  setAccent(accent: Accent): void {
    this._accent.set(accent);
    localStorage.setItem(ACCENT_KEY, accent);
  }

  setLook(look: Look): void {
    this._look.set(look);
    localStorage.setItem(LOOK_KEY, look);
  }

  /**
   * Picks the right icon variant for the active theme. Asset filenames must
   * follow the `*-light.svg` (designed for dark backgrounds) /
   * `*-dark.svg` (designed for light backgrounds) convention.
   */
  themedIconSrc(src: string): string {
    if (this.theme() === 'dark')
    {
      return src;
    }
    return src.replace('-light.svg', '-dark.svg');
  }

  setCustomAccent(hex: string): void {
    const normalized = hex.trim().toLowerCase();
    if (!HEX_COLOR_REGEX.test(normalized))
    {
      return;
    }
    this._customAccent.set(normalized);
    localStorage.setItem(CUSTOM_ACCENT_KEY, normalized);
    if (this._accent() !== 'custom')
    {
      this.setAccent('custom');
    }
  }

  private restoreFromStorage(): void {
    const savedTheme = localStorage.getItem(THEME_KEY);
    if (savedTheme === 'light' || savedTheme === 'dark' || savedTheme === 'system') {
      this._preference.set(savedTheme);
    }

    const saved = localStorage.getItem(PERFORMANCE_MODE_KEY);
    if (saved === 'true') {
      this._performanceMode.set(true);
    }

    const savedFullWidth = localStorage.getItem(FULL_WIDTH_KEY);
    if (savedFullWidth === 'true') {
      this._fullWidth.set(true);
    }

    const savedAccent = localStorage.getItem(ACCENT_KEY);
    const migratedAccent = savedAccent === 'purple' ? 'default' : savedAccent;
    if (migratedAccent && this.isAccent(migratedAccent)) {
      this._accent.set(migratedAccent);
    }

    const savedCustom = localStorage.getItem(CUSTOM_ACCENT_KEY);
    if (savedCustom && HEX_COLOR_REGEX.test(savedCustom))
    {
      this._customAccent.set(savedCustom);
    }

    const savedLook = localStorage.getItem(LOOK_KEY);
    if (savedLook && this.isLook(savedLook)) {
      this._look.set(savedLook);
    }
  }

  private detectSystemPreferences(): void {
    const prefersReducedMotion = window.matchMedia('(prefers-reduced-motion: reduce)');
    if (prefersReducedMotion.matches && localStorage.getItem(PERFORMANCE_MODE_KEY) === null) {
      this._performanceMode.set(true);
    }
  }

  private watchSystemTheme(): void {
    const prefersDark = window.matchMedia('(prefers-color-scheme: dark)');
    this._systemDark.set(prefersDark.matches);
    const onChange = (event: MediaQueryListEvent): void => {
      this._systemDark.set(event.matches);
    };
    prefersDark.addEventListener('change', onChange);
    this.destroyRef.onDestroy(() => prefersDark.removeEventListener('change', onChange));
  }

  private bindToDom(): void {
    effect(() => {
      this.root.dataset[RootDataKey.Theme] = this.theme();
    });

    effect(() => {
      this.root.dataset[RootDataKey.PerformanceMode] = String(this._performanceMode());
    });

    effect(() => {
      this.root.dataset[RootDataKey.FullWidth] = String(this._fullWidth());
    });

    effect(() => {
      this.root.dataset[RootDataKey.Look] = this._look();
    });

    effect(() => {
      const accent = this._accent();
      this.root.dataset[RootDataKey.Accent] = accent;

      if (accent === 'custom')
      {
        this.applyCustomAccent(this._customAccent());
      }
      else
      {
        this.clearInlineAccent();
      }
    });
  }

  private isAccent(value: string): value is Accent {
    return value === 'custom' || (ACCENT_PRESETS as readonly string[]).includes(value);
  }

  private isLook(value: string): value is Look {
    return (LOOKS as readonly string[]).includes(value);
  }

  private applyCustomAccent(hex: string): void {
    const rgb = hexToRgb(hex);
    if (!rgb)
    {
      return;
    }

    const hsl = rgbToHsl(rgb.r, rgb.g, rgb.b);
    // Keep some chroma even when the user picks a near-gray, otherwise the whole
    // brand scale collapses to shades of gray and active states become invisible.
    const s = Math.max(hsl.s, 15);

    for (const shade of BRAND_SHADES)
    {
      const l = anchorLightness(shade, hsl.l);
      const { r, g, b } = hslToRgb(hsl.h, s, l);
      this.root.style.setProperty(`--brand-${shade}`, rgbToHex(r, g, b));
    }

    this.root.style.setProperty('--accent-rgb', `${rgb.r}, ${rgb.g}, ${rgb.b}`);

    this.clearInlinePrimaryText();
    const solid = hslToRgb(hsl.h, s, anchorLightness(700, hsl.l));
    if (relativeLuminance(Math.round(solid.r), Math.round(solid.g), Math.round(solid.b)) > WHITE_TEXT_MAX_LUMINANCE)
    {
      this.root.style.setProperty('--color-primary-text', '#000000');
      this.root.style.setProperty('--color-primary-solid-hover', 'var(--brand-600)');
      this.root.style.setProperty('--color-primary-solid-active', 'var(--brand-600)');
    }
  }

  private clearInlineAccent(): void {
    for (const shade of BRAND_SHADES)
    {
      this.root.style.removeProperty(`--brand-${shade}`);
    }
    this.root.style.removeProperty('--accent-rgb');
    this.clearInlinePrimaryText();
  }

  private clearInlinePrimaryText(): void {
    this.root.style.removeProperty('--color-primary-text');
    this.root.style.removeProperty('--color-primary-solid-hover');
    this.root.style.removeProperty('--color-primary-solid-active');
  }
}

function anchorLightness(shade: (typeof BRAND_SHADES)[number], anchor: number): number {
  const lightest = LIGHTNESS_STOPS[50];
  const darkest = LIGHTNESS_STOPS[950];
  const middle = LIGHTNESS_STOPS[500];
  const clamped = Math.min(Math.max(anchor, darkest + 2), lightest - 2);
  const stop = LIGHTNESS_STOPS[shade];

  if (stop === middle) {
    return clamped;
  }
  if (stop > middle) {
    return clamped + ((stop - middle) / (lightest - middle)) * (lightest - clamped);
  }
  return clamped - ((middle - stop) / (middle - darkest)) * (clamped - darkest);
}

function relativeLuminance(r: number, g: number, b: number): number {
  const channel = (value: number): number => {
    const normalized = value / 255;
    return normalized <= 0.04045 ? normalized / 12.92 : ((normalized + 0.055) / 1.055) ** 2.4;
  };
  return 0.2126 * channel(r) + 0.7152 * channel(g) + 0.0722 * channel(b);
}

function hexToRgb(hex: string): { r: number; g: number; b: number } | null {
  const match = /^#([0-9a-f]{6})$/i.exec(hex.trim());
  if (!match) return null;
  const n = parseInt(match[1], 16);
  return { r: (n >> 16) & 0xff, g: (n >> 8) & 0xff, b: n & 0xff };
}

function rgbToHex(r: number, g: number, b: number): string {
  const clamp = (v: number) => Math.max(0, Math.min(255, Math.round(v)));
  const hex = (v: number) => clamp(v).toString(16).padStart(2, '0');
  return `#${hex(r)}${hex(g)}${hex(b)}`;
}

function rgbToHsl(r: number, g: number, b: number): { h: number; s: number; l: number } {
  const rn = r / 255, gn = g / 255, bn = b / 255;
  const max = Math.max(rn, gn, bn);
  const min = Math.min(rn, gn, bn);
  const l = (max + min) / 2;
  let h = 0, s = 0;
  if (max !== min) {
    const d = max - min;
    s = l > 0.5 ? d / (2 - max - min) : d / (max + min);
    switch (max) {
      case rn: h = (gn - bn) / d + (gn < bn ? 6 : 0); break;
      case gn: h = (bn - rn) / d + 2; break;
      case bn: h = (rn - gn) / d + 4; break;
    }
    h *= 60;
  }
  return { h, s: s * 100, l: l * 100 };
}

function hslToRgb(h: number, s: number, l: number): { r: number; g: number; b: number } {
  const sn = s / 100, ln = l / 100;
  const c = (1 - Math.abs(2 * ln - 1)) * sn;
  const hp = h / 60;
  const x = c * (1 - Math.abs((hp % 2) - 1));
  let r1: number, g1: number, b1: number;
  if (hp >= 0 && hp < 1) [r1, g1, b1] = [c, x, 0];
  else if (hp < 2) [r1, g1, b1] = [x, c, 0];
  else if (hp < 3) [r1, g1, b1] = [0, c, x];
  else if (hp < 4) [r1, g1, b1] = [0, x, c];
  else if (hp < 5) [r1, g1, b1] = [x, 0, c];
  else [r1, g1, b1] = [c, 0, x];
  const m = ln - c / 2;
  return { r: (r1 + m) * 255, g: (g1 + m) * 255, b: (b1 + m) * 255 };
}
