import { Component, ChangeDetectionStrategy, ElementRef, Injector, afterNextRender, inject, input, output } from '@angular/core';
import { NgIcon } from '@ng-icons/core';
import { ButtonComponent } from '@ui/button/button.component';
import type { FilterChip } from './filter-chip';

@Component({
  selector: 'app-filter-chips',
  standalone: true,
  imports: [NgIcon, ButtonComponent],
  templateUrl: './filter-chips.component.html',
  styleUrl: './filter-chips.component.scss',
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class FilterChipsComponent {
  private readonly host = inject<ElementRef<HTMLElement>>(ElementRef);
  private readonly injector = inject(Injector);

  readonly chips = input<readonly FilterChip[]>([]);
  readonly fallbackFocus = input<(() => void) | null>(null);

  readonly remove = output<string>();
  readonly clearAll = output<void>();

  onRemove(chip: FilterChip, index: number): void {
    this.remove.emit(chip.key);
    this.focusChip(index);
  }

  onClearAll(): void {
    this.clearAll.emit();
    this.focusChip(0);
  }

  // One removal can take other chips with it, so the target is known only after the render
  private focusChip(index: number): void {
    afterNextRender(() => {
      const buttons = this.host.nativeElement.querySelectorAll<HTMLButtonElement>('.filter-chip__remove');
      if (buttons.length > 0) {
        buttons[Math.min(index, buttons.length - 1)].focus();
      } else {
        this.fallbackFocus()?.();
      }
    }, { injector: this.injector });
  }
}
