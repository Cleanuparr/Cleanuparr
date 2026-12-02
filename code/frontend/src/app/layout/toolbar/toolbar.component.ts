import { Component, ChangeDetectionStrategy, computed, input, output, inject } from '@angular/core';
import { RouterLink } from '@angular/router';
import { NgIcon } from '@ng-icons/core';
import { ThemeService } from '@core/services/theme.service';
import { SystemStatusService } from '@core/services/system-status.service';
import { TooltipComponent } from '@ui';

@Component({
  selector: 'app-toolbar',
  standalone: true,
  imports: [RouterLink, NgIcon, TooltipComponent],
  templateUrl: './toolbar.component.html',
  styleUrl: './toolbar.component.scss',
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class ToolbarComponent {
  sidebarCollapsed = input(false);
  toggleSidebar = output<void>();

  private themeService = inject(ThemeService);

  dryRun = inject(SystemStatusService).dryRun;
  theme = this.themeService.theme;
  preference = this.themeService.preference;

  themeIcon = computed(() => {
    switch (this.preference()) {
      case 'dark':
        return 'tablerMoon';
      case 'light':
        return 'tablerSun';
      default:
        return 'tablerDeviceDesktop';
    }
  });

  themeTooltip = computed(() => {
    const preference = this.preference();
    if (preference === 'dark')
    {
      return 'Theme: Dark. Click for light.';
    }
    if (preference === 'light')
    {
      return 'Theme: Light. Click to follow system.';
    }
    return `Theme: System (${this.theme()}). Click for dark.`;
  });

  onToggleTheme(): void {
    this.themeService.cycleTheme();
  }

  onToggleSidebar(): void {
    this.toggleSidebar.emit();
  }
}
