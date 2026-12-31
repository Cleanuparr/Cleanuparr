import { Component, input } from '@angular/core';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { Observable, of, Subject, throwError } from 'rxjs';
import { AccountApi } from '@core/api/account.api';
import { ConfirmOptions, ConfirmService } from '@core/services/confirm.service';
import { DocumentationService } from '@core/services/documentation.service';
import { ToastService } from '@core/services/toast.service';
import { ApiError } from '@core/interceptors/error.interceptor';
import { PASSWORD_PROMPT_CANCELLED_CODE } from '@core/interceptors/password-required.interceptor';
import { ApiKeyCardComponent } from './api-key-card.component';

function promptCancelledError(): ApiError {
  const error = new ApiError('Password prompt cancelled');
  error.statusCode = 403;
  error.code = PASSWORD_PROMPT_CANCELLED_CODE;
  return error;
}

@Component({
  standalone: true,
  imports: [ApiKeyCardComponent],
  template: `<app-api-key-card [apiKeyPreview]="apiKeyPreview()" [apiKeyFromEnvironment]="apiKeyFromEnvironment()" />`,
})
class HostComponent {
  apiKeyPreview = input('');
  apiKeyFromEnvironment = input(false);
}

describe('ApiKeyCardComponent', () => {
  afterEach(() => {
    Reflect.deleteProperty(navigator, 'clipboard');
  });

  function setup(options: {
    revealFails?: boolean;
    regenerateFails?: boolean;
    revealError?: ApiError;
    regenerateError?: ApiError;
    clipboardFails?: boolean;
    confirmAnswer?: boolean;
    apiKeyFromEnvironment?: boolean;
    regenerate$?: Observable<{ apiKey: string }>;
  } = {}) {
    const toasts: string[] = [];
    const confirmations: ConfirmOptions[] = [];
    const writeText = vi.fn(() =>
      options.clipboardFails ? Promise.reject(new Error('denied')) : Promise.resolve(),
    );
    Object.defineProperty(navigator, 'clipboard', { value: { writeText }, configurable: true });
    let regenerateCalls = 0;

    TestBed.configureTestingModule({
      providers: [
        {
          provide: AccountApi,
          useValue: {
            getApiKey: () => {
              if (options.revealError) {
                return throwError(() => options.revealError);
              }
              return options.revealFails
                ? throwError(() => ({ message: 'boom' }))
                : of({ apiKey: 'live-key-1234' });
            },
            regenerateApiKey: () => {
              regenerateCalls++;
              if (options.regenerateError) {
                return throwError(() => options.regenerateError);
              }
              if (options.regenerate$) {
                return options.regenerate$;
              }
              return options.regenerateFails
                ? throwError(() => ({ message: 'boom' }))
                : of({ apiKey: 'fresh-key-9999' });
            },
          },
        },
        {
          provide: ToastService,
          useValue: {
            success: (message: string) => toasts.push(`success:${message}`),
            error: (message: string) => toasts.push(`error:${message}`),
          },
        },
        {
          provide: ConfirmService,
          useValue: {
            confirm: (confirmOptions: ConfirmOptions) => {
              confirmations.push(confirmOptions);
              return Promise.resolve(options.confirmAnswer ?? true);
            },
          },
        },
      ],
    });

    const fixture = TestBed.createComponent(HostComponent);
    fixture.componentRef.setInput('apiKeyPreview', 'live****1234');
    fixture.componentRef.setInput('apiKeyFromEnvironment', options.apiKeyFromEnvironment ?? false);
    fixture.detectChanges();
    const component: ApiKeyCardComponent = fixture.debugElement.query(
      (element) => element.name === 'app-api-key-card',
    ).componentInstance;
    return { fixture, component, toasts, confirmations, writeText, regenerateCalls: () => regenerateCalls };
  }

  function shownKey(fixture: ComponentFixture<HostComponent>): string {
    return (fixture.nativeElement.querySelector('.api-key-value') as HTMLElement).textContent!.trim();
  }

  function buttonLabels(fixture: ComponentFixture<HostComponent>): string[] {
    return Array.from<HTMLButtonElement>(fixture.nativeElement.querySelectorAll('button.btn')).map((button) =>
      button.textContent!.trim(),
    );
  }

  function click(fixture: ComponentFixture<HostComponent>, label: string): void {
    const button = Array.from<HTMLButtonElement>(fixture.nativeElement.querySelectorAll('button.btn')).find(
      (candidate) => candidate.textContent!.trim() === label,
    );
    button!.click();
    fixture.detectChanges();
  }

  it('shows only the masked preview and no copy action before revealing', () => {
    const { fixture } = setup();

    expect(shownKey(fixture)).toBe('live****1234');
    expect(fixture.nativeElement.querySelector('.api-key-value--masked')).not.toBeNull();
    expect(buttonLabels(fixture)).toEqual(['Reveal', 'Regenerate API Key']);
  });

  it('fetches the key on reveal and clears it again on hide', () => {
    const { fixture, component } = setup();

    click(fixture, 'Reveal');

    expect(shownKey(fixture)).toBe('live-key-1234');
    expect(fixture.nativeElement.querySelector('.api-key-value--masked')).toBeNull();
    expect(buttonLabels(fixture)).toEqual(['Hide', 'Copy', 'Regenerate API Key']);

    click(fixture, 'Hide');

    expect(shownKey(fixture)).toBe('live****1234');
    expect(component.apiKey()).toBe('');
    expect(buttonLabels(fixture)).toEqual(['Reveal', 'Regenerate API Key']);
  });

  it('keeps the key masked and reports the failure when it cannot be loaded', () => {
    const { fixture, component, toasts } = setup({ revealFails: true });

    click(fixture, 'Reveal');

    expect(component.apiKeyRevealed()).toBe(false);
    expect(shownKey(fixture)).toBe('live****1234');
    expect(toasts).toEqual(['error:Failed to load API key: boom']);
  });

  it('hides the prompt cancellation without a toast when revealing', () => {
    const { fixture, component, toasts } = setup({ revealError: promptCancelledError() });

    click(fixture, 'Reveal');

    expect(component.apiKeyRevealed()).toBe(false);
    expect(shownKey(fixture)).toBe('live****1234');
    expect(toasts).toEqual([]);
  });

  it('clears the regenerating state without a toast when the prompt is cancelled', async () => {
    const { fixture, component, toasts } = setup({ regenerateError: promptCancelledError() });

    await component.confirmRegenerateApiKey();
    fixture.detectChanges();

    expect(component.regeneratingApiKey()).toBe(false);
    expect(component.apiKeyRevealed()).toBe(false);
    expect(toasts).toEqual([]);
  });

  it('copies the revealed key to the clipboard', async () => {
    const { fixture, toasts, writeText } = setup();

    click(fixture, 'Reveal');
    click(fixture, 'Copy');
    await Promise.resolve();

    expect(writeText).toHaveBeenCalledWith('live-key-1234');
    expect(toasts).toEqual(['success:API key copied to clipboard']);
  });

  it('reports a rejected clipboard write', async () => {
    const { fixture, toasts } = setup({ clipboardFails: true });

    click(fixture, 'Reveal');
    click(fixture, 'Copy');
    await Promise.resolve();

    expect(toasts).toEqual(['error:Failed to copy API key']);
  });

  it('does not regenerate when the destructive confirmation is declined', async () => {
    const { fixture, component, confirmations, regenerateCalls } = setup({ confirmAnswer: false });

    click(fixture, 'Reveal');
    await component.confirmRegenerateApiKey();
    fixture.detectChanges();

    expect(confirmations).toEqual([
      {
        title: 'Regenerate API Key',
        message: 'This will invalidate the current API key. Any integrations using this key will stop working.',
        confirmLabel: 'Regenerate',
        destructive: true,
      },
    ]);
    expect(regenerateCalls()).toBe(0);
    expect(shownKey(fixture)).toBe('live-key-1234');
  });

  it('replaces the old key with the regenerated one and reveals it', async () => {
    const { fixture, component, toasts, regenerateCalls } = setup();

    click(fixture, 'Regenerate API Key');
    await fixture.whenStable();
    fixture.detectChanges();

    expect(regenerateCalls()).toBe(1);
    expect(shownKey(fixture)).toBe('fresh-key-9999');
    expect(component.apiKeyRevealed()).toBe(true);
    expect(component.regeneratingApiKey()).toBe(false);
    expect(toasts).toEqual(['success:API key regenerated']);
  });

  it('shows a disabled spinner button while regeneration is in flight', async () => {
    const regenerate$ = new Subject<{ apiKey: string }>();
    const { fixture, component } = setup({ regenerate$ });

    await component.confirmRegenerateApiKey();
    fixture.detectChanges();

    const regenerate = fixture.nativeElement.querySelector('.card-actions button.btn') as HTMLButtonElement;
    expect(regenerate.textContent!.trim()).toBe('Regenerating...');
    expect(regenerate.disabled).toBe(true);
    expect(regenerate.querySelector('app-spinner')).not.toBeNull();

    regenerate$.next({ apiKey: 'fresh-key-9999' });
    regenerate$.complete();
    fixture.detectChanges();

    expect(regenerate.textContent!.trim()).toBe('Regenerate API Key');
    expect(regenerate.disabled).toBe(false);
    expect(shownKey(fixture)).toBe('fresh-key-9999');
  });

  it('reports a failed regeneration and keeps the previous key', async () => {
    const { fixture, component, toasts } = setup({ regenerateFails: true });

    click(fixture, 'Reveal');
    await component.confirmRegenerateApiKey();
    fixture.detectChanges();

    expect(shownKey(fixture)).toBe('live-key-1234');
    expect(component.regeneratingApiKey()).toBe(false);
    expect(toasts).toEqual(['error:boom']);
  });

  it('disables regeneration and explains why in a tooltip when the key comes from the environment', async () => {
    const { fixture, confirmations, regenerateCalls } = setup({ apiKeyFromEnvironment: true });
    const regenerate = Array.from<HTMLButtonElement>(fixture.nativeElement.querySelectorAll('button.btn')).find(
      (candidate) => candidate.textContent!.trim() === 'Regenerate API Key',
    )!;

    regenerate.click();
    fixture.detectChanges();
    await fixture.whenStable();

    expect(regenerate.disabled).toBe(true);
    expect(fixture.nativeElement.querySelector('app-tooltip').textContent).toContain('CLEANUPARR_API_KEY');
    expect(confirmations).toHaveLength(0);
    expect(regenerateCalls()).toBe(0);
  });

  it('opens the API key documentation from the help button', () => {
    const { fixture } = setup();
    const open = vi.spyOn(TestBed.inject(DocumentationService), 'openFieldDocumentation').mockImplementation(() => undefined);

    fixture.nativeElement.querySelector('.field-help-btn').click();
    fixture.detectChanges();

    expect(open).toHaveBeenCalledWith('account', 'apiKey');
  });

  it('keeps regeneration enabled and shows no tooltip by default', () => {
    const { fixture } = setup();
    const regenerate = Array.from<HTMLButtonElement>(fixture.nativeElement.querySelectorAll('button.btn')).find(
      (candidate) => candidate.textContent!.trim() === 'Regenerate API Key',
    )!;

    expect(regenerate.disabled).toBe(false);
    expect(fixture.nativeElement.querySelector('app-tooltip')).toBeNull();
  });
});
