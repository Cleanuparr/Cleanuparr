import { Injectable, computed, inject } from '@angular/core';
import { rxResource } from '@angular/core/rxjs-interop';
import { GeneralConfigApi } from '@core/api/general-config.api';
import { AppHubService } from '@core/realtime/app-hub.service';
import { JobStatus, JobType } from '@shared/models/enums';
import { matchEnum } from '@shared/utils/enum.util';

const CLEANING_JOBS: readonly string[] = [JobType.QueueCleaner, JobType.MalwareBlocker, JobType.DownloadCleaner];
const INACTIVE_STATUSES: readonly (JobStatus | null)[] = [JobStatus.NotScheduled, JobStatus.NotFound];

@Injectable({ providedIn: 'root' })
export class SystemStatusService {
  private readonly generalConfigApi = inject(GeneralConfigApi);
  private readonly hub = inject(AppHubService);

  private readonly config = rxResource({
    stream: () => this.generalConfigApi.get(),
  });

  readonly dryRun = computed(() => (this.config.hasValue() ? this.config.value().dryRun : false));

  /** Null until the job list arrives, so a slow connection never reads as "nothing enabled". */
  readonly cleaningEnabled = computed<boolean | null>(() => {
    const jobs = this.hub.jobs().filter((job) => CLEANING_JOBS.includes(job.jobType));
    if (jobs.length === 0) {
      return null;
    }
    return jobs.some((job) => !INACTIVE_STATUSES.includes(matchEnum(JobStatus, job.status)));
  });

  refresh(): void {
    this.config.reload();
  }
}
