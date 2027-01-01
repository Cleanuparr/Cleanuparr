import { ChangeDetectionStrategy, Component, inject } from '@angular/core';
import { PageHeaderComponent } from '@layout/page-header/page-header.component';
import { CardComponent } from '@ui';
import { NewBadgeComponent } from '@ui/new-badge/new-badge.component';
import {
  ACCENT_PRESETS,
  ACCENT_PRESET_HEX,
  Accent,
  Look,
  ThemePreference,
  ThemeService,
} from '@core/services/theme.service';
import { LOOK_METADATA, lookMetadata } from '@core/theme/looks';

interface AccentSwatch {
  readonly value: Accent;
  readonly label: string;
  readonly color: string;
}

interface LookOption {
  readonly value: Look;
  readonly label: string;
}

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

  readonly lookOptions: LookOption[] = LOOK_METADATA.map(({ id, label }) => ({
    value: id,
    label,
  }));

  selectTheme(theme: ThemePreference): void {
    this.themeService.setTheme(theme);
  }

  selectLook(look: Look): void {
    this.themeService.setLook(look);
  }

  lookPreview(look: Look): string {
    const palette = lookMetadata(look).preview[this.theme()];
    if (look === 'clear-glass') {
      return `linear-gradient(135deg, ${palette.ground} 0 55%, ${palette.surface} 55% 100%)`;
    }
    if (look === 'accent-edges') {
      return `linear-gradient(135deg, ${palette.ground} 0 50%, var(--brand-500) 50% 58%, ${palette.surface} 58% 100%)`;
    }
    if (look === 'accent-light' || look === 'cool-slate') {
      const accentMix = look === 'cool-slate' ? 30 : 50;
      return `linear-gradient(135deg, ${palette.ground} 0 55%, color-mix(in srgb, var(--brand-500) ${accentMix}%, ${palette.surface}) 55% 100%)`;
    }
    return `linear-gradient(135deg, ${palette.ground} 0 44%, ${palette.edge} 44% 48%, ${palette.surface} 48% 78%, ${palette.accent} 78% 100%)`;
  }

  selectAccent(accent: Accent): void {
    this.themeService.setAccent(accent);
  }

  onCustomColorChange(event: Event): void {
    const { value } = event.target as HTMLInputElement;
    this.themeService.setCustomAccent(value);
  }
}
