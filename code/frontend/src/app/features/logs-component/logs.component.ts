import { Component, ChangeDetectionStrategy, ElementRef, HostListener, inject, computed, signal, viewChild } from '@angular/core';
import { toSignal } from '@angular/core/rxjs-interop';
import { DatePipe } from '@angular/common';
import { FormsModule } from '@angular/forms';
import { ActivatedRoute, Router } from '@angular/router';
import { map } from 'rxjs';
import { NgIcon } from '@ng-icons/core';
import { PageHeaderComponent } from '@layout/page-header/page-header.component';
import { CardComponent, BadgeComponent, ButtonComponent, SelectComponent, InputComponent, EmptyStateComponent, type SelectOption } from '@ui';
import { AppHubService } from '@core/realtime/app-hub.service';
import { ToastService } from '@core/services/toast.service';
import { StickyAwareDirective } from '@core/directives/sticky-aware.directive';
import { RowToggleDirective } from '@core/directives/row-toggle.directive';
import { AnimatedCounterComponent } from '@ui/animated-counter/animated-counter.component';
import { LogEntry } from '@core/models/signalr.models';
import { LogEventLevel } from '@shared/models/enums';
import { logLevelLabel, logSeverity } from '@shared/utils/log-display.util';
import { jobDisplayName } from '@shared/utils/job-display.util';
import { freshRowKeys } from '@shared/utils/fresh-rows.util';
import { copyToClipboard } from '@shared/utils/clipboard.util';
import { buildCsv } from '@shared/utils/csv.util';

const LOG_LEVELS: SelectOption[] = [
  { label: 'All Levels', value: '' },
  { label: 'Error', value: LogEventLevel.Error },
  { label: 'Warning', value: LogEventLevel.Warning },
  { label: 'Information', value: LogEventLevel.Information },
  { label: 'Debug', value: LogEventLevel.Debug },
  { label: 'Trace', value: LogEventLevel.Verbose },
];

