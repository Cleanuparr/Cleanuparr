import { Component, ChangeDetectionStrategy, inject, input, linkedSignal, output, signal, DestroyRef } from '@angular/core';
import { CardComponent, ButtonComponent, SpinnerComponent } from '@ui';
import { AccountApi } from '@core/api/account.api';
import { ApiError } from '@core/interceptors/error.interceptor';
import { isPasswordPromptCancelled } from '@core/interceptors/password-required.interceptor';
import { ToastService } from '@core/services/toast.service';
import { ConfirmService } from '@core/services/confirm.service';
import { PasswordPromptService } from '@core/services/password-prompt.service';
import { pollPlexPin } from '@shared/utils/plex-pin-poller';

@Component({
  selector: 'app-plex-integration-card',
  standalone: true,
  imports: [CardComponent, ButtonComponent, SpinnerComponent],
  templateUrl: './plex-integration-card.component.html',
  styleUrl: './plex-integration-card.component.scss',
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class PlexIntegrationCardComponent {
  private readonly api = inject(AccountApi);
  private readonly toast = inject(ToastService);
  private readonly confirmService = inject(ConfirmService);
  private readonly passwordPrompt = inject(PasswordPromptService);
  private readonly destroyRef = inject(DestroyRef);

  readonly linked = input(false);
  readonly username = input('');
  readonly oidcExclusiveMode = input(false);

  // The parent reload can be slow or fail after a change
  readonly isLinked = linkedSignal(() => this.linked());
  readonly linkedUsername = linkedSignal(() => this.username());

  /** Emitted after a successful link/unlink so the parent can reload account info. */
  readonly changed = output<void>();

  readonly plexLinking = signal(false);
  readonly plexUnlinking = signal(false);

  private readonly promptOwner = {};
  private destroyed = false;

  constructor() {
    this.destroyRef.onDestroy(() => {
      this.destroyed = true;
      this.passwordPrompt.cancel(this.promptOwner);
    });
  }

  async startPlexLink(): Promise<void> {
    const password = await this.passwordPrompt.prompt({}, this.promptOwner);
    if (password === null || this.destroyed) {
      return;
    }

    // Opened within the password submit click so popup blockers allow it.
    const authWindow = window.open('', '_blank');
    this.plexLinking.set(true);
    this.api.linkPlex(password).subscribe({
      next: (result) => {
        if (this.destroyed) {
          authWindow?.close();
          return;
        }
        if (authWindow) {
          authWindow.location.href = result.authUrl;
        } else {
          window.open(result.authUrl, '_blank');
        }
        this.pollPlexLink(result.pinId, password, authWindow);
      },
      error: (err: ApiError) => {
        if (this.destroyed) {
          authWindow?.close();
          return;
        }
        authWindow?.close();
        this.toast.error(err.message);
        this.plexLinking.set(false);
      },
    });
  }

  private pollPlexLink(pinId: number, password: string, authWindow: Window | null): void {
    pollPlexPin({
      verify: () => this.api.verifyPlexLink(pinId, password),
      onCompleted: (result) => {
        this.linkedUsername.set(result.plexUsername ?? '');
        this.isLinked.set(true);
        this.plexLinking.set(false);
        this.toast.success('Plex account linked');
        this.changed.emit();
      },
      onError: (err) => {
        authWindow?.close();
        this.plexLinking.set(false);
        this.toast.error(err.message);
      },
      onTimeout: () => {
        authWindow?.close();
        this.plexLinking.set(false);
        this.toast.error('Plex linking timed out');
      },
      destroyRef: this.destroyRef,
    });
  }

  async confirmUnlinkPlex(): Promise<void> {
    const confirmed = await this.confirmService.confirm({
      title: 'Unlink Plex',
      message: 'This will remove your linked Plex account. You will no longer be able to log in with Plex.',
      confirmLabel: 'Unlink',
      destructive: true,
    });
    if (!confirmed) return;

    this.plexUnlinking.set(true);
    this.api.unlinkPlex().subscribe({
      next: () => {
        this.isLinked.set(false);
        this.toast.success('Plex account unlinked');
        this.plexUnlinking.set(false);
        this.changed.emit();
      },
      error: (err: ApiError) => {
        if (!isPasswordPromptCancelled(err)) {
          this.toast.error(err.message);
        }
        this.plexUnlinking.set(false);
      },
    });
  }
}
