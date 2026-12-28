import { Injectable, signal } from '@angular/core';

export interface PasswordPromptOptions {
  title?: string;
  message?: string;
  error?: string | null;
}

export interface PasswordPromptState extends Required<Omit<PasswordPromptOptions, 'error'>> {
  error: string | null;
  resolve: (password: string | null) => void;
}

@Injectable({ providedIn: 'root' })
export class PasswordPromptService {
  readonly state = signal<PasswordPromptState | null>(null);

  prompt(options: PasswordPromptOptions = {}): Promise<string | null> {
    return new Promise<string | null>((resolve) => {
      const previous = this.state();
      previous?.resolve(null);
      this.state.set({
        title: options.title ?? 'Password Required',
        message: options.message ?? 'Enter your account password to continue.',
        error: options.error ?? null,
        resolve,
      });
    });
  }

  submit(password: string): void {
    const state = this.state();
    if (!state) {
      return;
    }
    this.state.set(null);
    state.resolve(password);
  }

  cancel(): void {
    const state = this.state();
    if (!state) {
      return;
    }
    this.state.set(null);
    state.resolve(null);
  }
}
