import { ComponentFixture, TestBed } from '@angular/core/testing';
import { Subject, of, throwError } from 'rxjs';
import { AccountApi, ChangeUsernameRequest } from '@core/api/account.api';
import { AuthService } from '@core/auth/auth.service';
import { ToastService } from '@core/services/toast.service';
import { ChangeUsernameCardComponent } from './change-username-card.component';

const REJECTED_USERNAMES = [
  {
    reason: 'a trimmed username shorter than three characters',
    username: '  ab  ',
    error: 'Username must be at least 3 characters',
  },
  {
    reason: 'an empty username',
    username: '',
    error: 'Username is required',
  },
  {
    reason: 'an unchanged username',
    username: 'admin',
    error: 'New username must be different from the current username',
  },
];

describe('ChangeUsernameCardComponent', () => {
  function setup(options: { fails?: boolean; rateLimitedSeconds?: number; wrongPasswordSeconds?: number; pending?: boolean; oidcExclusiveMode?: boolean } = {}) {
    const toasts: string[] = [];
    const requests: ChangeUsernameRequest[] = [];
    const pending = new Subject<void>();
    const events: string[] = [];
    let logouts = 0;

    TestBed.configureTestingModule({
      providers: [
        {
          provide: AccountApi,
          useValue: {
            changeUsername: (request: ChangeUsernameRequest) => {
              requests.push(request);
              if (options.wrongPasswordSeconds) {
                return throwError(() => ({
                  message: 'Current password is incorrect',
                  statusCode: 400,
                  retryAfterSeconds: options.wrongPasswordSeconds,
                }));
              }
              if (options.rateLimitedSeconds) {
                return throwError(() => ({
                  message: 'Account is locked',
                  statusCode: 429,
                  retryAfterSeconds: options.rateLimitedSeconds,
                }));
              }
              if (options.fails) {
                return throwError(() => ({ message: 'boom' }));
              }
              return options.pending ? pending : of(undefined);
            },
          },
        },
        {
          provide: AuthService,
          useValue: { logout: () => { logouts++; events.push('logout'); } },
        },
        {
          provide: ToastService,
          useValue: {
            success: (message: string) => toasts.push(`success:${message}`),
            error: (message: string) => toasts.push(`error:${message}`),
          },
        },
      ],
    });

    const fixture = TestBed.createComponent(ChangeUsernameCardComponent);
    fixture.componentRef.setInput('currentUsername', 'admin');
    fixture.componentRef.setInput('oidcExclusiveMode', options.oidcExclusiveMode ?? false);
    fixture.detectChanges();
    fixture.componentInstance.usernameChanged.subscribe(() => events.push('changed'));
    return { fixture, toasts, requests, pending, events, logoutCount: () => logouts };
  }

  function fill(
    fixture: ComponentFixture<ChangeUsernameCardComponent>,
    values: { username?: string; password?: string },
  ): void {
    const inputs = Array.from<HTMLInputElement>(fixture.nativeElement.querySelectorAll('input'));
    const entries: [string | undefined, HTMLInputElement][] = [
      [values.username, inputs[0]],
      [values.password, inputs[1]],
    ];
    for (const [value, element] of entries) {
      if (value !== undefined) {
        element.value = value;
        element.dispatchEvent(new Event('input'));
        element.dispatchEvent(new Event('blur'));
      }
    }
    fixture.detectChanges();
  }

  function submitButton(fixture: ComponentFixture<ChangeUsernameCardComponent>): HTMLButtonElement {
    return Array.from<HTMLButtonElement>(fixture.nativeElement.querySelectorAll('button.btn')).at(-1)!;
  }

  function countdown(fixture: ComponentFixture<ChangeUsernameCardComponent>): string | null {
    const element = fixture.nativeElement.querySelector('.retry-countdown') as HTMLElement | null;
    return element ? element.textContent!.trim() : null;
  }

  function errors(fixture: ComponentFixture<ChangeUsernameCardComponent>): string[] {
    return Array.from<HTMLElement>(fixture.nativeElement.querySelectorAll('.input-error'))
      .map(element => element.textContent!.trim());
  }

  it('prefills the field with the current username', async () => {
    const { fixture } = setup();
    await fixture.whenStable();

    expect(fixture.componentInstance.usernameForm.newUsername().value()).toBe('admin');
    expect(Array.from<HTMLInputElement>(fixture.nativeElement.querySelectorAll('input'))[0].value).toBe('admin');
  });

  it('keeps the submit button disabled until the password is filled', () => {
    const { fixture } = setup();

    expect(submitButton(fixture).disabled).toBe(true);

    fill(fixture, { username: 'renamed', password: 'old-secret' });

    expect(submitButton(fixture).disabled).toBe(false);
  });

  it.each(REJECTED_USERNAMES)('reports $reason', ({ username, error }) => {
    const { fixture, requests } = setup();

    fill(fixture, { username, password: 'old-secret' });

    expect(errors(fixture)).toContain(error);
    expect(submitButton(fixture).disabled).toBe(true);
    expect(requests).toEqual([]);
  });

  it('shows the spinner and blocks a second submit while the request is in flight', () => {
    const { fixture, pending, logoutCount } = setup({ pending: true });

    fill(fixture, { username: 'renamed', password: 'old-secret' });
    submitButton(fixture).click();
    fixture.detectChanges();

    expect(fixture.componentInstance.changingUsername()).toBe(true);
    expect(fixture.nativeElement.querySelector('app-spinner')).not.toBeNull();
    expect(submitButton(fixture).textContent).toContain('Changing...');
    expect(submitButton(fixture).disabled).toBe(true);
    expect(logoutCount()).toBe(0);

    pending.next();
    pending.complete();
    fixture.detectChanges();

    expect(fixture.componentInstance.changingUsername()).toBe(false);
    expect(logoutCount()).toBe(1);
  });

  it('trims the username, signs the user out and asks them to sign in again', () => {
    const { fixture, toasts, requests, logoutCount } = setup();

    fill(fixture, { username: '  renamed  ', password: 'old-secret' });
    submitButton(fixture).click();
    fixture.detectChanges();

    expect(requests).toEqual([{ currentPassword: 'old-secret', newUsername: 'renamed' }]);
    expect(toasts).toEqual(['success:Username changed, please sign in again']);
    expect(logoutCount()).toBe(1);
  });

  it('emits usernameChanged before signing out', () => {
    const { fixture, events } = setup();

    fill(fixture, { username: 'renamed', password: 'old-secret' });
    submitButton(fixture).click();
    fixture.detectChanges();

    expect(events).toEqual(['changed', 'logout']);
  });

  it('surfaces a rejected password, keeps the values and stays signed in', () => {
    const { fixture, toasts, requests, logoutCount } = setup({ fails: true });

    fill(fixture, { username: 'renamed', password: 'wrong-one' });
    submitButton(fixture).click();
    fixture.detectChanges();

    expect(requests).toEqual([{ currentPassword: 'wrong-one', newUsername: 'renamed' }]);
    expect(toasts).toEqual(['error:boom']);
    expect(fixture.componentInstance.usernameForm.newUsername().value()).toBe('renamed');
    expect(fixture.componentInstance.changingUsername()).toBe(false);
    expect(logoutCount()).toBe(0);
  });

  it('reports a wrong current password and blocks the form until the wait ends', () => {
    vi.useFakeTimers();

    try {
      const { fixture, toasts } = setup({ wrongPasswordSeconds: 2 });

      fill(fixture, { username: 'renamed', password: 'wrong' });
      submitButton(fixture).click();
      fixture.detectChanges();

      expect(toasts).toEqual(['error:Current password is incorrect']);
      expect(countdown(fixture)).toBe('Try again in 2s');
      expect(submitButton(fixture).disabled).toBe(true);

      vi.advanceTimersByTime(2000);
      fixture.detectChanges();

      expect(countdown(fixture)).toBeNull();
      expect(submitButton(fixture).disabled).toBe(false);
    } finally {
      vi.useRealTimers();
    }
  });

  it('reports the lockout and blocks the form until it expires', () => {
    vi.useFakeTimers();

    try {
      const { fixture, toasts, logoutCount } = setup({ rateLimitedSeconds: 4 });

      fill(fixture, { username: 'renamed', password: 'old-secret' });
      submitButton(fixture).click();
      fixture.detectChanges();

      expect(toasts).toEqual(['error:Too many failed attempts. Try again in 4s.']);
      expect(countdown(fixture)).toBe('Try again in 4s');
      expect(submitButton(fixture).disabled).toBe(true);
      expect(logoutCount()).toBe(0);

      vi.advanceTimersByTime(4000);
      fixture.detectChanges();

      expect(countdown(fixture)).toBeNull();
      expect(submitButton(fixture).disabled).toBe(false);
    } finally {
      vi.useRealTimers();
    }
  });

  it('locks the form and explains why under OIDC exclusive mode', () => {
    const { fixture, requests } = setup({ oidcExclusiveMode: true });

    fill(fixture, { username: 'renamed', password: 'old-secret' });

    expect(
      (fixture.nativeElement.querySelector('.section-notice') as HTMLElement).textContent!.trim(),
    ).toBe('Username changes are disabled while OIDC exclusive mode is active.');
    expect(submitButton(fixture).disabled).toBe(true);
    expect(requests).toEqual([]);
  });
});
