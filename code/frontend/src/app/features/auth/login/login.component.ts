import { Component, ChangeDetectionStrategy, DestroyRef, inject, signal, viewChild, effect, afterNextRender, OnInit } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { ActivatedRoute, Router } from '@angular/router';
import { ButtonComponent, InputComponent, SpinnerComponent } from '@ui';
import { AuthService } from '@core/auth/auth.service';
import { ApiError } from '@core/interceptors/error.interceptor';
import { createRetryCountdown } from '@shared/utils/retry-countdown';
import { ROUTES } from '@shared/routes';

type LoginView = 'credentials' | '2fa' | 'recovery';

@Component({
  selector: 'app-login',
  standalone: true,
  imports: [FormsModule, ButtonComponent, InputComponent, SpinnerComponent],
  templateUrl: './login.component.html',
  styleUrl: './login.component.scss',
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class LoginComponent implements OnInit {
  private readonly auth = inject(AuthService);
  private readonly router = inject(Router);
  private readonly route = inject(ActivatedRoute);

  view = signal<LoginView>('credentials');
  loading = signal(false);
  error = signal('');

  // Credentials
  username = signal('');
  password = signal('');

  // 2FA
  loginToken = signal('');
  totpCode = signal('');
  recoveryCode = signal('');

  // Retry countdown
  private readonly countdown = createRetryCountdown(inject(DestroyRef));
  retryCountdown = this.countdown.seconds;

  // Plex
  plexLinked = this.auth.plexLinked;
  plexLoading = signal(false);

  // OIDC
  oidcEnabled = this.auth.oidcEnabled;
  oidcProviderName = this.auth.oidcProviderName;
  oidcExclusiveMode = this.auth.oidcExclusiveMode;
  oidcLoading = signal(false);

  // Auto-focus refs
  usernameInput = viewChild<InputComponent>('usernameInput');
  totpInput = viewChild<InputComponent>('totpInput');
  recoveryInput = viewChild<InputComponent>('recoveryInput');

  constructor() {
    // Auto-focus username input on initial render
    afterNextRender(() => {
      this.usernameInput()?.focus();
    });

    // Auto-focus on view change
    effect(() => {
      const currentView = this.view();
      if (currentView === '2fa') {
        setTimeout(() => this.totpInput()?.focus());
      } else if (currentView === 'recovery') {
        setTimeout(() => this.recoveryInput()?.focus());
      }
    });
  }

  ngOnInit(): void {
    this.auth.checkStatus().subscribe();

    const oidcError = this.route.snapshot.queryParams['oidc_error'];
    if (oidcError) {
      const messages: Record<string, string> = {
        provider_error: 'The identity provider returned an error',
        invalid_request: 'Invalid authentication request',
        authentication_failed: 'Authentication failed',
        unauthorized: 'Your account is not authorized for OIDC login',
        no_account: 'No account found',
      };
      this.error.set(messages[oidcError] || 'OIDC authentication failed');
    }
  }

  submitLogin(): void {
    this.loading.set(true);
    this.error.set('');

    this.auth.login(this.username(), this.password()).subscribe({
      next: (result) => {
        if (result.requiresTwoFactor && result.loginToken) {
          this.loginToken.set(result.loginToken);
          this.view.set('2fa');
        } else if (!result.requiresTwoFactor) {
          // 2FA not enabled — tokens already handled by AuthService
          this.router.navigate([ROUTES.dashboard]);
        }
        this.loading.set(false);
      },
      error: (err) => {
        this.error.set(err.message || 'Invalid credentials');
        this.loading.set(false);

        const retryAfter = (err as ApiError).retryAfterSeconds;
        if (retryAfter && retryAfter > 0) {
          this.countdown.start(retryAfter);
        }
      },
    });
  }

  submit2fa(): void {
    this.loading.set(true);
    this.error.set('');

    this.auth.verify2fa(this.loginToken(), this.totpCode().trim()).subscribe({
      next: () => {
        this.router.navigate([ROUTES.dashboard]);
      },
      error: (err) => {
        this.error.set(err.message || 'Invalid code');
        this.loading.set(false);

        const retryAfter = (err as ApiError).retryAfterSeconds;
        if (retryAfter && retryAfter > 0) {
          this.countdown.start(retryAfter);
        }
      },
    });
  }

  submitRecoveryCode(): void {
    this.loading.set(true);
    this.error.set('');

    this.auth.verify2fa(this.loginToken(), this.recoveryCode().trim(), true).subscribe({
      next: () => {
        this.router.navigate([ROUTES.dashboard]);
      },
      error: (err) => {
        this.error.set(err.message || 'Invalid recovery code');
        this.loading.set(false);

        const retryAfter = (err as ApiError).retryAfterSeconds;
        if (retryAfter && retryAfter > 0) {
          this.countdown.start(retryAfter);
        }
      },
    });
  }

  useRecoveryCode(): void {
    this.view.set('recovery');
    this.error.set('');
  }

  backTo2fa(): void {
    this.view.set('2fa');
    this.error.set('');
  }

  backToCredentials(): void {
    this.view.set('credentials');
    this.error.set('');
    this.loginToken.set('');
  }

  startPlexLogin(): void {
    this.plexLoading.set(true);
    this.error.set('');

    this.auth.requestPlexPin().subscribe({
      next: (result) => {
        sessionStorage.setItem('plex_login_pin_id', String(result.pinId));
        sessionStorage.setItem('plex_login_pin_token', result.pinToken);
        window.location.href = result.authUrl;
      },
      error: (err) => {
        this.error.set(err.message || 'Failed to start Plex login');
        this.plexLoading.set(false);
      },
    });
  }

  startOidcLogin(): void {
    this.oidcLoading.set(true);
    this.error.set('');

    this.auth.startOidcLogin().subscribe({
      next: (result) => {
        // Full page redirect to IdP
        window.location.href = result.authorizationUrl;
      },
      error: (err) => {
        this.error.set(err.message || 'Failed to start OIDC login');
        this.oidcLoading.set(false);
      },
    });
  }
}
