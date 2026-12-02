import { ChangeDetectionStrategy, Component, inject } from '@angular/core';
import { PageHeaderComponent } from '@layout/page-header/page-header.component';
import { CardComponent, ToggleComponent } from '@ui';
import { NewBadgeComponent } from '@ui/new-badge/new-badge.component';
import {
  ACCENT_PRESETS,
  ACCENT_PRESET_HEX,
  Accent,
  ThemePreference,
  ThemeService,
} from '@core/services/theme.service';

interface AccentSwatch {
  readonly value: Accent;
  readonly label: string;
  readonly color: string;
}

@Component({
  selector: 'app-appearance-settings',
  standalone: true,
  imports: [PageHeaderComponent, CardComponent, NewBadgeComponent, ToggleComponent],
  templateUrl: './appearance-settings.component.html',
  styleUrl: './appearance-settings.component.scss',
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class AppearanceSettingsComponent {
  private readonly themeService = inject(ThemeService);

  readonly preference = this.themeService.preference;
  readonly accent = this.themeService.accent;
  readonly customAccent = this.themeService.customAccent;
  readonly fullWidth = this.themeService.fullWidth;
  readonly performanceMode = this.themeService.performanceMode;

  readonly presetSwatches: AccentSwatch[] = ACCENT_PRESETS.map((value) => ({
    value,
    label: value.charAt(0).toUpperCase() + value.slice(1),
    color: ACCENT_PRESET_HEX[value],
  }));

  selectTheme(theme: ThemePreference): void {
    this.themeService.setTheme(theme);
  }

  selectAccent(accent: Accent): void {
    this.themeService.setAccent(accent);
  }

  toggleFullWidth(): void {
    this.themeService.toggleFullWidth();
  }

  togglePerformanceMode(): void {
    this.themeService.togglePerformanceMode();
  }

  onCustomColorChange(event: Event): void {
    const { value } = event.target as HTMLInputElement;
    this.themeService.setCustomAccent(value);
  }
}