@Component({
  selector: 'app-logs',
  standalone: true,
  imports: [
    DatePipe,
    FormsModule,
    NgIcon,
    PageHeaderComponent,
    CardComponent,
    BadgeComponent,
    ButtonComponent,
    SelectComponent,
    InputComponent,
    EmptyStateComponent,
    AnimatedCounterComponent,
    StickyAwareDirective,
    RowToggleDirective,
  ],
  templateUrl: './logs.component.html',
  styleUrl: './logs.component.scss',
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class LogsComponent {
  private readonly hub = inject(AppHubService);
  private readonly toast = inject(ToastService);
  private readonly route = inject(ActivatedRoute);
  private readonly router = inject(Router);

  readonly connected = this.hub.isConnected;
  readonly levelOptions = LOG_LEVELS;

  readonly selectedLevel = signal<unknown>('');
  readonly selectedCategory = signal<unknown>('');
  readonly selectedJobName = signal<unknown>('');
  readonly showFilters = signal(false);
  readonly activeFilterCount = computed(
    () => [this.selectedLevel(), this.selectedCategory(), this.selectedJobName()].filter((value) => !!value).length,
  );
  readonly searchQuery = signal('');
  readonly expandedLog = signal<LogEntry | null>(null);
  readonly showActionsMenu = signal(false);
  private readonly actionsWrapper = viewChild<ElementRef<HTMLElement>>('actionsWrapper');

  @HostListener('document:click', ['$event'])
  onDocumentClick(event: MouseEvent): void {
    if (this.showActionsMenu() && !this.actionsWrapper()?.nativeElement.contains(event.target as Node)) {
      this.showActionsMenu.set(false);
    }
  }

  @HostListener('document:keydown.escape')
  onEscape(): void {
    this.showActionsMenu.set(false);
  }
  readonly selectedJobRunId = toSignal(
    this.route.queryParamMap.pipe(map((params) => params.get('jobRunId') || null)),
    { initialValue: this.route.snapshot.queryParamMap.get('jobRunId') || null },
  );

  readonly filteredLogs = computed(() => {
    let logs = this.hub.logs();
    const level = this.selectedLevel() as string;
    const category = this.selectedCategory() as string;
    const jobName = this.selectedJobName() as string;
    const query = this.searchQuery().toLowerCase();
    const runId = this.selectedJobRunId();

    if (runId) {
      logs = logs.filter((l) => l.jobRunId === runId);
    }
    if (level) {
      logs = logs.filter((l) => l.level.toLowerCase() === level.toLowerCase());
    }
    if (category) {
      logs = logs.filter((l) => l.category === category);
    }
    if (jobName) {
      logs = logs.filter((l) => l.jobName === jobName);
    }
    if (query) {
      logs = logs.filter(
        (l) =>
          l.message.toLowerCase().includes(query) ||
          l.category?.toLowerCase().includes(query) ||
          l.exception?.toLowerCase().includes(query) ||
          l.instanceName?.toLowerCase().includes(query) ||
          l.downloadClientType?.toLowerCase().includes(query) ||
          l.downloadClientName?.toLowerCase().includes(query) ||
          l.jobName?.toLowerCase().includes(query) ||
          (!!l.jobName && this.jobDisplayName(l.jobName).toLowerCase().includes(query)) ||
          l.jobRunId?.toLowerCase().includes(query)
      );
    }
    return logs.slice().sort((a, b) =>
      new Date(b.timestamp).getTime() - new Date(a.timestamp).getTime()
    );
  });

  readonly freshLogs = freshRowKeys(() => this.hub.logs(), (log) => log);

  readonly categoryOptions = computed<SelectOption[]>(() => {
    const cats = new Set(this.hub.logs().map((l) => l.category).filter(Boolean));
    return [
      { label: 'All Categories', value: '' },
      ...Array.from(cats).sort().map((c) => ({ label: c!, value: c! })),
    ];
  });

  readonly jobNameOptions = computed<SelectOption[]>(() => {
    const names = new Set(this.hub.logs().map((l) => l.jobName).filter(Boolean));
    return [
      { label: 'All Jobs', value: '' },
      ...Array.from(names).sort().map((n) => ({ label: this.jobDisplayName(n!), value: n! })),
    ];
  });

  isExpandable(log: LogEntry): boolean {
    return !!(log.exception || log.jobName || log.instanceName || log.downloadClientType || log.jobRunId);
  }

  toggleExpand(log: LogEntry): void {
    this.expandedLog.update((current) => (current === log ? null : log));
  }

  clearLogs(): void {
    this.showActionsMenu.set(false);
    this.hub.clearLogs();
    this.toast.info('Logs cleared');
  }

  refreshLogs(): void {
    this.hub.requestRecentLogs();
    this.toast.info('Refreshing logs...');
  }

  copyLog(log: LogEntry): void {
    const text = `[${log.timestamp}] [${log.level}] ${log.category ? `[${log.category}] ` : ''}${log.message}${log.exception ? '\n' + log.exception : ''}`;
    copyToClipboard(text).then(
      () => this.toast.success('Log copied'),
      () => this.toast.error('Failed to copy log'),
    );
  }

  copyAllLogs(): void {
    this.showActionsMenu.set(false);
    const logs = this.filteredLogs();
    const text = logs
      .map((l) => `[${l.timestamp}] [${l.level}] ${l.category ? `[${l.category}] ` : ''}${l.message}`)
      .join('\n');
    copyToClipboard(text).then(
      () => this.toast.success(`${logs.length} logs copied`),
      () => this.toast.error('Failed to copy logs'),
    );
  }

  exportLogs(format: 'json' | 'csv' | 'text'): void {
    this.showActionsMenu.set(false);
    const logs = this.filteredLogs();
    let content: string;
    let mimeType: string;
    let ext: string;

    switch (format) {
      case 'json':
        content = JSON.stringify(logs, null, 2);
        mimeType = 'application/json';
        ext = 'json';
        break;
      case 'csv': {
        content = buildCsv(
          ['Timestamp', 'Level', 'Category', 'Message', 'Exception', 'JobName', 'InstanceName', 'DownloadClientType', 'DownloadClientName', 'JobRunId'],
          logs.map((l) => [
            l.timestamp,
            l.level,
            l.category,
            l.message,
            l.exception,
            l.jobName,
            l.instanceName,
            l.downloadClientType,
            l.downloadClientName,
            l.jobRunId,
          ]),
        );
        mimeType = 'text/csv';
        ext = 'csv';
        break;
      }
      case 'text':
        content = logs
          .map((l) => `[${l.timestamp}] [${l.level}] ${l.category ? `[${l.category}] ` : ''}${l.message}${l.exception ? '\n' + l.exception : ''}`)
          .join('\n');
        mimeType = 'text/plain';
        ext = 'txt';
        break;
    }

    const blob = new Blob([content], { type: mimeType });
    const url = URL.createObjectURL(blob);
    const a = document.createElement('a');
    a.href = url;
    a.download = `cleanuparr-logs.${ext}`;
    a.click();
    URL.revokeObjectURL(url);
    this.toast.success(`Logs exported as ${format.toUpperCase()}`);
  }

  filterByJobRunId(runId: string): Promise<boolean> {
    return this.router.navigate([], {
      relativeTo: this.route,
      queryParams: { jobRunId: runId },
      queryParamsHandling: 'merge',
      preserveFragment: true,
    });
  }

  clearJobRunFilter(): Promise<boolean> {
    return this.router.navigate([], {
      relativeTo: this.route,
      queryParams: { jobRunId: null },
      queryParamsHandling: 'merge',
      preserveFragment: true,
    });
  }

  readonly jobDisplayName = jobDisplayName;

  readonly logSeverity = logSeverity;

  readonly logLevelLabel = logLevelLabel;
}
