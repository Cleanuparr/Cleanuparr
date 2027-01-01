import { ComponentFixture, TestBed } from '@angular/core/testing';
import { signal } from '@angular/core';
import {
  ACCENT_PRESETS,
  ACCENT_PRESET_HEX,
  Accent,
  LOOKS,
  Look,
  Theme,
  ThemePreference,
  ThemeService,
} from '@core/services/theme.service';
import { LOOK_METADATA } from '@core/theme/looks';
import { FeatureBadgeService } from '@core/feature-badges/feature-badge.service';
import { AppearanceSettingsComponent } from './appearance-settings.component';

function createThemeService() {
  return {
    preference: signal<ThemePreference>('system'),
    theme: signal<Theme>('dark'),
    accent: signal<Accent>('default'),
    customAccent: signal<string>('#8f45e6'),
    look: signal<Look>('accent-light'),
    setTheme: vi.fn(),
    setAccent: vi.fn(),
    setCustomAccent: vi.fn(),
    setLook: vi.fn(),
  };
}

interface Setup {
  fixture: ComponentFixture<AppearanceSettingsComponent>;
  themeService: ReturnType<typeof createThemeService>;
}

function setup(): Setup {
  const themeService = createThemeService();

  TestBed.configureTestingModule({
    providers: [
      { provide: ThemeService, useValue: themeService },
      { provide: FeatureBadgeService, useValue: { isNew: vi.fn(() => false) } },
    ],
  });

  const fixture = TestBed.createComponent(AppearanceSettingsComponent);
  fixture.detectChanges();

  return { fixture, themeService };
}

function themeOptions(fixture: ComponentFixture<AppearanceSettingsComponent>): HTMLButtonElement[] {
  return Array.from(fixture.nativeElement.querySelectorAll('.theme-option:not(.look-option)'));
}

function lookOptions(fixture: ComponentFixture<AppearanceSettingsComponent>): HTMLButtonElement[] {
  return Array.from(fixture.nativeElement.querySelectorAll('.look-option'));
}

describe('AppearanceSettingsComponent', () => {
  it('renders dark, light and system theme options', () => {
    const { fixture } = setup();

    const labels = themeOptions(fixture).map((button) => button.textContent?.trim());

    expect(labels.length).toBe(3);
    expect(labels[0]).toContain('Dark');
    expect(labels[1]).toContain('Light');
    expect(labels[2]).toContain('System');
  });

  it('marks the option matching the current preference as active', () => {
    const { fixture, themeService } = setup();

    const [dark, light, system] = themeOptions(fixture);
    expect(system.classList).toContain('theme-option--active');
    expect(dark.classList).not.toContain('theme-option--active');
    expect(light.classList).not.toContain('theme-option--active');

    themeService.preference.set('dark');
    fixture.detectChanges();

    expect(dark.classList).toContain('theme-option--active');
    expect(system.classList).not.toContain('theme-option--active');
  });

  it('exposes the current preference through aria-pressed', () => {
    const { fixture, themeService } = setup();

    const [dark, light, system] = themeOptions(fixture);
    expect(system.getAttribute('aria-pressed')).toBe('true');
    expect(dark.getAttribute('aria-pressed')).toBe('false');
    expect(light.getAttribute('aria-pressed')).toBe('false');

    themeService.preference.set('light');
    fixture.detectChanges();

    expect(light.getAttribute('aria-pressed')).toBe('true');
    expect(system.getAttribute('aria-pressed')).toBe('false');
  });

  it('calls setTheme with the clicked preference', () => {
    const { fixture, themeService } = setup();

    const [dark, light, system] = themeOptions(fixture);

    system.click();
    fixture.detectChanges();
    expect(themeService.setTheme).toHaveBeenCalledWith('system');

    dark.click();
    fixture.detectChanges();
    expect(themeService.setTheme).toHaveBeenCalledWith('dark');

    light.click();
    fixture.detectChanges();
    expect(themeService.setTheme).toHaveBeenCalledWith('light');
  });

  it('marks the active accent swatch and switches on click', () => {
    const { fixture, themeService } = setup();

    const swatches = Array.from<HTMLButtonElement>(
      fixture.nativeElement.querySelectorAll('.swatch:not(.swatch--custom)'),
    );
    expect(swatches.length).toBe(ACCENT_PRESETS.length);
    expect(swatches[0].classList).toContain('swatch--active');

    const greenIndex = ACCENT_PRESETS.indexOf('green');
    swatches[greenIndex].click();
    fixture.detectChanges();

    expect(themeService.setAccent).toHaveBeenCalledWith('green');
  });

  it('renders every look option with its label', () => {
    const { fixture } = setup();

    const labels = lookOptions(fixture).map((button) => button.textContent?.trim());

    expect(labels.length).toBe(LOOKS.length);
    expect(labels).toEqual(LOOK_METADATA.map((look) => look.label));
  });

  it('calls setLook with every clicked look', () => {
    const { fixture, themeService } = setup();

    const options = lookOptions(fixture);
    LOOKS.forEach((look, index) => {
      options[index].click();
      fixture.detectChanges();
      expect(themeService.setLook).toHaveBeenLastCalledWith(look);
    });
    expect(themeService.setLook).toHaveBeenCalledTimes(LOOKS.length);
  });

  it('exposes the active look through aria-pressed and the active class', () => {
    const { fixture, themeService } = setup();

    const options = lookOptions(fixture);
    const accentLight = options[LOOKS.indexOf('accent-light')];
    const coolSlate = options[LOOKS.indexOf('cool-slate')];
    expect(accentLight.getAttribute('aria-pressed')).toBe('true');
    expect(accentLight.classList).toContain('theme-option--active');
    expect(coolSlate.getAttribute('aria-pressed')).toBe('false');

    themeService.look.set('cool-slate');
    fixture.detectChanges();

    expect(coolSlate.getAttribute('aria-pressed')).toBe('true');
    expect(accentLight.getAttribute('aria-pressed')).toBe('false');
    expect(accentLight.classList).not.toContain('theme-option--active');
  });

  it('calls setLook with the clicked look', () => {
    const { fixture, themeService } = setup();

    const coolSlate = lookOptions(fixture)[LOOKS.indexOf('cool-slate')];
    coolSlate.click();
    fixture.detectChanges();

    expect(themeService.setLook).toHaveBeenCalledWith('cool-slate');
  });

  it('renders look previews for the active theme with the accent color', () => {
    const { fixture, themeService } = setup();

    const previews = Array.from<HTMLElement>(
      fixture.nativeElement.querySelectorAll('.look-option__preview'),
    );
    expect(previews.length).toBe(LOOKS.length);
    expect(new Set(previews.map((preview) => preview.style.background)).size).toBe(LOOKS.length);
    expect(previews.every((preview) => preview.style.background !== '')).toBe(true);

    const component = fixture.componentInstance;
    expect(component.lookPreview('accent-light')).toContain('#121213');
    expect(component.lookPreview('accent-light')).toContain('var(--brand-500)');

    themeService.theme.set('light');
    fixture.detectChanges();

    expect(component.lookPreview('accent-light')).toContain('#f3f3f5');
  });

  it('uses the registered preset hex colors for the swatch dots', () => {
    const { fixture } = setup();

    const dots = Array.from<HTMLElement>(fixture.nativeElement.querySelectorAll('.swatch__dot'));
    const probe = document.createElement('div');

    ACCENT_PRESETS.forEach((preset, index) => {
      probe.style.background = ACCENT_PRESET_HEX[preset];
      expect(dots[index].style.background).toBe(probe.style.background);
    });
  });
});
