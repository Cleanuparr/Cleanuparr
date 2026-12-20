import { Component, ChangeDetectionStrategy, inject, signal, computed } from '@angular/core';
import { rxResource } from '@angular/core/rxjs-interop';
import {
  VisXYContainerModule,
  VisLineModule,
  VisAreaModule,
  VisAxisModule,
  VisCrosshairModule,
  VisTooltipModule,
  VisBulletLegendModule,
} from '@unovis/angular';
import { Spacing, BulletLegendItemInterface, CurveType } from '@unovis/ts';
import { CardComponent } from '@ui';
import { EventsApi } from '@core/api/events.api';
import { EventTypeTimelineBucket, EventTypeTimelineResponse } from '@core/models/event.models';
import { WINDOWS, getChartDuration, formatBucketDate, chartYDomain } from '@shared/utils/chart-window.util';
import { EventType } from '@shared/models/enums';
import { formatEventType } from '@shared/utils/event-display.util';

const TYPE_COLORS: Record<string, string> = {
  [EventType.QueueItemDeleted]: '#ef4444',
  [EventType.FailedImportStrike]: '#f97316',
  [EventType.ForceImported]: '#d946ef',
  [EventType.StalledStrike]: '#f59e0b',
  [EventType.SlowSpeedStrike]: '#eab308',
  [EventType.SlowTimeStrike]: '#84cc16',
  [EventType.DeadTorrentStrike]: '#14b8a6',
  [EventType.DownloadingMetadataStrike]: '#06b6d4',
  [EventType.ErroredStrike]: '#f97316',
  [EventType.CategoryChanged]: '#3b82f6',
  [EventType.SearchTriggered]: '#8b5cf6',
  [EventType.DownloadMarkedForDeletion]: '#ec4899',
  [EventType.DownloadCleaned]: '#22c55e',
  [EventType.DownloadStopped]: '#6366f1',
  [EventType.StrikeReset]: '#10b981',
  [EventType.SeekerCycleCompleted]: '#a855f7',
  [EventType.OrphanedFileMoved]: '#0ea5e9',
  [EventType.OrphanedFilePurged]: '#dc2626',
};

const FALLBACK_COLOR = '#94a3b8';

const EMPTY_TIMELINE: EventTypeTimelineResponse = { types: [], buckets: [] };

@Component({
  selector: 'app-events-stats-card',
  standalone: true,
  imports: [
    CardComponent,
    VisXYContainerModule,
    VisLineModule,
    VisAreaModule,
    VisAxisModule,
    VisCrosshairModule,
    VisTooltipModule,
    VisBulletLegendModule,
  ],
  templateUrl: './events-stats-card.component.html',
  styleUrl: './events-stats-card.component.scss',
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class EventsStatsCardComponent {
  private readonly eventsApi = inject(EventsApi);

  readonly windows = WINDOWS;
  readonly window = signal<number>(24);
  readonly selected = signal<string | null>(null);

  private readonly timelineResource = rxResource({
    params: () => this.window(),
    stream: ({ params }) => this.eventsApi.getEventTypeTimeline(params),
    defaultValue: EMPTY_TIMELINE,
  });

  readonly isLoading = computed(() => this.timelineResource.isLoading());
  readonly hasError = computed(() => !!this.timelineResource.error());

  readonly data = computed(() => this.timelineResource.hasValue() ? this.timelineResource.value().buckets : []);
  readonly allTypes = computed(() => this.timelineResource.hasValue() ? this.timelineResource.value().types : []);
  readonly hasActivity = computed(() => this.allTypes().length > 0);

  private readonly busiestType = computed(() => {
    const totals: Record<string, number> = {};
    for (const bucket of this.data()) {
      for (const [type, count] of Object.entries(bucket.counts)) {
        totals[type] = (totals[type] ?? 0) + count;
      }
    }
    let best: string | null = null;
    let max = -1;
    for (const type of this.allTypes()) {
      const value = totals[type] ?? 0;
      if (value > max) {
        max = value;
        best = type;
      }
    }
    return best;
  });

  readonly current = computed(() => {
    const selected = this.selected();
    if (selected && this.allTypes().includes(selected)) {
      return selected;
    }
    return this.busiestType();
  });

  readonly currentColor = computed(() => {
    const type = this.current();
    return type ? TYPE_COLORS[type] ?? FALLBACK_COLOR : FALLBACK_COLOR;
  });

  readonly legendItems = computed<BulletLegendItemInterface[]>(() =>
    this.allTypes().map((type) => ({
      name: formatEventType(type),
      color: TYPE_COLORS[type] ?? FALLBACK_COLOR,
      inactive: type !== this.current(),
    })),
  );

  readonly y = computed(() => {
    const type = this.current();
    return (d: EventTypeTimelineBucket): number => (type ? d.counts[type] ?? 0 : 0);
  });

  readonly yDomain = computed<[number, number]>(() => {
    const type = this.current();
    return chartYDomain(this.data().map((b) => (type ? b.counts[type] ?? 0 : 0)));
  });
  readonly yBaseline = computed<number>(() => this.yDomain()[0]);

  readonly CurveType = CurveType;
  readonly duration = getChartDuration();
  readonly chartMargin: Spacing = { top: 8, right: 8, bottom: 4, left: 32 };

  readonly x = (_d: EventTypeTimelineBucket, i: number): number => i;

  readonly xTickFormat = (tick: number | Date): string => {
    const index = typeof tick === 'number' ? Math.round(tick) : 0;
    const bucket = this.data()[index];
    return bucket ? formatBucketDate(bucket.date, this.window()) : '';
  };

  readonly yTickFormat = (tick: number | Date): string =>
    typeof tick === 'number' ? Math.round(tick).toString() : '';

  readonly tooltip = (d: EventTypeTimelineBucket): string => {
    const type = this.current();
    const count = type ? d.counts[type] ?? 0 : 0;
    const label = type ? formatEventType(type) : '';
    return (
      `<div style="display:flex;flex-direction:column;gap:2px;font-size:12px">` +
      `<span style="color:var(--text-tertiary)">${formatBucketDate(d.date, this.window())}</span>` +
      `<div style="display:flex;gap:6px;align-items:center">` +
      `<span style="width:8px;height:8px;border-radius:50%;background:${this.currentColor()}"></span>` +
      `<span style="flex:1">${label}</span>` +
      `<b style="font-variant-numeric:tabular-nums">${count}</b></div></div>`
    );
  };

  readonly onLegendClick = (_item: BulletLegendItemInterface, index: number): void => {
    const type = this.allTypes()[index];
    if (type) {
      this.selected.set(type);
    }
  };

  setWindow(hours: number): void {
    this.window.set(hours);
  }

  retry(): void {
    this.timelineResource.reload();
  }
}
