import { Component, ChangeDetectionStrategy, inject, HostListener } from '@angular/core';
import { ConfirmService } from '@core/services/confirm.service';
import { registerOverlayEffect } from '@core/services/overlay-stack.service';
import { ButtonComponent } from '../button/button.component';
import { DialogFocusDirective } from '../dialog-focus.directive';
import { generateControlId } from '../control-id';

@Component({
  selector: 'app-confirm-dialog',
  standalone: true,
  imports: [ButtonComponent, DialogFocusDirective],
  templateUrl: './confirm-dialog.component.html',
  styleUrl: './confirm-dialog.component.scss',
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class ConfirmDialogComponent {
  readonly confirm = inject(ConfirmService);
  protected readonly titleId = generateControlId('confirm-title');
  protected readonly messageId = generateControlId('confirm-message');

  private readonly isTopmostOverlay = registerOverlayEffect(this.confirm.state);

  @HostListener('document:keydown.escape')
  onEscapeKey(): void {
    if (this.confirm.state() && this.isTopmostOverlay()) {
      this.confirm.cancel();
    }
  }

  onBackdropClick(event: MouseEvent): void {
    if (event.target === event.currentTarget) {
      this.confirm.cancel();
    }
  }
}
