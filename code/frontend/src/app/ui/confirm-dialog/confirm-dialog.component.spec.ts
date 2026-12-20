import { ComponentFixture, TestBed } from '@angular/core/testing';
import { ConfirmService } from '@core/services/confirm.service';
import { ConfirmDialogComponent } from './confirm-dialog.component';

describe('ConfirmDialogComponent', () => {
  let fixture: ComponentFixture<ConfirmDialogComponent>;
  let confirm: ConfirmService;

  beforeEach(() => {
    fixture = TestBed.createComponent(ConfirmDialogComponent);
    document.body.appendChild(fixture.nativeElement);
    confirm = TestBed.inject(ConfirmService);
    fixture.detectChanges();
  });

  afterEach(() => {
    fixture.nativeElement.remove();
  });

  it('focuses Cancel first so a stray Enter cannot confirm a destructive action', async () => {
    void confirm.confirm({ title: 'Delete', message: 'Really?', destructive: true });
    fixture.detectChanges();
    await fixture.whenStable();

    const buttons: HTMLButtonElement[] = Array.from(fixture.nativeElement.querySelectorAll('.confirm__footer button'));
    expect(document.activeElement).toBe(buttons[0]);
    expect(buttons[0].textContent).toContain('Cancel');
  });

  it('links the dialog to its title and message', async () => {
    void confirm.confirm({ title: 'Delete', message: 'Really?' });
    fixture.detectChanges();
    await fixture.whenStable();

    const dialog: HTMLElement = fixture.nativeElement.querySelector('[role="alertdialog"]');
    expect(fixture.nativeElement.querySelector('.confirm__title').id).toBe(dialog.getAttribute('aria-labelledby'));
    expect(fixture.nativeElement.querySelector('.confirm__message').id).toBe(dialog.getAttribute('aria-describedby'));
  });

  it('falls back to a Confirm heading when no title is given', async () => {
    void confirm.confirm({ message: 'Really?' });
    fixture.detectChanges();
    await fixture.whenStable();

    expect(fixture.nativeElement.querySelector('.confirm__title').textContent.trim()).toBe('Confirm');
  });
});
