import { Component, ChangeDetectionStrategy, input, model, computed, inject, ElementRef } from '@angular/core';

export interface Tab {
  id: string;
  label: string;
  disabled?: boolean;
}

@Component({
  selector: 'app-tabs',
  standalone: true,
  templateUrl: './tabs.component.html',
  styleUrl: './tabs.component.scss',
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class TabsComponent {
  private readonly host = inject<ElementRef<HTMLElement>>(ElementRef);

  tabs = input<Tab[]>([]);
  activeTab = model<string>('');

  /** The one tab in the Tab order; falls back to the first enabled tab when nothing is active. */
  protected readonly tabStopId = computed(() => {
    const tabs = this.tabs();
    const active = tabs.find((t) => t.id === this.activeTab() && !t.disabled);
    return (active ?? tabs.find((t) => !t.disabled))?.id;
  });

  selectTab(tab: Tab): void {
    if (!tab.disabled) {
      this.activeTab.set(tab.id);
    }
  }

  onKeydown(event: KeyboardEvent): void {
    const enabled = this.tabs().filter((t) => !t.disabled);
    const current = enabled.findIndex((t) => t.id === this.tabStopId());
    let next: number;
    switch (event.key) {
      case 'ArrowRight':
        next = (current + 1) % enabled.length;
        break;
      case 'ArrowLeft':
        next = (current - 1 + enabled.length) % enabled.length;
        break;
      case 'Home':
        next = 0;
        break;
      case 'End':
        next = enabled.length - 1;
        break;
      default:
        return;
    }
    event.preventDefault();
    this.selectTab(enabled[next]);
    const buttons = this.host.nativeElement.querySelectorAll<HTMLElement>('[role="tab"]:not(:disabled)');
    buttons[next]?.focus();
  }
}
