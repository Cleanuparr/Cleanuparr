import { ChangeDetectionStrategy, Component, inject } from '@angular/core';
import { PageHeaderComponent } from '@layout/page-header/page-header.component';
import { CardComponent } from '@ui';
import { NewBadgeComponent } from '@ui/new-badge/new-badge.component';
import {
  ACCENT_PRESETS,
  ACCENT_PRESET_HEX,
  Accent,
  LOOKS,
  Look,
  ThemePreference,
  ThemeService,
} from '@core/services/theme.service';

interface AccentSwatch {
  readonly value: Accent;
  readonly label: string;
  readonly color: string;
}

interface LookOption {
  readonly value: Look;
  readonly label: string;
}

interface LookPreviewPalette {
  readonly ground: string;
  readonly surface: string;
}

const LOOK_LABELS: Record<Look, string> = {
  'clear-glass': 'Clear glass',
  'accent-light': 'Accent light',
  'accent-edges': 'Accent edges',
  'cool-slate': 'Cool slate',
};

const LOOK_PREVIEW: Record<Look, { dark: LookPreviewPalette; light: LookPreviewPalette }> = {
  'clear-glass': {
    dark: { ground: '#141415', surface: '#3b3b40' },
    light: { ground: '#eeeef0', surface: '#ffffff' },
  },
  'accent-light': {
    dark: { ground: '#121213', surface: '#2e2e32' },
    light: { ground: '#f3f3f5', surface: '#ffffff' },
  },
  'accent-edges': {
    dark: { ground: '#131314', surface: '#303035' },
    light: { ground: '#f1f1f3', surface: '#ffffff' },
  },
  'cool-slate': {
    dark: { ground: '#101318', surface: '#323944' },
    light: { ground: '#e9edf2', surface: '#ffffff' },
  },
};

@Component({
  selector: 'app-appearance-settings',
  standalone: true,
  imports: [PageHeaderComponent, CardComponent, NewBadgeComponent],
  templateUrl: './appearance-settings.component.html',
  styleUrl: './appearance-settings.component.scss',
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class AppearanceSettingsComponent {
  private readonly themeService = inject(ThemeService);

  readonly preference = this.themeService.preference;
  readonly theme = this.themeService.theme;
  readonly accent = this.themeService.accent;
  readonly customAccent = this.themeService.customAccent;
  readonly look = this.themeService.look;

  readonly presetSwatches: AccentSwatch[] = ACCENT_PRESETS.map((value) => ({
    value,
    label: value.charAt(0).toUpperCase() + value.slice(1),
    color: ACCENT_PRESET_HEX[value],
  }));

  readonly lookOptions: LookOption[] = LOOKS.map((value) => ({
    value,
    label: LOOK_LABELS[value],
  }));

  selectTheme(theme: ThemePreference): void {
    this.themeService.setTheme(theme);
  }

  selectLook(look: Look): void {
    this.themeService.setLook(look);
  }

  lookPreview(look: Look): string {
    const palette = LOOK_PREVIEW[look][this.theme()];
    if (look === 'clear-glass') {
      return `linear-gradient(135deg, ${palette.ground} 0 55%, ${palette.surface} 55% 100%)`;
    }
    if (look === 'accent-edges') {
      return `linear-gradient(135deg, ${palette.ground} 0 50%, var(--brand-500) 50% 58%, ${palette.surface} 58% 100%)`;
    }
    const accentMix = look === 'cool-slate' ? 30 : 50;
    return `linear-gradient(135deg, ${palette.ground} 0 55%, color-mix(in srgb, var(--brand-500) ${accentMix}%, ${palette.surface}) 55% 100%)`;
  }

  selectAccent(accent: Accent): void {
    this.themeService.setAccent(accent);
  }

  onCustomColorChange(event: Event): void {
    const { value } = event.target as HTMLInputElement;
    this.themeService.setCustomAccent(value);
  }
}
