import { ApplicationRef, signal, WritableSignal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { Subject, of, throwError } from 'rxjs';
import { GeneralConfigApi } from '@core/api/general-config.api';
import { AppHubService } from '@core/realtime/app-hub.service';
import { JobInfo } from '@core/models/job.models';
import { SystemStatusService } from './system-status.service';

function job(jobType: string, status: string): JobInfo {
  return { name: jobType, jobType, status, schedule: '' };
}

describe('SystemStatusService', () => {
  interface Harness {
    service: SystemStatusService;
    jobs: WritableSignal<JobInfo[]>;
    connected: WritableSignal<boolean>;
    get: ReturnType<typeof vi.fn>;
  }

  function setup(dryRun: boolean, get = vi.fn(() => of({ dryRun }))): Harness {
    const jobs = signal<JobInfo[]>([]);
    const connected = signal(false);
    TestBed.configureTestingModule({
      providers: [
        { provide: GeneralConfigApi, useValue: { get } },
        { provide: AppHubService, useValue: { jobs, isConnected: connected } },
      ],
    });
    const service = TestBed.inject(SystemStatusService);
    TestBed.tick();
    return { service, jobs, connected, get };
  }

  it('reads dry run from the general config', () => {
    expect(setup(true).service.dryRun()).toBe(true);
  });

  it('reports dry run as unknown when the config read fails', () => {
    const { service } = setup(false, vi.fn(() => throwError(() => new Error('down'))));

    expect(service.dryRun()).toBeNull();
  });

  it('reloads the config when the hub reconnects', () => {
    const { service, connected, get } = setup(false);
    connected.set(true);
    TestBed.tick();
    expect(get).toHaveBeenCalledTimes(1);

    get.mockReturnValue(of({ dryRun: true }));
    connected.set(false);
    TestBed.tick();
    connected.set(true);
    TestBed.tick();

    expect(get).toHaveBeenCalledTimes(2);
    expect(service.dryRun()).toBe(true);
  });

  it('refetches the config on refresh', () => {
    const { service, get } = setup(false);
    service.refresh();
    TestBed.tick();

    expect(get).toHaveBeenCalledTimes(2);
  });

  it('keeps the latest config when refreshed while the first load is pending', async () => {
    const first = new Subject<{ dryRun: boolean }>();
    const second = new Subject<{ dryRun: boolean }>();
    const get = vi.fn().mockReturnValueOnce(first).mockReturnValueOnce(second);
    const { service } = setup(false, get);

    service.refresh();
    TestBed.tick();
    expect(get).toHaveBeenCalledTimes(2);

    second.next({ dryRun: true });
    await TestBed.inject(ApplicationRef).whenStable();
    expect(service.dryRun()).toBe(true);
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
