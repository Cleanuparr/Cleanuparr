import { ComponentFixture, TestBed } from '@angular/core/testing';
import { By } from '@angular/platform-browser';
import { ActivatedRoute } from '@angular/router';
import { Observable, Subject, of, throwError } from 'rxjs';
import { AccountApi, AccountInfo } from '@core/api/account.api';
import { AuthService } from '@core/auth/auth.service';
import { ConfirmOptions, ConfirmService } from '@core/services/confirm.service';
import { ToastService } from '@core/services/toast.service';
import { ApiError } from '@core/interceptors/error.interceptor';
import { PASSWORD_PROMPT_CANCELLED_CODE } from '@core/interceptors/password-required.interceptor';
import { OidcConfig } from '@shared/models/oidc-config.model';
import { AccountSettingsComponent } from './account-settings.component';
import { PlexIntegrationCardComponent } from './plex-integration-card.component';
import { TwoFactorCardComponent } from './two-factor-card.component';

const ACCOUNT: AccountInfo = {
  username: 'admin',
  plexLinked: true,
  plexUsername: 'ziggy',
  twoFactorEnabled: true,
  apiKeyPreview: 'live****1234',
  apiKeyFromEnvironment: false,
};

const OIDC: OidcConfig = {
  enabled: false,
  issuerUrl: '',
  clientId: '',
  clientSecret: '',
  scopes: '',
  authorizedSubject: '',
  providerName: '',
  redirectUrl: '',
  exclusiveMode: false,
};

function promptCancelledError(): ApiError {
  const error = new ApiError('Password prompt cancelled');
  error.statusCode = 403;
  error.code = PASSWORD_PROMPT_CANCELLED_CODE;
  return error;
}

const ENABLED_OIDC: OidcConfig = {
  enabled: true,
  issuerUrl: 'https://auth.example.com/',
  clientId: 'cleanuparr',
  clientSecret: 'shhh',
  scopes: 'openid email',
  authorizedSubject: 'subject-123',
  providerName: 'Authentik',
  redirectUrl: 'https://cleanuparr.example.com',
  exclusiveMode: true,
};

