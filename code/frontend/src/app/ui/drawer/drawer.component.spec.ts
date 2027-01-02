import { Component, signal } from '@angular/core';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { DrawerComponent } from './drawer.component';

@Component({
  imports: [DrawerComponent],
  template: `
    <button class="opener">Open</button>
    <app-drawer [(visible)]="visible">
      @if (withControl()) {
        <input class="inside" />
      } @else {
        <p class="plain">No controls in here</p>
      }
    </app-drawer>
  `,
})
class HostComponent {
  readonly visible = signal(false);
  readonly withControl = signal(false);
}

describe('DrawerComponent', () => {
  let fixture: ComponentFixture<HostComponent>;

  beforeEach(() => {
    fixture = TestBed.createComponent(HostComponent);
    document.body.appendChild(fixture.nativeElement);
    fixture.detectChanges();
  });

  afterEach(() => {
    fixture.nativeElement.remove();
    document.body.querySelectorAll('.cdk-overlay-container').forEach((el) => el.replaceChildren());
  });

  async function openDrawer(): Promise<HTMLButtonElement> {
    const opener: HTMLButtonElement = fixture.nativeElement.querySelector('.opener');
    opener.focus();
    fixture.componentInstance.visible.set(true);
    fixture.detectChanges();
    await Promise.resolve();
    await fixture.whenStable();
    fixture.detectChanges();
    return opener;
  }

  it('moves focus inside the drawer when its body has no focusable control', async () => {
    await openDrawer();

    const drawer = document.body.querySelector('.drawer') as HTMLElement;
    expect(drawer).not.toBeNull();
    expect(drawer.contains(document.activeElement)).toBe(true);
  });

  it('control: focuses the first control in the drawer body when there is one', async () => {
    fixture.componentInstance.withControl.set(true);
    fixture.detectChanges();

    await openDrawer();

    expect(document.activeElement).toBe(document.body.querySelector('.inside'));
  });

  it('control: returns focus to the opener when the drawer closes', async () => {
    const opener = await openDrawer();

    fixture.componentInstance.visible.set(false);
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();

    expect(document.activeElement).toBe(opener);
  });
});
