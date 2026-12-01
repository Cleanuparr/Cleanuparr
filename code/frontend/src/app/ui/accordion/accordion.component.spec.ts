import { Component, signal } from '@angular/core';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { AccordionComponent } from './accordion.component';

@Component({
  imports: [AccordionComponent],
  template: `<app-accordion header="Rules" [(expanded)]="expanded"><p>Body</p></app-accordion>`,
})
class HostComponent {
  readonly expanded = signal(false);
}

describe('AccordionComponent', () => {
  let fixture: ComponentFixture<HostComponent>;

  beforeEach(() => {
    fixture = TestBed.createComponent(HostComponent);
    fixture.detectChanges();
  });

  function header(): HTMLButtonElement {
    return fixture.nativeElement.querySelector('.accordion__header');
  }

  it('reports collapsed state on the header', () => {
    expect(header().getAttribute('aria-expanded')).toBe('false');
    expect(fixture.nativeElement.querySelector('.accordion__content')).toBeNull();
  });

  it('reports expanded state and points the header at the content', () => {
    header().click();
    fixture.detectChanges();

    const content: HTMLElement = fixture.nativeElement.querySelector('.accordion__content');
    expect(header().getAttribute('aria-expanded')).toBe('true');
    expect(header().getAttribute('aria-controls')).toBe(content.id);
  });
});
