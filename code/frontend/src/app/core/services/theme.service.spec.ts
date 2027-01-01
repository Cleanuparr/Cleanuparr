import { TestBed } from '@angular/core/testing';
import { ACCENT_PRESET_HEX, RootDataKey, ThemeService } from './theme.service';

const BRAND_SHADES = [50, 100, 200, 300, 400, 500, 600, 700, 800, 900, 950] as const;
const NEW_LOOKS = [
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

describe('ThemeService', () => {
  const root = document.documentElement;
  let darkMatches = false;
  let darkListeners: ((event: MediaQueryListEvent) => void)[];

  function setup(initialSystemDark = false): ThemeService {
    darkMatches = initialSystemDark;
    const service = TestBed.inject(ThemeService);
    TestBed.tick();
    return service;
  }

  function fireSystemThemeChange(matches: boolean): void {
    darkMatches = matches;
    for (const listener of darkListeners) {
      listener({ matches } as MediaQueryListEvent);
    }
    TestBed.tick();
  }

  function brandStop(shade: number): string {
    return root.style.getPropertyValue(`--brand-${shade}`).trim();
  }

  function channels(hex: string): [number, number, number] {
    const value = parseInt(hex.slice(1), 16);
    return [(value >> 16) & 0xff, (value >> 8) & 0xff, value & 0xff];
  }

  function luminance(hex: string): number {
    const [r, g, b] = channels(hex).map((value) => {
      const normalized = value / 255;
      return normalized <= 0.04045 ? normalized / 12.92 : ((normalized + 0.055) / 1.055) ** 2.4;
    });
    return 0.2126 * r + 0.7152 * g + 0.0722 * b;
  }

  beforeEach(() => {
    localStorage.clear();
    darkMatches = false;
    darkListeners = [];
    vi.stubGlobal('matchMedia', (query: string) => ({
      get matches(): boolean {
        return query === '(prefers-color-scheme: dark)' ? darkMatches : false;
      },
      addEventListener: (type: string, listener: (event: MediaQueryListEvent) => void) => {
        if (type === 'change' && query === '(prefers-color-scheme: dark)')
        {
          darkListeners.push(listener);
        }
      },
      removeEventListener: (type: string, listener: (event: MediaQueryListEvent) => void) => {
        darkListeners = darkListeners.filter((registered) => registered !== listener);
      },
    }));
  });

  afterEach(() => {
    localStorage.clear();
    vi.unstubAllGlobals();
    for (const key of Object.values(RootDataKey)) {
      delete root.dataset[key];
    }
    for (const shade of BRAND_SHADES) {
      root.style.removeProperty(`--brand-${shade}`);
    }
    for (const name of ['--accent-rgb', '--color-primary-text', '--color-primary-solid-hover', '--color-primary-solid-active']) {
      root.style.removeProperty(name);
    }
  });

  it('removes its system theme listener when the injector is destroyed', () => {
    setup();
    expect(darkListeners.length).toBe(1);

    TestBed.resetTestingModule();

    expect(darkListeners.length).toBe(0);
  });

  it('round-trips the picked hex back through the mid brand stop and publishes its rgb triple', () => {
    const service = setup();

    service.setCustomAccent('#3B82F6');
    TestBed.tick();

    expect(service.customAccent()).toBe('#3b82f6');
    expect(brandStop(500)).toBe('#3b82f6');
    expect(root.style.getPropertyValue('--accent-rgb').trim()).toBe('59, 130, 246');
  });

  it('generates every brand stop, darkening from 50 down to 950', () => {
    const service = setup();

    service.setCustomAccent('#3b82f6');
    TestBed.tick();

    const stops = BRAND_SHADES.map((shade) => brandStop(shade));
    expect(stops.every((stop) => /^#[0-9a-f]{6}$/.test(stop))).toBe(true);

    const luminances = stops.map((stop) => luminance(stop));
    for (let index = 1; index < luminances.length; index++) {
      expect(luminances[index]).toBeLessThan(luminances[index - 1]);
    }
  });

  it('keeps the ramp strictly ordered for accents lighter and darker than the mid stop', () => {
    const service = setup();

    for (const hex of ['#8f45e6', '#10b981']) {
      service.setCustomAccent(hex);
      TestBed.tick();

      const luminances = BRAND_SHADES.map((shade) => luminance(brandStop(shade)));
      for (let index = 1; index < luminances.length; index++) {
        expect(luminances[index]).toBeLessThan(luminances[index - 1]);
      }
    }
  });

  it('never inverts the ramp even for a near-white or near-black accent', () => {
    const service = setup();

    for (const hex of ['#f8fafc', '#111827']) {
      service.setCustomAccent(hex);
      TestBed.tick();

      const luminances = BRAND_SHADES.map((shade) => luminance(brandStop(shade)));
      for (let index = 1; index < luminances.length; index++) {
        expect(luminances[index]).toBeLessThanOrEqual(luminances[index - 1]);
      }
    }
  });

  it('anchors the mid stop on the picked hex for a light and a dark accent', () => {
    const service = setup();

    for (const hex of ['#8f45e6', '#10b981']) {
      service.setCustomAccent(hex);
      TestBed.tick();

      expect(brandStop(500)).toBe(hex);
    }
  });

  it('keeps text on the primary color readable for bright and dark custom accents', () => {
    const service = setup();

    for (const [hex, text] of [['#fde68a', '#000000'], ['#8f45e6', ''], ['#ffffff', '#000000'], ['#111827', ''], ['#ff7171', '#000000']]) {
      service.setCustomAccent(hex);
      TestBed.tick();

      expect(root.style.getPropertyValue('--color-primary-text'), hex).toBe(text);
      const light = luminance(text || '#ffffff');
      const fill = luminance(brandStop(700));
      const ratio = (Math.max(light, fill) + 0.05) / (Math.min(light, fill) + 0.05);
      expect(ratio, hex).toBeGreaterThanOrEqual(4.5);
    }

    for (let channel = 0; channel < 256; channel += 3) {
      const part = channel.toString(16).padStart(2, '0');
      const hex = `#${part}${part}${part}`;
      service.setCustomAccent(hex);
      TestBed.tick();

      const text = luminance(root.style.getPropertyValue('--color-primary-text') || '#ffffff');
      const fill = luminance(brandStop(700));
      const ratio = (Math.max(text, fill) + 0.05) / (Math.min(text, fill) + 0.05);
      expect(ratio, hex).toBeGreaterThanOrEqual(4.5);
    }

    service.setCustomAccent('#fde68a');
    TestBed.tick();
    service.setAccent('blue');
    TestBed.tick();

    expect(root.style.getPropertyValue('--color-primary-text')).toBe('');
    expect(root.style.getPropertyValue('--color-primary-solid-hover')).toBe('');
  });

  it('keeps chroma in the ramp when the picked color is a near-gray', () => {
    const service = setup();

    service.setCustomAccent('#808080');
    TestBed.tick();

    for (const shade of [300, 500, 700]) {
      const [r, g, b] = channels(brandStop(shade));
      expect(r === g && g === b).toBe(false);
    }
  });

  it('ignores hex values that are not six digits, unprefixed or non-hexadecimal', () => {
    const service = setup();

    for (const invalid of ['#fff', '3b82f6', '#gggggg', '#3b82f67', '']) {
      service.setCustomAccent(invalid);
    }
    TestBed.tick();

    expect(service.customAccent()).toBe('#8f45e6');
    expect(service.accent()).toBe('default');
    expect(root.dataset[RootDataKey.Accent]).toBe('default');
    expect(brandStop(500)).toBe('');
    expect(localStorage.getItem('cleanuparr-custom-accent')).toBeNull();
  });

  it('switches to the custom accent and clears the inline ramp when a preset is picked again', () => {
    const service = setup();

    service.setCustomAccent('#f43f5e');
    TestBed.tick();

    expect(service.accent()).toBe('custom');
    expect(root.dataset[RootDataKey.Accent]).toBe('custom');
    expect(brandStop(500)).toBe('#f43f5e');

    service.setAccent('teal');
    TestBed.tick();

    expect(root.dataset[RootDataKey.Accent]).toBe('teal');
    expect(brandStop(500)).toBe('');
    expect(root.style.getPropertyValue('--accent-rgb')).toBe('');
    expect(service.customAccent()).toBe('#f43f5e');
  });

  it('restores the stored theme and migrates the legacy purple accent to default', () => {
    localStorage.setItem('cleanuparr-theme', 'light');
    localStorage.setItem('cleanuparr-accent', 'purple');

    const service = setup();

    expect(service.theme()).toBe('light');
    expect(root.dataset[RootDataKey.Theme]).toBe('light');
    expect(service.accent()).toBe('default');
  });

  it('resolves to dark from the system preference when nothing is stored', () => {
    const service = setup(true);

    expect(service.preference()).toBe('system');
    expect(service.theme()).toBe('dark');
    expect(root.dataset[RootDataKey.Theme]).toBe('dark');
  });

  it('resolves to light from the system preference when nothing is stored', () => {
    const service = setup(false);

    expect(service.preference()).toBe('system');
    expect(service.theme()).toBe('light');
    expect(root.dataset[RootDataKey.Theme]).toBe('light');
  });

  it('restores a stored system preference', () => {
    localStorage.setItem('cleanuparr-theme', 'system');

    const service = setup(true);

    expect(service.preference()).toBe('system');
    expect(service.theme()).toBe('dark');
  });

  it('restores a legacy stored dark or light theme as an explicit preference', () => {
    localStorage.setItem('cleanuparr-theme', 'dark');

    const service = setup(true);

    expect(service.preference()).toBe('dark');
    expect(service.theme()).toBe('dark');
  });

  it('follows a system theme change while the preference is system', () => {
    const service = setup(false);

    expect(service.theme()).toBe('light');

    fireSystemThemeChange(true);

    expect(service.theme()).toBe('dark');
    expect(root.dataset[RootDataKey.Theme]).toBe('dark');
  });

  it('ignores a system theme change while the preference is explicit', () => {
    const service = setup(false);

    service.setTheme('light');
    TestBed.tick();

    fireSystemThemeChange(true);

    expect(service.theme()).toBe('light');
    expect(root.dataset[RootDataKey.Theme]).toBe('light');
  });

  it('cycles dark to light to system to dark, persisting each step', () => {
    const service = setup(false);

    service.setTheme('dark');
    TestBed.tick();

    service.cycleTheme();
    TestBed.tick();
    expect(service.preference()).toBe('light');
    expect(localStorage.getItem('cleanuparr-theme')).toBe('light');

    service.cycleTheme();
    TestBed.tick();
    expect(service.preference()).toBe('system');
    expect(localStorage.getItem('cleanuparr-theme')).toBe('system');

    service.cycleTheme();
    TestBed.tick();
    expect(service.preference()).toBe('dark');
    expect(localStorage.getItem('cleanuparr-theme')).toBe('dark');
  });

  it('defaults to the accent-light look and sets data-look', () => {
    const service = setup();

    expect(service.look()).toBe('accent-light');
    expect(root.dataset[RootDataKey.Look]).toBe('accent-light');
  });

  it('restores a stored look', () => {
    localStorage.setItem('cleanuparr-look', 'cool-slate');

    const service = setup();

    expect(service.look()).toBe('cool-slate');
    expect(root.dataset[RootDataKey.Look]).toBe('cool-slate');
  });

  it('falls back to the default look when the stored value is unknown', () => {
    localStorage.setItem('cleanuparr-look', 'neon');

    const service = setup();

    expect(service.look()).toBe('accent-light');
    expect(root.dataset[RootDataKey.Look]).toBe('accent-light');
  });

  it('stores the picked look and sets data-look', () => {
    const service = setup();

    service.setLook('clear-glass');
    TestBed.tick();

    expect(service.look()).toBe('clear-glass');
    expect(localStorage.getItem('cleanuparr-look')).toBe('clear-glass');
    expect(root.dataset[RootDataKey.Look]).toBe('clear-glass');
  });

  it.each(NEW_LOOKS)('restores the %s look from storage and sets data-look', (look) => {
    localStorage.setItem('cleanuparr-look', look);

    const service = setup();

    expect(service.look()).toBe(look);
    expect(root.dataset[RootDataKey.Look]).toBe(look);
  });

  it.each(NEW_LOOKS)('stores the %s look and sets data-look', (look) => {
    const service = setup();

    service.setLook(look);
    TestBed.tick();

    expect(service.look()).toBe(look);
    expect(localStorage.getItem('cleanuparr-look')).toBe(look);
    expect(root.dataset[RootDataKey.Look]).toBe(look);
  });

  it('uses the new default purple for the preset swatch and custom accent fallback', () => {
    const service = setup();

    expect(ACCENT_PRESET_HEX.default).toBe('#8f45e6');
    expect(service.customAccent()).toBe('#8f45e6');
  });

  it('falls back to the default accent when the stored accent or custom hex is unusable', () => {
    localStorage.setItem('cleanuparr-accent', 'chartreuse');
    localStorage.setItem('cleanuparr-custom-accent', 'not-a-color');

    const service = setup();

    expect(service.accent()).toBe('default');
    expect(service.customAccent()).toBe('#8f45e6');
    expect(brandStop(500)).toBe('');
  });
});
