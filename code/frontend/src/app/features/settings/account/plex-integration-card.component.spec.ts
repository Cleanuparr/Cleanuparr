import { Component, Provider, signal } from '@angular/core';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { Observable, Subject, of, throwError } from 'rxjs';
import { ApiError } from '@core/interceptors/error.interceptor';
import { PASSWORD_PROMPT_CANCELLED_CODE } from '@core/interceptors/password-required.interceptor';
import { AccountApi, PlexPinResponse, PlexPinStatus } from '@core/api/account.api';
import { ConfirmOptions, ConfirmService } from '@core/services/confirm.service';
import { PasswordPromptService } from '@core/services/password-prompt.service';
import { ToastService } from '@core/services/toast.service';
import { PlexIntegrationCardComponent } from './plex-integration-card.component';

@Component({
  imports: [PlexIntegrationCardComponent],
  template: `<app-plex-integration-card
    [linked]="linked()"
    [username]="username()"
    [oidcExclusiveMode]="exclusive()"
    (changed)="changes.push('changed')"
  />`,
})
class HostComponent {
  readonly linked = signal(false);
  readonly username = signal('');
  readonly exclusive = signal(false);
  readonly changes: string[] = [];
}

const PIN: PlexPinResponse = { pinId: 4242, authUrl: 'https://plex.tv/link?code=ABCD' };

