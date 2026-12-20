import { Component, signal } from '@angular/core';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { Tab, TabsComponent } from './tabs.component';

const TABS: Tab[] = [
  { id: 'a', label: 'A' },
  { id: 'b', label: 'B', disabled: true },
  { id: 'c', label: 'C' },
];

@Component({
  imports: [TabsComponent],
  template: `<app-tabs [tabs]="tabs" [(activeTab)]="active" />`,
})
class HostComponent {
  readonly tabs = TABS;
  readonly active = signal('a');
}

describe('TabsComponent', () => {
  let fixture: ComponentFixture<HostComponent>;

  beforeEach(() => {
    fixture = TestBed.createComponent(HostComponent);
    document.body.appendChild(fixture.nativeElement);
    fixture.detectChanges();
  });

  afterEach(() => {
    fixture.nativeElement.remove();
  });

  function tabs(): HTMLButtonElement[] {
    return Array.from(fixture.nativeElement.querySelectorAll('[role="tab"]'));
  }

  function press(key: string): void {
    tabs().find((t) => t.tabIndex === 0)!.dispatchEvent(new KeyboardEvent('keydown', { key, bubbles: true, cancelable: true }));
    fixture.detectChanges();
  }

  it('puts only the active tab in the Tab order', () => {
    expect(tabs().map((t) => t.tabIndex)).toEqual([0, -1, -1]);
  });

  it('moves to the next enabled tab on ArrowRight and focuses it', () => {
    press('ArrowRight');

    expect(fixture.componentInstance.active()).toBe('c');
    expect(document.activeElement).toBe(tabs()[2]);
  });

  it('wraps around on ArrowLeft', () => {
    press('ArrowLeft');

    expect(fixture.componentInstance.active()).toBe('c');
  });

  it('jumps to the ends with Home and End', () => {
    press('End');
    expect(fixture.componentInstance.active()).toBe('c');

    press('Home');
    expect(fixture.componentInstance.active()).toBe('a');
  });

  it('keeps a tab in the Tab order when the active id matches nothing', () => {
    fixture.componentInstance.active.set('');
    fixture.detectChanges();

    expect(tabs().map((t) => t.tabIndex)).toEqual([0, -1, -1]);
  });

  it('ignores unhandled keys without preventing default', () => {
    const event = new KeyboardEvent('keydown', { key: 'x', bubbles: true, cancelable: true });
    tabs()[0].dispatchEvent(event);
    fixture.detectChanges();

    expect(event.defaultPrevented).toBe(false);
    expect(fixture.componentInstance.active()).toBe('a');
  });
});
