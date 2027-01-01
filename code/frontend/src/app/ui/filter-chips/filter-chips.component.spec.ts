import { Component, ElementRef, signal, viewChild } from '@angular/core';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import type { FilterChip } from './filter-chip';
import { FilterChipsComponent } from './filter-chips.component';

const CHIPS: FilterChip[] = [
  { key: 'instanceId', name: 'Instance', value: 'Beta' },
  { key: 'statuses', name: 'Status', value: 'Completed, Failed' },
  { key: 'searchType', name: 'Search type', value: 'Replacement' },
];

@Component({
  imports: [FilterChipsComponent],
  template: `
    <app-filter-chips
      [chips]="chips()"
      [fallbackFocus]="focusFallback"
      (remove)="onRemove($event)"
      (clearAll)="onClearAll()"
    />
    <button #fallbackButton type="button">Filters</button>
  `,
})
class HostComponent {
  readonly chips = signal<FilterChip[]>(CHIPS);
  readonly fallbackButton = viewChild<ElementRef<HTMLButtonElement>>('fallbackButton');
  readonly removed: string[] = [];
  removedTogether: string[] = [];
  clearAllCount = 0;

  readonly focusFallback = (): void => {
    this.fallbackButton()?.nativeElement.focus();
  };

  onRemove(key: string): void {
    this.removed.push(key);
    this.chips.update((chips) => chips.filter((chip) => chip.key !== key && !this.removedTogether.includes(chip.key)));
  }

  onClearAll(): void {
    this.clearAllCount++;
    this.chips.set([]);
  }
}

describe('FilterChipsComponent', () => {
  let fixture: ComponentFixture<HostComponent>;

  afterEach(() => {
    fixture.nativeElement.remove();
  });

  function setup(chips: FilterChip[] = CHIPS): ComponentFixture<HostComponent> {
    fixture = TestBed.createComponent(HostComponent);
    fixture.componentInstance.chips.set(chips);
    document.body.appendChild(fixture.nativeElement);
    fixture.detectChanges();
    return fixture;
  }

  function removeButtons(): HTMLButtonElement[] {
    return Array.from(fixture.nativeElement.querySelectorAll('.filter-chip__remove'));
  }

  it('renders nothing while no filter is active', () => {
    setup([]);

    expect(fixture.nativeElement.querySelector('.filter-chips')).toBeNull();
  });

  it('renders a named list with the chip labels, values and remove button names', () => {
    setup();

    const list: HTMLElement = fixture.nativeElement.querySelector('.filter-chips');
    expect(list.tagName).toBe('UL');
    expect(list.getAttribute('aria-label')).toBe('Active filters');

    const chips = Array.from(fixture.nativeElement.querySelectorAll('.filter-chip') as NodeListOf<HTMLElement>);
    expect(chips.map((chip) => chip.querySelector('.filter-chip__name')!.textContent!.trim().replace(/:$/, ''))).toEqual([
      'Instance',
      'Status',
      'Search type',
    ]);
    expect(chips.map((chip) => chip.querySelector('.filter-chip__value')!.textContent!.trim())).toEqual([
      'Beta',
      'Completed, Failed',
      'Replacement',
    ]);
    expect(chips.map((chip) => chip.querySelector('button')!.getAttribute('aria-label'))).toEqual([
      'Remove filter: Instance, Beta',
      'Remove filter: Status, Completed, Failed',
      'Remove filter: Search type, Replacement',
    ]);
  });

  it('moves focus to the next chip after removing one in the middle', () => {
    setup();

    removeButtons()[1].click();
    fixture.detectChanges();

    const remaining = removeButtons();
    expect(document.activeElement).toBe(remaining[1]);
    expect(fixture.componentInstance.removed).toEqual(['statuses']);
  });

  it('moves focus to the previous chip after removing the last one', () => {
    setup();

    removeButtons()[2].click();
    fixture.detectChanges();

    const remaining = removeButtons();
    expect(document.activeElement).toBe(remaining[1]);
    expect(fixture.componentInstance.removed).toEqual(['searchType']);
  });

  it('moves focus to the fallback after removing the only chip', () => {
    setup([CHIPS[0]]);

    removeButtons()[0].click();
    fixture.detectChanges();

    expect(document.activeElement).toBe(fixture.componentInstance.fallbackButton()?.nativeElement);
    expect(fixture.componentInstance.removed).toEqual(['instanceId']);
    expect(fixture.nativeElement.querySelector('.filter-chips')).toBeNull();
  });

  it('moves focus to a chip that is still there when a removal takes the next chip with it', () => {
    setup();
    fixture.componentInstance.removedTogether = ['statuses'];

    removeButtons()[0].click();
    fixture.detectChanges();

    const remaining = removeButtons();
    expect(remaining).toHaveLength(1);
    expect(document.activeElement).toBe(remaining[0]);
  });

  it('emits clearAll and moves focus to the fallback when Clear all is clicked', () => {
    setup();

    const clear: HTMLButtonElement = fixture.nativeElement.querySelector('.filter-chips__clear button');
    expect(clear.textContent!.trim()).toBe('Clear all');
    clear.click();
    fixture.detectChanges();

    expect(document.activeElement).toBe(fixture.componentInstance.fallbackButton()?.nativeElement);
    expect(fixture.componentInstance.clearAllCount).toBe(1);
    expect(fixture.componentInstance.removed).toEqual([]);
  });
});
