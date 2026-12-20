import { Injectable, computed, effect, inject, signal, untracked } from '@angular/core';
import { rxResource } from '@angular/core/rxjs-interop';
import { GeneralConfigApi } from '@core/api/general-config.api';
import { AppHubService } from '@core/realtime/app-hub.service';
import { JobStatus, JobType } from '@shared/models/enums';
import { matchEnum } from '@shared/utils/enum.util';

const CLEANING_JOBS: ReadonlySet<string> = new Set([JobType.QueueCleaner, JobType.MalwareBlocker, JobType.DownloadCleaner]);
const RUNNABLE_STATUSES: ReadonlySet<JobStatus | null> = new Set([JobStatus.Scheduled, JobStatus.Running]);

@Injectable({ providedIn: 'root' })
export class SystemStatusService {
  private readonly generalConfigApi = inject(GeneralConfigApi);
  private readonly hub = inject(AppHubService);

  private readonly generation = signal(0);

  private readonly config = rxResource({
    params: () => this.generation(),
    stream: () => this.generalConfigApi.get(),
  });

  /** Null while the config is loading or unreadable, so an unknown mode never reads as "dry run off". */
  readonly dryRun = computed<boolean | null>(() => (this.config.hasValue() ? this.config.value().dryRun : null));

  /** Null until the job list arrives, so a slow connection never reads as "nothing enabled". */
  readonly cleaningEnabled = computed<boolean | null>(() => {
    const jobs = this.hub.jobs().filter((job) => CLEANING_JOBS.has(job.jobType));
    if (jobs.length === 0) {
      return null;
    }
    return jobs.some((job) => RUNNABLE_STATUSES.has(matchEnum(JobStatus, job.status)));
  });

  constructor() {
    let connectedBefore = false;
    effect(() => {
      if (!this.hub.isConnected()) {
        return;
      }
      if (connectedBefore) {
        untracked(() => this.generation.update((n) => n + 1));
      }
      connectedBefore = true;
    });
  }

  refresh(): void {
    this.generation.update((n) => n + 1);
  }
}
