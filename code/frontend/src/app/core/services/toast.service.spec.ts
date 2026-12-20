import { effect, signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { ToastService } from './toast.service';

describe('ToastService', () => {
  function setup(): ToastService {
    return TestBed.inject(ToastService);
  }

  beforeEach(() => {
    vi.useFakeTimers();
  });

  afterEach(() => {
    vi.useRealTimers();
  });

  it('appends a toast and reports that toasts are present', () => {
    const toasts = setup();

    expect(toasts.hasToasts()).toBe(false);

    toasts.success('Saved');

    expect(toasts.hasToasts()).toBe(true);
    expect(toasts.toasts()).toEqual([{ id: 0, severity: 'success', message: 'Saved', duration: 4000 }]);
  });

  it('drops a repeated message inside the dedup window but keeps it afterwards', () => {
    const toasts = setup();

    toasts.info('Still working');
    vi.advanceTimersByTime(299);
    toasts.info('Still working');

    expect(toasts.toasts().length).toBe(1);

    vi.advanceTimersByTime(1);
    toasts.info('Still working');

    expect(toasts.toasts().length).toBe(2);
  });

  it('keeps two different messages raised inside the dedup window', () => {
    const toasts = setup();

    toasts.info('First');
    vi.advanceTimersByTime(10);
    toasts.info('Second');

    expect(toasts.toasts().map((toast) => toast.message)).toEqual(['First', 'Second']);
  });

  it('auto-dismisses each toast when its own duration elapses', () => {
    const toasts = setup();

    toasts.success('Saved');
    toasts.warning('Careful');

    vi.advanceTimersByTime(4000);

    expect(toasts.toasts().map((toast) => toast.message)).toEqual(['Careful']);

    vi.advanceTimersByTime(1000);

    expect(toasts.toasts()).toEqual([]);
    expect(toasts.hasToasts()).toBe(false);
  });

  it('keeps an error until the user dismisses it', () => {
    const toasts = setup();

    toasts.error('Failed');
    vi.advanceTimersByTime(60_000);

    expect(toasts.toasts().map((toast) => toast.message)).toEqual(['Failed']);

    toasts.dismiss(toasts.toasts()[0].id);

    expect(toasts.toasts()).toEqual([]);
  });

  it('does not stack a sticky error that is already on screen', () => {
    const toasts = setup();

    toasts.error('Failed');
    vi.advanceTimersByTime(1000);
    toasts.error('Failed');

    expect(toasts.toasts()).toHaveLength(1);
  });

  it('keeps a repeated error that arrives while the old one is being dismissed', () => {
    const toasts = setup();

    toasts.error('Save failed');
    toasts.beginDismiss(toasts.toasts()[0].id);
    vi.advanceTimersByTime(100);
    vi.setSystemTime(Date.now() + 1000);
    toasts.error('Save failed');

    expect(toasts.toasts().length).toBe(2);

    vi.advanceTimersByTime(300);

    expect(toasts.toasts().map((t) => t.message)).toEqual(['Save failed']);
    expect(toasts.dismissing().size).toBe(0);
  });

  it('does not re-show a dismissed error raised from an effect', () => {
    const toasts = setup();
    const attempt = signal(0);

    TestBed.runInInjectionContext(() => {
      effect(() => {
        attempt();
        toasts.error('E');
      });
    });
    TestBed.tick();
    vi.advanceTimersByTime(1000);
    attempt.set(1);
    TestBed.tick();

    expect(toasts.toasts()).toHaveLength(1);

    vi.advanceTimersByTime(1000);
    toasts.beginDismiss(toasts.toasts()[0].id);
    TestBed.tick();
    vi.advanceTimersByTime(300);

    expect(toasts.toasts()).toEqual([]);
  });

  it('still drops a repeated sticky error that is not being dismissed', () => {
    const toasts = setup();

    toasts.error('Save failed');
    vi.setSystemTime(Date.now() + 1000);
    toasts.error('Save failed');

    expect(toasts.toasts().length).toBe(1);
  });
});
