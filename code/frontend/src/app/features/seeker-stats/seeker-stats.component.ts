import { Component, ChangeDetectionStrategy, inject, signal } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { ActivatedRoute, Router } from '@angular/router';
import { PageHeaderComponent } from '@layout/page-header/page-header.component';
import { TabsComponent } from '@ui';
import type { Tab } from '@ui';
import { SearchesTabComponent } from './searches-tab/searches-tab.component';
import { QualityTabComponent } from './quality-tab/quality-tab.component';
import { UpgradesTabComponent } from './upgrades-tab/upgrades-tab.component';

@Component({
  selector: 'app-seeker-stats',
  standalone: true,
  imports: [
    PageHeaderComponent,
    TabsComponent,
    SearchesTabComponent,
    QualityTabComponent,
    UpgradesTabComponent,
  ],
  templateUrl: './seeker-stats.component.html',
  styleUrl: './seeker-stats.component.scss',
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class SeekerStatsComponent {
  private readonly route = inject(ActivatedRoute);
  private readonly router = inject(Router);

  readonly activeTab = signal<string>('searches');

  readonly tabs: Tab[] = [
    { id: 'searches', label: 'Searches' },
    { id: 'quality', label: 'Quality Scores' },
    { id: 'upgrades', label: 'Upgrades' },
  ];

  constructor() {
    this.route.queryParamMap.pipe(takeUntilDestroyed()).subscribe((params) => {
      const tab = this.tabs.find((t) => t.id === params.get('tab'));
      this.activeTab.set(tab ? tab.id : 'searches');
    });
  }

  onTabChange(tabId: string): void {
    this.activeTab.set(tabId);
    this.router.navigate([], {
      relativeTo: this.route,
      queryParams: { tab: tabId },
      queryParamsHandling: 'merge',
    });
  }
}
