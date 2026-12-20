import { afterNextRender, Directive, ElementRef, inject, input, OnDestroy } from '@angular/core';
import { CdkTrapFocus } from '@angular/cdk/a11y';

const FOCUSABLE = [
  'input:not([type="hidden"]):not(:disabled)',
  'select:not(:disabled)',
  'textarea:not(:disabled)',
  'button:not(:disabled)',
  '[tabindex]:not([tabindex="-1"])',
].join(', ');

/**
 * Keeps keyboard focus inside a dialog panel, moves it in on open and puts it back on close.
 * On touch screens the panel itself takes focus so the on-screen keyboard stays down.
 */
@Directive({
  selector: '[appDialogFocus]',
  hostDirectives: [{ directive: CdkTrapFocus, inputs: [] }],
  host: { tabindex: '-1' },
})
export class DialogFocusDirective implements OnDestroy {
  /** Selector of the region whose first control receives focus; the panel is used when it has none. */
  appDialogFocus = input<string>('');

  private readonly host = inject<ElementRef<HTMLElement>>(ElementRef).nativeElement;
  private readonly previousFocus = document.activeElement instanceof HTMLElement ? document.activeElement : null;

  constructor() {
    afterNextRender(() => this.focusInitial());
  }

  ngOnDestroy(): void {
    if (this.previousFocus && document.body.contains(this.previousFocus)) {
      this.previousFocus.focus();
    }
  }

  private focusInitial(): void {
    const region = this.appDialogFocus() ? this.host.querySelector<HTMLElement>(this.appDialogFocus()) : this.host;
    const target = window.matchMedia?.('(pointer: coarse)').matches
      ? null
      : region?.querySelector<HTMLElement>(FOCUSABLE);
    (target ?? this.host).focus();
  }
}
