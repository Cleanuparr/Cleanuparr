import { signal, WritableSignal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { of } from 'rxjs';
import { GeneralConfigApi } from '@core/api/general-config.api';
import { AppHubService } from '@core/realtime/app-hub.service';
import { JobInfo } from '@core/models/job.models';
import { SystemStatusService } from './system-status.service';

function job(jobType: string, status: string): JobInfo {
  return { name: jobType, jobType, status, schedule: '' };
}

describe('SystemStatusService', () => {
  function setup(dryRun: boolean): { service: SystemStatusService; jobs: WritableSignal<JobInfo[]> } {
    const jobs = signal<JobInfo[]>([]);
    TestBed.configureTestingModule({
      providers: [
        { provide: GeneralConfigApi, useValue: { get: () => of({ dryRun }) } },
        { provide: AppHubService, useValue: { jobs } },
      ],
    });
    const service = TestBed.inject(SystemStatusService);
    TestBed.tick();
    return { service, jobs };
  }

  it('reads dry run from the general config', () => {
    expect(setup(true).service.dryRun()).toBe(true);
  });

  it('reports unknown until the job list arrives', () => {
    expect(setup(false).service.cleaningEnabled()).toBeNull();
  });

  it('ignores jobs that are not cleaners', () => {
    const { service, jobs } = setup(false);
    jobs.set([job('Seeker', 'Scheduled')]);

    expect(service.cleaningEnabled()).toBeNull();
  });

  it('is enabled when any cleaning job is scheduled', () => {
    const { service, jobs } = setup(false);
    jobs.set([job('QueueCleaner', 'Not Scheduled'), job('DownloadCleaner', 'Scheduled')]);

    expect(service.cleaningEnabled()).toBe(true);
  });

  it('is disabled when every cleaning job is unscheduled', () => {
    const { service, jobs } = setup(false);
    jobs.set([job('QueueCleaner', 'Not Scheduled'), job('MalwareBlocker', 'Not Scheduled')]);

    expect(service.cleaningEnabled()).toBe(false);
  });

  it.each(['Paused', 'Error', 'Complete', 'Unknown'])('is disabled when the only cleaning job is %s', (status) => {
    const { service, jobs } = setup(false);
    jobs.set([job('QueueCleaner', status)]);

    expect(service.cleaningEnabled()).toBe(false);
  });

  it('is enabled while a cleaning job is running', () => {
    const { service, jobs } = setup(false);
    jobs.set([job('MalwareBlocker', 'Running')]);

    expect(service.cleaningEnabled()).toBe(true);
  });
});
