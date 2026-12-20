import { ComponentFixture, TestBed } from '@angular/core/testing';
import { ToastService } from '@core/services/toast.service';
import { ToastContainerComponent } from './toast-container.component';

describe('ToastContainerComponent', () => {
  let fixture: ComponentFixture<ToastContainerComponent>;
  let toasts: ToastService;

  beforeEach(() => {
    vi.useFakeTimers();
    toasts = TestBed.inject(ToastService);
    fixture = TestBed.createComponent(ToastContainerComponent);
    fixture.detectChanges();
  });

  afterEach(() => {
    toasts.clear();
    vi.useRealTimers();
  });

  function toast(): HTMLElement | null {
    return fixture.nativeElement.querySelector('.toast');
  }

  it('renders an error toast as an alert without a progress bar', () => {
    toasts.error('Boom');
    fixture.detectChanges();

    expect(toast()!.getAttribute('role')).toBe('alert');
    expect(toast()!.classList).toContain('toast--error');
    expect(toast()!.querySelector('.toast__progress')).toBeNull();
  });

  it('renders a timed success toast with a progress bar and no role', () => {
    toasts.success('Saved');
    fixture.detectChanges();

    const progress: HTMLElement = toast()!.querySelector('.toast__progress')!;
    expect(progress.style.animationDuration).toBe('4000ms');
    expect(toast()!.hasAttribute('role')).toBe(false);
  });

  it('plays the exit state on close and removes the toast afterwards', () => {
    toasts.success('Saved');
    fixture.detectChanges();

    (toast()!.querySelector('.toast__close') as HTMLButtonElement).click();
    fixture.detectChanges();
    expect(toast()!.classList).toContain('toast--removing');

    vi.advanceTimersByTime(300);
    fixture.detectChanges();
    expect(toast()).toBeNull();
  });
});