describe('PlexIntegrationCardComponent', () => {
  beforeEach(() => {
    vi.useFakeTimers();
  });

  afterEach(() => {
    vi.useRealTimers();
    vi.unstubAllGlobals();
  });

  function setup(options: {
    linked?: boolean;
    linkFails?: boolean;
    link$?: Observable<PlexPinResponse>;
    popupBlocked?: boolean;
    promptAnswer?: string | null;
    deferPrompt?: boolean;
    useRealPrompt?: boolean;
    verify?: () => Observable<PlexPinStatus>;
    unlinkFails?: boolean;
    unlinkError?: ApiError;
    confirmAnswer?: boolean;
  } = {}) {
    const toasts: string[] = [];
    const confirmations: ConfirmOptions[] = [];
    const verifiedPins: number[] = [];
    const verifiedPasswords: string[] = [];
    const linkPasswords: string[] = [];
    const promptOwners: (object | undefined)[] = [];
    let promptCalls = 0;
    let resolvePrompt: ((password: string | null) => void) | null = null;
    const cancelPrompt = vi.fn((owner?: object) => {
      const currentOwner = promptOwners[promptOwners.length - 1];
      if (owner !== undefined && owner !== currentOwner) {
        return;
      }
      resolvePrompt?.(null);
      resolvePrompt = null;
    });
    const authWindow = { location: { href: '' }, close: vi.fn() };
    const opened: string[] = [];
    const open = vi.fn((url: string) => {
      opened.push(url);
      return options.popupBlocked ? null : authWindow;
    });
    vi.stubGlobal('open', open);

    const providers: Provider[] = [
      {
        provide: AccountApi,
        useValue: {
          linkPlex: (password: string) => {
            linkPasswords.push(password);
            if (options.link$) {
              return options.link$;
            }
            return options.linkFails ? throwError(() => ({ message: 'boom' })) : of(PIN);
          },
          verifyPlexLink: (pinId: number, password: string) => {
            verifiedPins.push(pinId);
            verifiedPasswords.push(password);
            return options.verify ? options.verify() : of({ completed: false } as PlexPinStatus);
          },
          unlinkPlex: () =>
            options.unlinkError
              ? throwError(() => options.unlinkError)
              : options.unlinkFails
                ? throwError(() => ({ message: 'boom' }))
                : of(undefined),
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
    ];

    if (!options.useRealPrompt) {
      providers.push({
        provide: PasswordPromptService,
        useValue: {
          prompt: (_promptOptions?: unknown, owner?: object) => {
            promptCalls++;
            promptOwners.push(owner);
            if (options.deferPrompt) {
              return new Promise<string | null>((resolve) => {
                resolvePrompt = resolve;
              });
            }
            return Promise.resolve(
              options.promptAnswer === undefined ? 'secret' : options.promptAnswer,
            );
          },
          cancel: cancelPrompt,
        },
      });
    }

    TestBed.configureTestingModule({ providers });

    const fixture = TestBed.createComponent(HostComponent);
    fixture.componentInstance.linked.set(options.linked ?? false);
    fixture.detectChanges();
    return {
      fixture,
      toasts,
      confirmations,
      verifiedPins,
      verifiedPasswords,
      linkPasswords,
      promptCalls: () => promptCalls,
      promptOwners,
      cancelPrompt,
      authWindow,
      opened,
      open,
    };
  }

  function card(fixture: ComponentFixture<HostComponent>): PlexIntegrationCardComponent {
    return fixture.debugElement.children[0].componentInstance as PlexIntegrationCardComponent;
  }

  function actionButton(fixture: ComponentFixture<HostComponent>): HTMLButtonElement {
    return fixture.nativeElement.querySelector('button.btn') as HTMLButtonElement;
  }

  async function click(fixture: ComponentFixture<HostComponent>): Promise<void> {
    actionButton(fixture).click();
    fixture.detectChanges();
    await Promise.resolve();
    await Promise.resolve();
    fixture.detectChanges();
  }

  it('asks for the password, opens the popup and sends the password to link and verify', async () => {
    const { fixture, authWindow, opened, linkPasswords } = setup();

    await click(fixture);

    expect(opened).toEqual(['']);
    expect(authWindow.location.href).toBe(PIN.authUrl);
    expect(linkPasswords).toEqual(['secret']);
    expect(card(fixture).plexLinking()).toBe(true);
    expect(actionButton(fixture).textContent!.trim()).toBe('Waiting for Plex...');
    expect(actionButton(fixture).disabled).toBe(true);
  });

  it('does nothing when the password prompt is cancelled', async () => {
    const { fixture, toasts, opened, linkPasswords, promptCalls } = setup({ promptAnswer: null });

    await click(fixture);

    expect(promptCalls()).toBe(1);
    expect(opened).toEqual([]);
    expect(linkPasswords).toEqual([]);
    expect(card(fixture).plexLinking()).toBe(false);
    expect(toasts).toEqual([]);
  });

  it('cancels the prompt and skips linking when destroyed while the prompt is open', async () => {
    const { fixture, opened, linkPasswords, promptCalls, promptOwners, cancelPrompt } = setup({ deferPrompt: true });

    actionButton(fixture).click();
    fixture.detectChanges();
    await Promise.resolve();
    expect(promptCalls()).toBe(1);

    fixture.destroy();
    await Promise.resolve();
    await Promise.resolve();

    expect(cancelPrompt).toHaveBeenCalledTimes(1);
    expect(promptOwners[0]).toBeDefined();
    expect(cancelPrompt).toHaveBeenCalledWith(promptOwners[0]);
    expect(opened).toEqual([]);
    expect(linkPasswords).toEqual([]);
  });

  it('leaves a prompt opened by someone else open when destroyed', async () => {
    const { fixture } = setup({ useRealPrompt: true });
    const prompt = TestBed.inject(PasswordPromptService);

    actionButton(fixture).click();
    fixture.detectChanges();
    await Promise.resolve();
    expect(prompt.state()).not.toBeNull();

    const other = prompt.prompt({ message: 'Other prompt' });
    expect(prompt.state()?.message).toBe('Other prompt');

    fixture.destroy();

    expect(prompt.state()?.message).toBe('Other prompt');
    prompt.submit('secret');
    await expect(other).resolves.toBe('secret');
  });

  it('opens the auth url in a fresh window when the popup was blocked', async () => {
    const { fixture, opened } = setup({ popupBlocked: true });

    await click(fixture);

    expect(opened).toEqual(['', PIN.authUrl]);
  });

  it('closes the popup and reports a failed link start', async () => {
    const { fixture, toasts, authWindow, verifiedPins } = setup({ linkFails: true });

    await click(fixture);
    vi.advanceTimersByTime(10000);

    expect(authWindow.close).toHaveBeenCalledTimes(1);
    expect(toasts).toEqual(['error:boom']);
    expect(card(fixture).plexLinking()).toBe(false);
    expect(verifiedPins).toEqual([]);
  });

  it('polls the pin every two seconds with the password and links the account once it completes', async () => {
    let completed = false;
    const { fixture, toasts, verifiedPins, verifiedPasswords } = setup({
      verify: () => of({ completed, plexUsername: 'ziggy' }),
    });

    await click(fixture);
    vi.advanceTimersByTime(4000);

    expect(verifiedPins).toEqual([4242, 4242]);
    expect(verifiedPasswords).toEqual(['secret', 'secret']);
    expect(fixture.componentInstance.changes).toEqual([]);

    completed = true;
    vi.advanceTimersByTime(2000);
    fixture.detectChanges();

    expect(toasts).toEqual(['success:Plex account linked']);
    expect(fixture.componentInstance.changes).toEqual(['changed']);
    expect(card(fixture).plexLinking()).toBe(false);
    expect(fixture.componentInstance.linked()).toBe(false);
    expect(fixture.nativeElement.querySelector('.status-value')?.textContent).toBe('ziggy');
    expect(fixture.nativeElement.textContent).toContain('Unlink Plex Account');

    vi.advanceTimersByTime(10000);

    expect(verifiedPins).toHaveLength(3);
  });

  it('surfaces a verify failure, closes the popup and stops polling', async () => {
    const { fixture, toasts, verifiedPins, authWindow } = setup({
      verify: () => throwError(() => new Error('plex down')),
    });

    await click(fixture);
    vi.advanceTimersByTime(10000);
    fixture.detectChanges();

    expect(verifiedPins).toEqual([4242]);
    expect(authWindow.close).toHaveBeenCalledTimes(1);
    expect(toasts).toEqual(['error:plex down']);
    expect(card(fixture).plexLinking()).toBe(false);
    expect(fixture.componentInstance.changes).toEqual([]);
  });

  it('reports poll onError with the ApiError message', async () => {
    const { fixture, toasts, verifiedPins, authWindow } = setup({
      verify: () => throwError(() => new Error('Plex service down')),
    });

    await click(fixture);
    vi.advanceTimersByTime(10000);
    fixture.detectChanges();

    expect(verifiedPins).toEqual([4242]);
    expect(authWindow.close).toHaveBeenCalledTimes(1);
    expect(toasts).toEqual(['error:Plex service down']);
    expect(card(fixture).plexLinking()).toBe(false);
  });

  it('times out after the poller gives up', async () => {
    const { fixture, toasts, verifiedPins, authWindow } = setup();

    await click(fixture);
    vi.advanceTimersByTime(120000);

    expect(verifiedPins).toHaveLength(60);
    expect(toasts).toEqual([]);

    vi.advanceTimersByTime(2000);
    fixture.detectChanges();

    expect(authWindow.close).toHaveBeenCalledTimes(1);
    expect(toasts).toEqual(['error:Plex linking timed out']);
    expect(card(fixture).plexLinking()).toBe(false);
  });

  it('stops polling when the card is destroyed', async () => {
    const { fixture, verifiedPins } = setup();

    await click(fixture);
    vi.advanceTimersByTime(4000);

    expect(verifiedPins).toHaveLength(2);

    fixture.destroy();
    vi.advanceTimersByTime(20000);

    expect(verifiedPins).toHaveLength(2);
  });

  it('closes the popup and stops linking when destroyed while the link request succeeds', async () => {
    const link$ = new Subject<PlexPinResponse>();
    const { fixture, authWindow, opened, toasts, verifiedPins } = setup({ link$ });

    await click(fixture);
    expect(opened).toEqual(['']);

    fixture.destroy();
    link$.next(PIN);
    link$.complete();
    await Promise.resolve();
    fixture.detectChanges();
    vi.advanceTimersByTime(20000);

    expect(authWindow.close).toHaveBeenCalledTimes(1);
    expect(authWindow.location.href).toBe('');
    expect(opened).toEqual(['']);
    expect(verifiedPins).toEqual([]);
    expect(toasts).toEqual([]);
  });

  it('closes the popup and skips the error toast when destroyed while the link request fails', async () => {
    const link$ = new Subject<PlexPinResponse>();
    const { fixture, authWindow, opened, toasts } = setup({ link$ });

    await click(fixture);
    expect(opened).toEqual(['']);

    fixture.destroy();
    link$.error({ message: 'boom' });
    await Promise.resolve();
    fixture.detectChanges();

    expect(authWindow.close).toHaveBeenCalledTimes(1);
    expect(authWindow.location.href).toBe('');
    expect(opened).toEqual(['']);
    expect(toasts).toEqual([]);
  });

  it('keeps the link when the unlink confirmation is declined', async () => {
    const { fixture, toasts, confirmations } = setup({ linked: true, confirmAnswer: false });
    fixture.componentInstance.username.set('ziggy');
    fixture.detectChanges();

    expect((fixture.nativeElement.querySelector('.status-value') as HTMLElement).textContent!.trim()).toBe('ziggy');

    await card(fixture).confirmUnlinkPlex();
    fixture.detectChanges();

    expect(confirmations).toEqual([
      {
        title: 'Unlink Plex',
        message: 'This will remove your linked Plex account. You will no longer be able to log in with Plex.',
        confirmLabel: 'Unlink',
        destructive: true,
      },
    ]);
    expect(toasts).toEqual([]);
    expect(fixture.componentInstance.changes).toEqual([]);
  });

  it('clears the unlinking state without a toast when the prompt is cancelled', async () => {
    const cancelled = new ApiError('Password prompt cancelled');
    cancelled.statusCode = 403;
    cancelled.code = PASSWORD_PROMPT_CANCELLED_CODE;
    const { fixture, toasts } = setup({ linked: true, unlinkError: cancelled });

    await card(fixture).confirmUnlinkPlex();
    fixture.detectChanges();

    expect(toasts).toEqual([]);
    expect(card(fixture).plexUnlinking()).toBe(false);
    expect(fixture.componentInstance.changes).toEqual([]);
  });

  it('reports the unlink and asks the parent to reload', async () => {
    const { fixture, toasts } = setup({ linked: true });

    await card(fixture).confirmUnlinkPlex();
    fixture.detectChanges();

    expect(toasts).toEqual(['success:Plex account unlinked']);
    expect(fixture.componentInstance.changes).toEqual(['changed']);
    expect(card(fixture).plexUnlinking()).toBe(false);
    expect(fixture.componentInstance.linked()).toBe(true);
    expect(fixture.nativeElement.querySelector('.status-value')).toBeNull();
    expect(fixture.nativeElement.textContent).toContain('Link Plex Account');
  });

  it('disables both actions under OIDC exclusive mode', () => {
    const { fixture } = setup();
    fixture.componentInstance.exclusive.set(true);
    fixture.detectChanges();

    expect(actionButton(fixture).disabled).toBe(true);
    expect((fixture.nativeElement.querySelector('.section-notice') as HTMLElement).textContent!.trim()).toBe(
      'Plex login is disabled while OIDC exclusive mode is active.',
    );

    fixture.componentInstance.linked.set(true);
    fixture.detectChanges();

    expect(actionButton(fixture).disabled).toBe(true);
  });
});
