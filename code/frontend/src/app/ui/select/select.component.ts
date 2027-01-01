import { Component, ChangeDetectionStrategy, input, model, signal, computed, effect, untracked, ElementRef, inject, HostListener } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { NgIcon } from '@ng-icons/core';
import { DocumentationService } from '@core/services/documentation.service';
import { NewBadgeComponent } from '@ui/new-badge/new-badge.component';
import { generateControlId } from '@ui/control-id';
import { effectiveDisabled as computeEffectiveDisabled } from '@ui/effective-disabled';

export interface SelectOption {
  label: string;
  value: unknown;
  disabled?: boolean;
}

@Component({
  selector: 'app-select',
  standalone: true,
  imports: [FormsModule, NgIcon, NewBadgeComponent],
  templateUrl: './select.component.html',
  styleUrl: './select.component.scss',
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class SelectComponent {
  private readonly docs = inject(DocumentationService);

  protected readonly controlId = generateControlId('app-select');
  protected readonly listboxId = `${this.controlId}-listbox`;
  protected readonly messageId = `${this.controlId}-message`;

  label = input<string>();
  featureId = input<string>();
  placeholder = input('Select...');
  options = input<SelectOption[]>([]);
  disabled = input(false);
  forceDisabled = input(false);
  error = input<string>();
  hint = input<string>();
  helpKey = input<string>();
  placement = input<'bottom' | 'top'>('bottom');
  value = model<unknown>(null);

  readonly effectiveDisabled = computeEffectiveDisabled(this.disabled, this.forceDisabled);

  readonly hasValue = computed(() => this.value() != null);

  readonly isOpen = signal(false);
  readonly activeIndex = signal(-1);

  private typeahead = '';
  private typeaheadTimer: ReturnType<typeof setTimeout> | undefined;

  private readonly el = inject(ElementRef);

  constructor() {
    // Live option lists can shrink while open; keep the active option pointing at a real one.
    effect(() => {
      const count = this.options().length;
      if (untracked(() => this.isOpen() && this.activeIndex() >= count)) {
        this.activeIndex.set(this.step(count, -1));
      }
    });
  }

  @HostListener('document:click', ['$event'])
  onDocumentClick(event: MouseEvent): void {
    if (!this.el.nativeElement.contains(event.target)) {
      this.close();
    }
  }

  get selectedLabel(): string {
    const option = this.options().find((o) => o.value === this.value());
    return option?.label ?? '';
  }

  protected optionId(index: number): string {
    return `${this.listboxId}-option-${index}`;
  }

  toggleDropdown(): void {
    if (this.isOpen()) {
      this.close();
    } else {
      this.open();
    }
  }

  private open(): void {
    if (this.effectiveDisabled() || this.isOpen()) {
      return;
    }
    this.isOpen.set(true);
    // Safari does not focus a clicked button, and the keys are handled there
    this.el.nativeElement.querySelector('.select-trigger')?.focus();
    const selected = this.options().findIndex((o) => o.value === this.value() && !o.disabled);
    this.setActive(selected >= 0 ? selected : this.step(-1, 1));
  }

  /** Index of the next enabled option from `from` in direction `dir`, or -1 when there is none. */
  private step(from: number, dir: 1 | -1): number {
    const options = this.options();
    for (let i = from + dir; i >= 0 && i < options.length; i += dir) {
      if (!options[i].disabled) {
        return i;
      }
    }
    return -1;
  }

  private setActive(index: number): void {
    if (index < 0) {
      return;
    }
    this.activeIndex.set(index);
    queueMicrotask(() => {
      document.getElementById(this.optionId(index))?.scrollIntoView?.({ block: 'nearest' });
    });
  }

  private matchTypeahead(key: string): void {
    this.typeahead += key.toLowerCase();
    clearTimeout(this.typeaheadTimer);
    this.typeaheadTimer = setTimeout(() => (this.typeahead = ''), 500);

    const options = this.options();
    const start = this.typeahead.length === 1 ? this.activeIndex() + 1 : Math.max(this.activeIndex(), 0);
    for (let n = 0; n < options.length; n++) {
      const i = (start + n) % options.length;
      if (!options[i].disabled && options[i].label.toLowerCase().startsWith(this.typeahead)) {
        this.open();
        this.setActive(i);
        return;
      }
    }
  }

  selectOption(option: SelectOption): void {
    if (!option.disabled) {
      this.value.set(option.value);
      this.close();
    }
  }

  onKeydown(event: KeyboardEvent): void {
    switch (event.key) {
      case 'Escape':
        this.onEscapeKey(event);
        break;
      case 'Tab':
        this.close();
        break;
      case 'ArrowDown':
      case 'ArrowUp':
        this.onArrowKey(event);
        break;
      case 'Home':
      case 'End':
        this.onEdgeKey(event);
        break;
      case 'Enter':
      case ' ':
        this.onActivateKey(event);
        break;
      default:
        this.onCharacterKey(event);
    }
  }

  private onEscapeKey(event: KeyboardEvent): void {
    if (this.isOpen()) {
      event.preventDefault();
      // The window around the select closes on Escape too
      event.stopPropagation();
      this.close();
    }
  }

  private onArrowKey(event: KeyboardEvent): void {
    event.preventDefault();
    if (!this.isOpen()) {
      this.open();
      return;
    }
    this.setActive(this.step(this.activeIndex(), event.key === 'ArrowDown' ? 1 : -1));
  }

  private onEdgeKey(event: KeyboardEvent): void {
    if (!this.isOpen()) {
      return;
    }
    event.preventDefault();
    this.setActive(event.key === 'Home' ? this.step(-1, 1) : this.step(this.options().length, -1));
  }

  private onActivateKey(event: KeyboardEvent): void {
    event.preventDefault();
    const option = this.options()[this.activeIndex()];
    if (this.isOpen() && option) {
      this.selectOption(option);
    } else {
      this.toggleDropdown();
    }
  }

  private onCharacterKey(event: KeyboardEvent): void {
    if (event.key.length === 1 && !event.ctrlKey && !event.metaKey && !event.altKey) {
      this.matchTypeahead(event.key);
    }
  }

  onHelpClick(event: Event): void {
    event.preventDefault();
    event.stopPropagation();
    const key = this.helpKey();
    if (key) {
      const [section, field] = key.split(':');
      this.docs.openFieldDocumentation(section, field);
    }
  }

  private close(): void {
    this.isOpen.set(false);
    this.activeIndex.set(-1);
  }
}
