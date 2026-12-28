import { Component, ChangeDetectionStrategy, effect, inject, HostListener, signal, untracked } from '@angular/core';
import { form, FormField, required } from '@angular/forms/signals';
import { PasswordPromptService } from '@core/services/password-prompt.service';
import { registerOverlayEffect } from '@core/services/overlay-stack.service';
import { ButtonComponent } from '../button/button.component';
import { InputComponent } from '../input/input.component';
import { DialogFocusDirective } from '../dialog-focus.directive';
import { generateControlId } from '../control-id';

interface PasswordPromptFormModel {
  password: string;
}

@Component({
  selector: 'app-password-prompt-dialog',
  standalone: true,
  imports: [ButtonComponent, InputComponent, DialogFocusDirective, FormField],
  templateUrl: './password-prompt-dialog.component.html',
  styleUrl: './password-prompt-dialog.component.scss',
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class PasswordPromptDialogComponent {
  readonly prompt = inject(PasswordPromptService);
  protected readonly titleId = generateControlId('password-prompt-title');
  protected readonly messageId = generateControlId('password-prompt-message');
  private readonly model = signal<PasswordPromptFormModel>({ password: '' });
  protected readonly passwordForm = form(this.model, (p) => {
    required(p.password, { message: 'Password is required' });
  });

  private readonly isTopmostOverlay = registerOverlayEffect(this.prompt.state);

  constructor() {
    effect(() => {
      if (this.prompt.state()) {
        untracked(() => this.model.set({ password: '' }));
      }
    });
  }

  submit(): void {
    const password = this.passwordForm.password().value();
    if (!password) {
      return;
    }
    this.prompt.submit(password);
  }

  @HostListener('document:keydown.escape')
  onEscapeKey(): void {
    if (this.prompt.state() && this.isTopmostOverlay()) {
      this.prompt.cancel();
    }
  }

  onBackdropClick(event: MouseEvent): void {
    if (event.target === event.currentTarget) {
      this.prompt.cancel();
    }
  }
}
