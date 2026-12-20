import { Component, signal } from '@angular/core';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { DialogFocusDirective } from './dialog-focus.directive';

@Component({
  imports: [DialogFocusDirective],
  template: `
    @if (open()) {
      <div class="panel" [appDialogFocus]="region()">
        @if (withControls()) {
          <input id="disabled" [disabled]="true" />
          <input id="first" [disabled]="allDisabled()" />
          <div class="footer"><button id="footer-btn" type="button" [disabled]="allDisabled()">OK</button></div>
        }
      </div>
    }
  `,
})
class HostComponent {
  readonly open = signal(true);
  readonly region = signal('');
  readonly withControls = signal(true);
  readonly allDisabled = signal(false);
}

describe('DialogFocusDirective', () => {
  let outside: HTMLButtonElement;
  let mounted: HTMLElement | null = null;

  function stubPointer(coarse: boolean): void {
    vi.stubGlobal('matchMedia', () => ({ matches: coarse }));
  }

  async function setup(configure: (host: HostComponent) => void = () => undefined): Promise<ComponentFixture<HostComponent>> {
    const fixture = TestBed.createComponent(HostComponent);
    configure(fixture.componentInstance);
    mounted = fixture.nativeElement;
    document.body.appendChild(fixture.nativeElement);
    fixture.detectChanges();
    await fixture.whenStable();
    return fixture;
  }

  function panel(fixture: ComponentFixture<HostComponent>): HTMLElement {
    return fixture.nativeElement.querySelector('.panel');
  }

  beforeEach(() => {
    stubPointer(false);
    outside = document.createElement('button');
    document.body.appendChild(outside);
    outside.focus();
  });

  afterEach(() => {
    vi.unstubAllGlobals();
    outside.remove();
    mounted?.remove();
    mounted = null;
  });

  it('skips disabled controls when moving focus in', async () => {
    await setup();

    expect(document.activeElement?.id).toBe('first');
  });

  it('focuses the panel when every control is disabled', async () => {
    const fixture = await setup((host) => host.allDisabled.set(true));

    expect(document.activeElement).toBe(panel(fixture));
  });

  it('focuses the first control inside the named region', async () => {
    await setup((host) => host.region.set('.footer'));

    expect(document.activeElement?.id).toBe('footer-btn');
  });

  it('focuses the panel when it has no controls', async () => {
    const fixture = await setup((host) => host.withControls.set(false));

    expect(document.activeElement).toBe(panel(fixture));
  });

  it('focuses the panel on touch screens', async () => {
    stubPointer(true);
    const fixture = await setup();

    expect(document.activeElement).toBe(panel(fixture));
  });

  it('puts focus back where it was on close', async () => {
    const fixture = await setup();
    fixture.componentInstance.open.set(false);
    fixture.detectChanges();

    expect(document.activeElement).toBe(outside);
  });

  it('does not refocus a previous element that left the DOM before close', async () => {
    const fixture = await setup();
    outside.remove();
    fixture.componentInstance.open.set(false);
    fixture.detectChanges();

    expect(document.activeElement).not.toBe(outside);
  });
});
