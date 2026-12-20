import { WritableSignal, signal } from '@angular/core';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { By } from '@angular/platform-browser';
import { NgIcon } from '@ng-icons/core';
import { provideRouter } from '@angular/router';
import { SystemStatusService } from '@core/services/system-status.service';
import { ThemeService, ThemePreference, Theme } from '@core/services/theme.service';
import { ToolbarComponent } from './toolbar.component';

interface Harness {
  fixture: ComponentFixture<ToolbarComponent>;
  preference: WritableSignal<ThemePreference>;
  theme: WritableSignal<Theme>;
  cycleTheme: () => void;
  dryRun: WritableSignal<boolean | null>;
}

describe('ToolbarComponent', () => {
  function setup(): Harness {
    const preference = signal<ThemePreference>('dark');
    const theme = signal<Theme>('dark');
    const cycleTheme = vi.fn();
    const dryRun = signal<boolean | null>(false);

    TestBed.configureTestingModule({
      providers: [
        provideRouter([]),
        { provide: SystemStatusService, useValue: { dryRun } },
        {
          provide: ThemeService,
          useValue: {
            preference,
            theme,
            performanceMode: signal(false),
            fullWidth: signal(false),
            cycleTheme,
            togglePerformanceMode: vi.fn(),
            toggleFullWidth: vi.fn(),
          },
        },
      ],
    });

    const fixture = TestBed.createComponent(ToolbarComponent);
    fixture.detectChanges();
    return { fixture, preference, theme, cycleTheme, dryRun };
  }

  function themeButton(fixture: ComponentFixture<ToolbarComponent>): HTMLButtonElement {
    return fixture.nativeElement.querySelector('.toolbar__icon-btn') as HTMLButtonElement;
  }

  function themeIconName(fixture: ComponentFixture<ToolbarComponent>): unknown {
    const icon = fixture.debugElement
      .query(By.css('.toolbar__icon-btn'))
      .query(By.directive(NgIcon));
    return icon.componentInstance.name();
  }

  it('shows the moon icon and dark tooltip for the dark preference', () => {
    const { fixture } = setup();

    expect(themeIconName(fixture)).toBe('tablerMoon');
    expect(themeButton(fixture).getAttribute('aria-label')).toBe('Theme: Dark. Click for light.');
  });

  it('shows the sun icon and light tooltip for the light preference', () => {
    const { fixture, preference, theme } = setup();

    preference.set('light');
    theme.set('light');
    fixture.detectChanges();

    expect(themeIconName(fixture)).toBe('tablerSun');
    expect(themeButton(fixture).getAttribute('aria-label')).toBe('Theme: Light. Click to follow system.');
  });

  it('shows the desktop icon and resolved theme for the system preference', () => {
    const { fixture, preference, theme } = setup();

    preference.set('system');
    theme.set('dark');
    fixture.detectChanges();

    expect(themeIconName(fixture)).toBe('tablerDeviceDesktop');
    expect(themeButton(fixture).getAttribute('aria-label')).toBe('Theme: System (dark). Click for dark.');

    theme.set('light');
    fixture.detectChanges();

    expect(themeButton(fixture).getAttribute('aria-label')).toBe('Theme: System (light). Click for dark.');
  });

  it('cycles the theme preference on click', () => {
    const { fixture, cycleTheme } = setup();

    themeButton(fixture).click();
    fixture.detectChanges();

    expect(cycleTheme).toHaveBeenCalledTimes(1);
  });

  it('shows a dry run chip linking to General settings only while dry run is on', () => {
    const { fixture, dryRun } = setup();
    const chip = (): HTMLAnchorElement | null => fixture.nativeElement.querySelector('.toolbar__dry-run');

    expect(chip()).toBeNull();

    dryRun.set(true);
    fixture.detectChanges();

    expect(chip()!.textContent).toContain('Dry run');
    expect(chip()!.getAttribute('href')).toBe('/settings/general');
  });

  it('hides the dry run chip while the mode is unknown', () => {
    const { fixture, dryRun } = setup();
    dryRun.set(null);
    fixture.detectChanges();

    expect(fixture.nativeElement.querySelector('.toolbar__dry-run')).toBeNull();
  });
});
