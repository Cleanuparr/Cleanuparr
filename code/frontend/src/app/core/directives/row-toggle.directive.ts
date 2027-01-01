import { Directive, HostListener, input, output } from '@angular/core';

const INTERACTIVE_TARGETS = 'button, a, input, select, textarea, [contenteditable="true"]';

/**
 * Toggles an expandable row on Enter and Space without scrolling the page or handling key repeats.
 * Rows marked as not expandable keep the browser default.
 */
@Directive({
  selector: '[appRowToggle]',
  standalone: true,
})
export class RowToggleDirective {
  readonly expandable = input(true);
  readonly rowToggle = output<void>();

  @HostListener('keydown', ['$event'])
  onKeydown(event: KeyboardEvent): void {
    if (!this.expandable() || event.shiftKey || event.ctrlKey || event.altKey || event.metaKey) {
      return;
    }
    const isSpace = event.key === ' ' || event.key === 'Spacebar';
    const isEnter = event.key === 'Enter';
    if (!isSpace && !isEnter) {
      return;
    }
    if (event.target instanceof Element && event.target.closest(INTERACTIVE_TARGETS)) {
      return;
    }
    if (isSpace) {
      event.preventDefault();
    }
    if (event.repeat) {
      return;
    }
    this.rowToggle.emit();
  }
}
