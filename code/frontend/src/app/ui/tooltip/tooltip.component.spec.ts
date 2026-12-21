import { Component } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { TooltipComponent } from './tooltip.component';

@Component({
  imports: [TooltipComponent],
  template: `<app-tooltip text="Hello" tabindex="0"><span>badge</span></app-tooltip>`,
})
class HostComponent {}

describe('TooltipComponent', () => {
  function setup() {
    const fixture = TestBed.createComponent(HostComponent);
    fixture.detectChanges();
    const host: HTMLElement = fixture.nativeElement.querySelector('app-tooltip');
    const bubble = () => host.querySelector('.tooltip-bubble') as HTMLElement;
    return { fixture, host, bubble };
  }

  it('shows the bubble on mouseenter and hides it on mouseleave', () => {
    const { fixture, host, bubble } = setup();
    expect(bubble().classList).not.toContain('tooltip-bubble--visible');

    host.dispatchEvent(new Event('mouseenter'));
    fixture.detectChanges();
    expect(bubble().classList).toContain('tooltip-bubble--visible');

    host.dispatchEvent(new Event('mouseleave'));
    fixture.detectChanges();
    expect(bubble().classList).not.toContain('tooltip-bubble--visible');
  });

  it('shows the bubble on keyboard focus and hides it on blur', () => {
    const { fixture, host, bubble } = setup();

    host.focus();
    fixture.detectChanges();
    expect(bubble().classList).toContain('tooltip-bubble--visible');
    expect(bubble().textContent).toBe('Hello');

    host.blur();
    fixture.detectChanges();
    expect(bubble().classList).not.toContain('tooltip-bubble--visible');
  });

  it('ignores focus that is not keyboard focus', () => {
    const { fixture, host, bubble } = setup();
    vi.spyOn(host, 'matches').mockReturnValue(false);

    host.focus();
    fixture.detectChanges();

    expect(bubble().classList).not.toContain('tooltip-bubble--visible');
  });

  it('stays visible while hovered after focus leaves', () => {
    const { fixture, host, bubble } = setup();

    host.dispatchEvent(new Event('mouseenter'));
    host.focus();
    host.blur();
    fixture.detectChanges();

    expect(bubble().classList).toContain('tooltip-bubble--visible');
  });

  it('stays visible while focused after the pointer leaves', () => {
    const { fixture, host, bubble } = setup();

    host.focus();
    host.dispatchEvent(new Event('mouseenter'));
    host.dispatchEvent(new Event('mouseleave'));
    fixture.detectChanges();

    expect(bubble().classList).toContain('tooltip-bubble--visible');
  });
});
