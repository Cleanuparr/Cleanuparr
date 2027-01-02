import { TestBed } from '@angular/core/testing';
import { ToggleComponent } from './toggle.component';

describe('ToggleComponent', () => {
  function create(inputs: { label?: string; ariaLabel?: string } = {}) {
    const fixture = TestBed.createComponent(ToggleComponent);
    if (inputs.label !== undefined) {
      fixture.componentRef.setInput('label', inputs.label);
    }
    if (inputs.ariaLabel !== undefined) {
      fixture.componentRef.setInput('ariaLabel', inputs.ariaLabel);
    }
    fixture.detectChanges();
    return fixture;
  }

  it('names a switch without a visible label through ariaLabel', () => {
    const fixture = create({ ariaLabel: 'Sonarr' });

    const track: HTMLButtonElement = fixture.nativeElement.querySelector('button[role="switch"]');
    expect(track.getAttribute('aria-label')).toBe('Sonarr');
    expect(fixture.nativeElement.querySelector('.toggle__label')).toBeNull();
  });

  it('control: keeps the visible label and uses it for the accessible name', () => {
    const fixture = create({ label: 'Enabled' });

    const track: HTMLButtonElement = fixture.nativeElement.querySelector('button[role="switch"]');
    expect(track.getAttribute('aria-label')).toBe('Enabled');
    expect(fixture.nativeElement.querySelector('.toggle__label')?.textContent?.trim()).toBe('Enabled');
  });
});
