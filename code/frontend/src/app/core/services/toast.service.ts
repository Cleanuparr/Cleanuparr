import { Injectable, signal, computed, untracked } from '@angular/core';

export type ToastSeverity = 'success' | 'error' | 'warning' | 'info';

export interface Toast {
  id: number;
  severity: ToastSeverity;
  message: string;
  /** Milliseconds on screen; 0 keeps the toast until the user dismisses it. */
  duration: number;
}

const DEFAULT_DURATION = 4000;
const DEDUP_WINDOW = 300;
const EXIT_ANIMATION = 300;

@Injectable({ providedIn: 'root' })
export class ToastService {
  private nextId = 0;
  private lastMessage = '';
  private lastMessageTime = 0;

  private readonly _toasts = signal<Toast[]>([]);
  readonly toasts = this._toasts.asReadonly();
  readonly hasToasts = computed(() => this._toasts().length > 0);

  private readonly _dismissing = signal<ReadonlySet<number>>(new Set());
  readonly dismissing = this._dismissing.asReadonly();

  show(severity: ToastSeverity, message: string, duration = DEFAULT_DURATION): void {
    // Deduplicate rapid-fire same messages
    const now = Date.now();
    if (message === this.lastMessage && now - this.lastMessageTime < DEDUP_WINDOW) {
      return;
    }
    this.lastMessage = message;
    this.lastMessageTime = now;

    // A sticky toast never expires, so an identical repeat would only pile up
    // Untracked: an effect calling show() must not re-run when its toast is dismissed
    const dismissing = untracked(() => this._dismissing());
    if (
      duration === 0 &&
      untracked(() => this._toasts()).some(
        (t) => t.severity === severity && t.message === message && !dismissing.has(t.id),
      )
    ) {
      return;
    }

    const id = this.nextId++;
    const toast: Toast = { id, severity, message, duration };

    this._toasts.update((toasts) => [...toasts, toast]);

    if (duration > 0) {
      setTimeout(() => this.dismiss(id), duration);
    }
  }

  success(message: string): void {
    this.show('success', message);
  }

  error(message: string): void {
    this.show('error', message, 0);
  }

  warning(message: string): void {
    this.show('warning', message, 5000);
  }

  info(message: string): void {
    this.show('info', message);
  }

  /** Plays the exit animation, then removes the toast. */
  beginDismiss(id: number): void {
    this._dismissing.update((ids) => new Set(ids).add(id));
    setTimeout(() => this.dismiss(id), EXIT_ANIMATION);
  }

  dismiss(id: number): void {
    this._toasts.update((toasts) => toasts.filter((t) => t.id !== id));
    if (this._dismissing().has(id)) {
      this._dismissing.update((ids) => {
        const next = new Set(ids);
        next.delete(id);
        return next;
      });
    }
  }

  clear(): void {
    this._toasts.set([]);
    this._dismissing.set(new Set());
  }
}
