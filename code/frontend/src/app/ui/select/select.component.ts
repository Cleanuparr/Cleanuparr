import { Component, ChangeDetectionStrategy, input, model, signal, computed, ElementRef, inject, HostListener } from '@angular/core';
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

  private readonly el = inject(ElementRef);
  private cardEl: HTMLElement | null = null;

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

  toggleDropdown(): void {
    if (!this.effectiveDisabled()) {
      if (this.isOpen()) {
        this.close();
      } else {
        this.isOpen.set(true);
        this.elevateCard();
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
    if (event.key === 'Escape') {
      this.close();
    } else if (event.key === 'Enter' || event.key === ' ') {
      event.preventDefault();
      this.toggleDropdown();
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
    this.restoreCard();
  }

  private elevateCard(): void {
    this.cardEl = this.el.nativeElement.closest('app-card, app-accordion');
    if (this.cardEl) {
      this.cardEl.style.zIndex = '10';
    }
  }

  private restoreCard(): void {
    if (this.cardEl) {
      this.cardEl.style.zIndex = '';
      this.cardEl = null;
    }
  }
}
