import { Component, signal } from '@angular/core';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { RowToggleDirective } from './row-toggle.directive';

@Component({
  imports: [RowToggleDirective],
  template: `
    <div
      class="row"
      role="button"
      tabindex="0"
      appRowToggle
      [expandable]="expandable()"
      (rowToggle)="toggles = toggles + 1"
    >
      <span class="label">Row</span>
      <button class="action" type="button" (click)="actionClicks = actionClicks + 1">Copy</button>
    </div>
  `,
})
class HostComponent {
  readonly expandable = signal(true);
  toggles = 0;
  actionClicks = 0;
}

describe('RowToggleDirective', () => {
  let fixture: ComponentFixture<HostComponent>;

  beforeEach(() => {
    fixture = TestBed.createComponent(HostComponent);
    fixture.detectChanges();
  });

  function row(): HTMLElement {
    return fixture.nativeElement.querySelector('.row') as HTMLElement;
  }

  function button(): HTMLButtonElement {
    return fixture.nativeElement.querySelector('.action') as HTMLButtonElement;
  }

  function press(target: HTMLElement, key: string, repeat = false): KeyboardEvent {
    const event = new KeyboardEvent('keydown', { key, repeat, bubbles: true, cancelable: true });
    target.dispatchEvent(event);
    fixture.detectChanges();
    return event;
  }

  it('toggles once on Enter and ignores repeats', () => {
    press(row(), 'Enter');
    expect(fixture.componentInstance.toggles).toBe(1);

    press(row(), 'Enter', true);
    expect(fixture.componentInstance.toggles).toBe(1);
  });

  it('prevents the default on Space, also on held repeats, and toggles once', () => {
    const opened = press(row(), ' ');
    expect(opened.defaultPrevented).toBe(true);
    expect(fixture.componentInstance.toggles).toBe(1);

    const held = press(row(), ' ', true);
    expect(held.defaultPrevented).toBe(true);
    expect(fixture.componentInstance.toggles).toBe(1);
  });

  it('ignores keys other than Enter and Space', () => {
    const event = press(row(), 'ArrowDown');

    expect(event.defaultPrevented).toBe(false);
    expect(fixture.componentInstance.toggles).toBe(0);
  });

  it('leaves Space and Enter with a modifier key to the browser', () => {
    for (const key of [' ', 'Enter']) {
      for (const modifier of ['shiftKey', 'ctrlKey', 'altKey', 'metaKey']) {
        const event = new KeyboardEvent('keydown', { key, [modifier]: true, bubbles: true, cancelable: true });
        row().dispatchEvent(event);
        expect(event.defaultPrevented).toBe(false);
      }
    }
    expect(fixture.componentInstance.toggles).toBe(0);
  });

  it('control: leaves a row that cannot expand with the browser default', () => {
    fixture.componentInstance.expandable.set(false);
    fixture.detectChanges();

    for (const key of [' ', 'Enter']) {
      const event = press(row(), key);
      expect(event.defaultPrevented).toBe(false);
    }
    expect(fixture.componentInstance.toggles).toBe(0);
  });

  it('control: leaves Space and Enter on a button inside the row untouched', () => {
    for (const key of [' ', 'Enter']) {
      const event = press(button(), key);
      expect(event.defaultPrevented).toBe(false);
    }
    expect(fixture.componentInstance.toggles).toBe(0);

    button().click();
    fixture.detectChanges();
    expect(fixture.componentInstance.actionClicks).toBe(1);
    expect(fixture.componentInstance.toggles).toBe(0);
  });
});