describe('AccountSettingsComponent', () => {
  afterEach(() => {
    vi.useRealTimers();
  });

  function setup(options: {
    oidc?: OidcConfig;
    loadFails?: boolean;
    pendingLoad?: boolean;
    account?: AccountInfo;
    reload?: Observable<AccountInfo>;
    recoveryCodes?: string[];
    saveFails?: boolean;
    saveError?: ApiError;
    pendingSave?: boolean;
    linkError?: ApiError;
    unlinkFails?: boolean;
    unlinkError?: ApiError;
    confirmAnswer?: boolean;
    queryParams?: Record<string, string>;
  } = {}) {
    const toasts: string[] = [];
    const confirmations: ConfirmOptions[] = [];
    const pendingInfo = new Subject<AccountInfo>();
    const pendingSave = new Subject<void>();
    const savedConfigs: Partial<OidcConfig>[] = [];
    let infoCalls = 0;
    let unlinkCalls = 0;
    let logoutCalls = 0;

    TestBed.configureTestingModule({
      providers: [
        {
          provide: ActivatedRoute,
          useValue: { snapshot: { queryParams: options.queryParams ?? {} } },
        },
        {
          provide: AccountApi,
          useValue: {
            getInfo: (): Observable<AccountInfo> => {
              infoCalls++;
              if (options.loadFails) {
                return throwError(() => new Error('boom'));
              }
              if (options.reload && infoCalls > 1) {
                return options.reload;
              }
              return options.pendingLoad ? pendingInfo : of(options.account ?? ACCOUNT);
            },
            getOidcConfig: () => of(options.oidc ?? OIDC),
            updateOidcConfig: (config: Partial<OidcConfig>) => {
              savedConfigs.push(config);
              if (options.saveError) {
                return throwError(() => options.saveError);
              }
              if (options.pendingSave) {
                return pendingSave;
              }
              return options.saveFails ? throwError(() => ({ message: 'Invalid issuer URL' })) : of(undefined);
            },
            unlinkOidc: () => {
              unlinkCalls++;
              if (options.unlinkError) {
                return throwError(() => options.unlinkError);
              }
              return options.unlinkFails ? throwError(() => ({ message: 'Unlink failed' })) : of(undefined);
            },
            getApiKey: () => of({ apiKey: 'live-key-1234' }),
            regenerateApiKey: () => of({ apiKey: 'fresh-key-9999' }),
            changePassword: () => of(undefined),
            changeUsername: () => of(undefined),
            enable2fa: () =>
              of({ secret: 's', qrCodeUri: 'otpauth://x', recoveryCodes: options.recoveryCodes ?? [] }),
            verifyEnable2fa: () => of(undefined),
            disable2fa: () => of(undefined),
            regenerate2fa: () => of({ secret: 's', qrCodeUri: 'otpauth://x', recoveryCodes: [] }),
            linkPlex: () => of({ pinId: 1, authUrl: 'https://plex.tv/link' }),
            verifyPlexLink: () => of({ completed: false }),
            unlinkPlex: () => of(undefined),
          },
        },
        {
          provide: AuthService,
          useValue: {
            startOidcLink: () =>
              options.linkError
                ? throwError(() => options.linkError)
                : throwError(() => ({ message: 'OIDC configuration invalid' })),
            logout: () => { logoutCalls++; },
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

    const fixture = TestBed.createComponent(AccountSettingsComponent);
    fixture.detectChanges();
    return {
      fixture,
      component: fixture.componentInstance,
      toasts,
      confirmations,
      savedConfigs,
      infoCalls: () => infoCalls,
      unlinkCalls: () => unlinkCalls,
      logoutCalls: () => logoutCalls,
      pendingInfo,
      pendingSave,
    };
  }

  function cardTitles(fixture: ComponentFixture<AccountSettingsComponent>): string[] {
    return Array.from<HTMLElement>(fixture.nativeElement.querySelectorAll('.card__title')).map((title) =>
      title.textContent!.trim(),
    );
  }

  function labelledInput(
    fixture: ComponentFixture<AccountSettingsComponent>,
    label: string,
  ): HTMLInputElement | null {
    const wrapper = Array.from<HTMLElement>(fixture.nativeElement.querySelectorAll('.input-label')).find((element) =>
      element.textContent!.trim().startsWith(label),
    );
    if (!wrapper) {
      return null;
    }
    return fixture.nativeElement.querySelector(`#${wrapper.getAttribute('for')}`) as HTMLInputElement;
  }

  function button(fixture: ComponentFixture<AccountSettingsComponent>, label: string): HTMLButtonElement {
    return Array.from<HTMLButtonElement>(fixture.nativeElement.querySelectorAll('button.btn')).find(
      (candidate) => candidate.textContent!.trim() === label,
    )!;
  }

  function type(input: HTMLInputElement, value: string): void {
    input.value = value;
    input.dispatchEvent(new Event('input'));
  }

  function enableTwoFactor(fixture: ComponentFixture<AccountSettingsComponent>): void {
    type(fixture.nativeElement.querySelector('input[placeholder="Enter your password to enable 2FA"]'), 'my-password');
    fixture.detectChanges();
    button(fixture, 'Enable 2FA').click();
    fixture.detectChanges();
    type(fixture.nativeElement.querySelector('input[placeholder="Enter 6-digit code from your app"]'), '123456');
    fixture.detectChanges();
    button(fixture, 'Verify & Enable 2FA').click();
    fixture.detectChanges();
  }

  function toggle(fixture: ComponentFixture<AccountSettingsComponent>, label: string): HTMLButtonElement {
    return Array.from<HTMLButtonElement>(
      fixture.nativeElement.querySelectorAll('button.toggle__track'),
    ).find((candidate) => candidate.getAttribute('aria-label') === label)!;
  }

  it('renders every account card once the resource resolves', () => {
    const { fixture, toasts } = setup();

    expect(cardTitles(fixture)).toEqual([
      'Change Username',
      'Change Password',
      'Two-Factor Authentication',
      'API Key',
      'Plex Integration',
      'OIDC / SSO',
    ]);
    expect(fixture.componentInstance.account()).toEqual(ACCOUNT);
    expect(fixture.nativeElement.querySelector('.api-key-value')!.textContent!.trim()).toBe('live****1234');
    expect(fixture.nativeElement.querySelector('.status-value--active')!.textContent!.trim()).toBe('Active');
    expect(fixture.nativeElement.textContent).toContain('ziggy');
    expect(toasts).toEqual([]);
  });

  it('shows the retry empty state when the account cannot be loaded', () => {
    const { fixture, toasts, infoCalls } = setup({ loadFails: true });

    expect(fixture.componentInstance.loadError()).toBe(true);
    expect(fixture.nativeElement.querySelector('.empty-state__heading')!.textContent!.trim()).toBe(
      'Could not connect to server',
    );
    expect(cardTitles(fixture)).toEqual([]);
    expect(toasts).toEqual(['error:Failed to load account information: boom']);
    expect(infoCalls()).toBe(1);

    button(fixture, 'Retry').click();
    fixture.detectChanges();

    expect(infoCalls()).toBe(2);
  });

  it('shows the deferred spinner while the account is still loading', async () => {
    vi.useFakeTimers();
    const { fixture, pendingInfo } = setup({ pendingLoad: true });

    expect(fixture.componentInstance.loader.loading()).toBe(true);
    expect(cardTitles(fixture)).toEqual([]);

    vi.advanceTimersByTime(200);
    fixture.detectChanges();

    expect(fixture.nativeElement.querySelector('app-loading-state')).not.toBeNull();
    expect(fixture.nativeElement.querySelector('.settings-form')).toBeNull();

    pendingInfo.next(ACCOUNT);
    pendingInfo.complete();
    vi.useRealTimers();
    await fixture.whenStable();
    fixture.detectChanges();

    expect(fixture.nativeElement.querySelector('app-loading-state')).toBeNull();
    expect(fixture.nativeElement.querySelector('.settings-form')).not.toBeNull();
  });

  it('passes an empty Plex username through when the account has none', () => {
    const { fixture } = setup({ account: { ...ACCOUNT, plexLinked: false, plexUsername: null } });

    const card = fixture.debugElement.query(By.directive(PlexIntegrationCardComponent));

    expect((card.componentInstance as PlexIntegrationCardComponent).username()).toBe('');
  });

  it('reloads the account when the Plex card reports a change', () => {
    const { fixture, infoCalls } = setup();

    expect(infoCalls()).toBe(1);

    const card = fixture.debugElement.query(By.directive(PlexIntegrationCardComponent));
    (card.componentInstance as PlexIntegrationCardComponent).changed.emit();
    fixture.detectChanges();

    expect(infoCalls()).toBe(2);
  });

  it('reloads the account when a card reports a change', () => {
    const { fixture, infoCalls } = setup();

    expect(infoCalls()).toBe(1);

    const card = fixture.debugElement.query(By.directive(TwoFactorCardComponent));
    (card.componentInstance as TwoFactorCardComponent).changed.emit();
    fixture.detectChanges();

    expect(infoCalls()).toBe(2);
  });

  it('keeps the new recovery codes on screen while the account reloads and after it', async () => {
    vi.useFakeTimers();
    const reload = new Subject<AccountInfo>();
    const { fixture } = setup({
      account: { ...ACCOUNT, twoFactorEnabled: false },
      reload,
      recoveryCodes: ['aaaa-1111', 'bbbb-2222'],
    });

    enableTwoFactor(fixture);
    vi.advanceTimersByTime(200);
    fixture.detectChanges();

    expect(fixture.nativeElement.textContent).toContain('aaaa-1111');
    expect(fixture.nativeElement.querySelector('app-loading-state')).toBeNull();

    reload.next({ ...ACCOUNT, twoFactorEnabled: true });
    reload.complete();
    vi.useRealTimers();
    await fixture.whenStable();
    fixture.detectChanges();

    expect(fixture.nativeElement.textContent).toContain('aaaa-1111');
    expect(fixture.nativeElement.textContent).toContain('bbbb-2222');
    expect(fixture.nativeElement.querySelector('.status-value--active')).not.toBeNull();
  });

  it('keeps the new recovery codes on screen when the account reload fails', async () => {
    const { fixture, toasts } = setup({
      account: { ...ACCOUNT, twoFactorEnabled: false },
      reload: throwError(() => new Error('boom')),
      recoveryCodes: ['aaaa-1111'],
    });

    enableTwoFactor(fixture);
    await fixture.whenStable();
    fixture.detectChanges();

    expect(fixture.nativeElement.textContent).toContain('aaaa-1111');
    expect(toasts).toContain('error:Failed to load account information: boom');
  });

  it('keeps unsaved OIDC edits when a card reloads the account', async () => {
    const { fixture, infoCalls } = setup({ oidc: ENABLED_OIDC });
    await fixture.whenStable();
    type(labelledInput(fixture, 'Client ID')!, 'edited-client');
    fixture.detectChanges();

    const card = fixture.debugElement.query(By.directive(PlexIntegrationCardComponent));
    (card.componentInstance as PlexIntegrationCardComponent).changed.emit();
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();

    expect(infoCalls()).toBe(2);
    expect(labelledInput(fixture, 'Client ID')!.value).toBe('edited-client');
  });

  it('hides the OIDC fields until OIDC is switched on', () => {
    const { fixture } = setup();

    expect(labelledInput(fixture, 'Issuer URL')).toBeNull();

    toggle(fixture, 'Enable OIDC').click();
    fixture.detectChanges();

    expect(labelledInput(fixture, 'Issuer URL')!.value).toBe('');
    expect(fixture.nativeElement.textContent).toContain('No account linked');
    expect(button(fixture, 'Link Account')).toBeDefined();
    expect(button(fixture, 'Save OIDC Settings').disabled).toBe(true);
  });

  it('shows the required error on an empty Issuer URL after blur and keeps Save disabled', () => {
    const { fixture } = setup();

    toggle(fixture, 'Enable OIDC').click();
    fixture.detectChanges();
    const issuer = labelledInput(fixture, 'Issuer URL')!;
    const field = issuer.closest('app-input') as HTMLElement;
    expect(field.querySelector('.input-error')).toBeNull();

    issuer.dispatchEvent(new FocusEvent('blur'));
    fixture.detectChanges();

    expect(field.querySelector('.input-error')?.textContent?.trim()).toBe('Issuer URL is required');
    expect(button(fixture, 'Save OIDC Settings').disabled).toBe(true);
  });

  it('shows the required error on an empty Client ID after blur and keeps Save disabled', () => {
    const { fixture } = setup();

    toggle(fixture, 'Enable OIDC').click();
    fixture.detectChanges();
    const clientId = labelledInput(fixture, 'Client ID')!;
    const field = clientId.closest('app-input') as HTMLElement;
    expect(field.querySelector('.input-error')).toBeNull();

    clientId.dispatchEvent(new FocusEvent('blur'));
    fixture.detectChanges();

    expect(field.querySelector('.input-error')?.textContent?.trim()).toBe('Client ID is required');
    expect(button(fixture, 'Save OIDC Settings').disabled).toBe(true);
  });

  it('fills the form from the loaded config and shows the linked subject', async () => {
    const { fixture } = setup({ oidc: ENABLED_OIDC });
    await fixture.whenStable();

    expect(labelledInput(fixture, 'Issuer URL')!.value).toBe(ENABLED_OIDC.issuerUrl);
    expect(labelledInput(fixture, 'Client ID')!.value).toBe(ENABLED_OIDC.clientId);
    expect(labelledInput(fixture, 'Provider Name')!.value).toBe(ENABLED_OIDC.providerName);
    expect(fixture.nativeElement.querySelector('.oidc-link-section__subject')!.textContent!.trim()).toBe(
      'subject-123',
    );
    expect(toggle(fixture, 'Exclusive Mode').getAttribute('aria-checked')).toBe('true');
    expect(button(fixture, 'Save OIDC Settings').disabled).toBe(false);
  });

  it('saves the config and shows the confirmation label until it expires', () => {
    vi.useFakeTimers();
    const { fixture, toasts, savedConfigs } = setup({ oidc: ENABLED_OIDC });

    button(fixture, 'Save OIDC Settings').click();
    fixture.detectChanges();

    expect(savedConfigs).toEqual([
      {
        enabled: true,
        issuerUrl: 'https://auth.example.com/',
        clientId: 'cleanuparr',
        clientSecret: 'shhh',
        scopes: 'openid email',
        authorizedSubject: 'subject-123',
        providerName: 'Authentik',
        redirectUrl: 'https://cleanuparr.example.com',
        exclusiveMode: true,
      },
    ]);
    expect(toasts).toEqual(['success:OIDC settings saved']);
    expect(button(fixture, 'Saved!').disabled).toBe(true);

    vi.advanceTimersByTime(1500);
    fixture.detectChanges();

    expect(fixture.componentInstance.oidcSaved()).toBe(false);
    expect(button(fixture, 'Save OIDC Settings').disabled).toBe(false);
  });

  it('warns before enabling OIDC with no linked account and aborts when declined', async () => {
    const { fixture, savedConfigs, confirmations } = setup({ confirmAnswer: false });

    toggle(fixture, 'Enable OIDC').click();
    fixture.detectChanges();
    await fixture.componentInstance.saveOidcConfig();
    fixture.detectChanges();

    expect(confirmations).toHaveLength(1);
    expect(confirmations[0]).toMatchObject({
      title: 'Enable OIDC without a linked account',
      confirmLabel: 'Enable anyway',
      destructive: true,
    });
    expect(savedConfigs).toEqual([]);
  });

  it('saves without prompting once an account is linked', async () => {
    const { fixture, savedConfigs, confirmations } = setup({ oidc: ENABLED_OIDC });

    await fixture.componentInstance.saveOidcConfig();
    fixture.detectChanges();

    expect(confirmations).toEqual([]);
    expect(savedConfigs).toHaveLength(1);
  });

  it('reports a rejected save', async () => {
    const { fixture, toasts } = setup({ oidc: ENABLED_OIDC, saveFails: true });

    await fixture.componentInstance.saveOidcConfig();
    fixture.detectChanges();

    expect(toasts).toEqual(['error:Invalid issuer URL']);
    expect(fixture.componentInstance.oidcSaving()).toBe(false);
    expect(fixture.componentInstance.oidcSaved()).toBe(false);
  });

  it('keeps the OIDC settings unsaved without a toast when the prompt is cancelled', () => {
    const { fixture, toasts } = setup({ oidc: ENABLED_OIDC, saveError: promptCancelledError() });

    button(fixture, 'Save OIDC Settings').click();
    fixture.detectChanges();

    expect(toasts).toEqual([]);
    expect(button(fixture, 'Save OIDC Settings').disabled).toBe(false);
    expect(fixture.nativeElement.textContent).not.toContain('Saved!');
  });

  it('clears the linking state without a toast when the prompt is cancelled', () => {
    const { fixture, toasts } = setup({ oidc: ENABLED_OIDC, linkError: promptCancelledError() });

    button(fixture, 'Re-link').click();
    fixture.detectChanges();

    expect(toasts).toEqual([]);
    expect(fixture.componentInstance.oidcLinking()).toBe(false);
  });

  it('clears the subject and exclusive mode after the unlink is confirmed', async () => {
    const { fixture, toasts, unlinkCalls } = setup({ oidc: ENABLED_OIDC });

    await fixture.componentInstance.confirmUnlinkOidc();
    fixture.detectChanges();

    expect(unlinkCalls()).toBe(1);
    expect(toasts).toEqual(['success:OIDC account unlinked']);
    expect(fixture.componentInstance.oidcAuthorizedSubject()).toBe('');
    expect(fixture.componentInstance.oidcExclusiveMode()).toBe(false);
    expect(fixture.nativeElement.querySelector('.oidc-link-section__subject')).toBeNull();
    expect(button(fixture, 'Unlink')).toBeUndefined();
  });

  it('keeps the link when the unlink confirmation is declined', async () => {
    const { fixture, unlinkCalls } = setup({ oidc: ENABLED_OIDC, confirmAnswer: false });

    await fixture.componentInstance.confirmUnlinkOidc();
    fixture.detectChanges();

    expect(unlinkCalls()).toBe(0);
    expect(fixture.componentInstance.oidcAuthorizedSubject()).toBe('subject-123');
  });

  it('drops exclusive mode when OIDC is switched off', () => {
    const { fixture } = setup({ oidc: ENABLED_OIDC });

    expect(fixture.componentInstance.oidcExclusiveMode()).toBe(true);

    toggle(fixture, 'Enable OIDC').click();
    fixture.detectChanges();

    expect(fixture.componentInstance.oidcExclusiveMode()).toBe(false);
    expect(labelledInput(fixture, 'Issuer URL')).toBeNull();
  });

  it('expands the OIDC section and reports the outcome of a link redirect', () => {
    const { fixture, toasts } = setup({ queryParams: { oidc_link: 'success' } });

    expect(toasts).toEqual(['success:OIDC account linked successfully']);
    expect(fixture.componentInstance.oidcExpanded()).toBe(true);
  });

  it('reports a failed start of the OIDC link flow', () => {
    const { fixture, toasts } = setup({ oidc: ENABLED_OIDC });

    button(fixture, 'Re-link').click();
    fixture.detectChanges();

    expect(toasts).toEqual(['error:OIDC configuration invalid']);
    expect(fixture.componentInstance.oidcLinking()).toBe(false);
  });

  it('clears the unlinking state without a toast when the prompt is cancelled', async () => {
    const { fixture, toasts } = setup({ oidc: ENABLED_OIDC, unlinkError: promptCancelledError() });

    button(fixture, 'Unlink').click();
    await fixture.whenStable();
    fixture.detectChanges();

    expect(toasts).toEqual([]);
    expect(button(fixture, 'Unlink').disabled).toBe(false);
    expect(
      fixture.nativeElement.querySelector('.oidc-link-section__subject')!.textContent!.trim(),
    ).toBe('subject-123');
  });

  it('reports a failed unlink of OIDC account', async () => {
    const { fixture, toasts } = setup({ oidc: ENABLED_OIDC, unlinkFails: true });

    await fixture.componentInstance.confirmUnlinkOidc();
    fixture.detectChanges();

    expect(toasts).toEqual(['error:Unlink failed']);
    expect(fixture.componentInstance.oidcAuthorizedSubject()).toBe('subject-123');
    expect(fixture.componentInstance.oidcUnlinking()).toBe(false);
  });

  it('reports no pending changes once the OIDC settings load', async () => {
    const { fixture, component } = setup({ oidc: ENABLED_OIDC });
    await fixture.whenStable();

    expect(component.hasPendingChanges()).toBe(false);
  });

  it('reports pending changes only for OIDC fields', async () => {
    const { fixture, component } = setup({ oidc: ENABLED_OIDC });
    await fixture.whenStable();

    type(labelledInput(fixture, 'New Username')!, 'someone-else');
    type(labelledInput(fixture, 'Current Password')!, 'my-password');
    type(fixture.nativeElement.querySelector('input[placeholder="Enter your password"]'), 'my-password');
    fixture.detectChanges();

    expect(component.hasPendingChanges()).toBe(false);

    type(labelledInput(fixture, 'Client ID')!, 'edited-client');
    fixture.detectChanges();

    expect(component.hasPendingChanges()).toBe(true);
  });

  it('clears pending changes after a successful save', async () => {
    const { fixture, component } = setup({ oidc: ENABLED_OIDC });
    await fixture.whenStable();
    type(labelledInput(fixture, 'Client ID')!, 'edited-client');
    fixture.detectChanges();
    expect(component.hasPendingChanges()).toBe(true);

    button(fixture, 'Save OIDC Settings').click();
    fixture.detectChanges();

    expect(component.hasPendingChanges()).toBe(false);
  });

  it('keeps pending changes after a failed save', async () => {
    const { fixture, component } = setup({ oidc: ENABLED_OIDC, saveFails: true });
    await fixture.whenStable();
    type(labelledInput(fixture, 'Client ID')!, 'edited-client');
    fixture.detectChanges();

    button(fixture, 'Save OIDC Settings').click();
    fixture.detectChanges();

    expect(component.hasPendingChanges()).toBe(true);
    expect(labelledInput(fixture, 'Client ID')!.value).toBe('edited-client');
  });

  it('keeps a field edited while the save is in flight', async () => {
    const { fixture, component, pendingSave } = setup({ oidc: ENABLED_OIDC, pendingSave: true });
    await fixture.whenStable();
    type(labelledInput(fixture, 'Client ID')!, 'before-save');
    fixture.detectChanges();

    button(fixture, 'Save OIDC Settings').click();
    fixture.detectChanges();
    type(labelledInput(fixture, 'Client ID')!, 'during-save');
    fixture.detectChanges();

    pendingSave.next();
    pendingSave.complete();
    await fixture.whenStable();
    fixture.detectChanges();

    expect(component.hasPendingChanges()).toBe(true);
    expect(labelledInput(fixture, 'Client ID')!.value).toBe('during-save');
  });

  it('clears pending changes after unlinking without other edits', async () => {
    const { fixture, component } = setup({ oidc: ENABLED_OIDC });
    await fixture.whenStable();

    await component.confirmUnlinkOidc();
    fixture.detectChanges();

    expect(component.hasPendingChanges()).toBe(false);
  });

  it('keeps pending changes after unlinking when another OIDC field was edited', async () => {
    const { fixture, component } = setup({ oidc: ENABLED_OIDC });
    await fixture.whenStable();
    type(labelledInput(fixture, 'Client ID')!, 'edited-client');
    fixture.detectChanges();

    await component.confirmUnlinkOidc();
    fixture.detectChanges();

    expect(component.hasPendingChanges()).toBe(true);
    expect(labelledInput(fixture, 'Client ID')!.value).toBe('edited-client');
  });

  it('keeps pending changes across an account reload', async () => {
    const { fixture, component } = setup({ oidc: ENABLED_OIDC });
    await fixture.whenStable();
    type(labelledInput(fixture, 'Client ID')!, 'edited-client');
    fixture.detectChanges();

    const card = fixture.debugElement.query(By.directive(PlexIntegrationCardComponent));
    (card.componentInstance as PlexIntegrationCardComponent).changed.emit();
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();

    expect(component.hasPendingChanges()).toBe(true);
  });

  it('stays clean across an account reload without OIDC edits', async () => {
    const { fixture, component } = setup({ oidc: ENABLED_OIDC });
    await fixture.whenStable();

    const card = fixture.debugElement.query(By.directive(PlexIntegrationCardComponent));
    (card.componentInstance as PlexIntegrationCardComponent).changed.emit();
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();

    expect(component.hasPendingChanges()).toBe(false);
  });

  it('keeps dirty OIDC state and shows no confirmation when linking is canceled', async () => {
    const { fixture, component, confirmations } = setup({
      oidc: ENABLED_OIDC,
      linkError: promptCancelledError(),
    });
    await fixture.whenStable();
    type(labelledInput(fixture, 'Client ID')!, 'edited-client');
    fixture.detectChanges();

    button(fixture, 'Re-link').click();
    fixture.detectChanges();

    expect(confirmations).toEqual([]);
    expect(component.hasPendingChanges()).toBe(true);
  });

  it('logs out after a username change without blocking on pending OIDC changes', async () => {
    const { fixture, component, logoutCalls } = setup({ oidc: { ...ENABLED_OIDC, exclusiveMode: false } });
    await fixture.whenStable();
    type(labelledInput(fixture, 'Client ID')!, 'edited-client');
    fixture.detectChanges();
    expect(component.hasPendingChanges()).toBe(true);

    type(labelledInput(fixture, 'New Username')!, 'renamed');
    type(labelledInput(fixture, 'Current Password')!, 'my-password');
    fixture.detectChanges();
    button(fixture, 'Change Username').click();
    fixture.detectChanges();

    expect(logoutCalls()).toBe(1);
    expect(component.hasPendingChanges()).toBe(false);
  });
});
