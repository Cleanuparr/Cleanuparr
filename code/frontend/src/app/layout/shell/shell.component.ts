import {
  Component,
  ChangeDetectionStrategy,
  ElementRef,
  afterNextRender,
  signal,
  inject,
  DestroyRef,
  HostListener,
  OnInit,
  OnDestroy,
} from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { Router, RouterOutlet, NavigationEnd } from '@angular/router';
import { filter } from 'rxjs';
import { NavSidebarComponent } from '../nav-sidebar/nav-sidebar.component';
import { ToolbarComponent } from '../toolbar/toolbar.component';
import { AppHubService } from '@core/realtime/app-hub.service';
import { FeatureBadgeService } from '@core/feature-badges/feature-badge.service';
import { registerOverlayEffect } from '@core/services/overlay-stack.service';
import { ToastService } from '@core/services/toast.service';

@Component({
  selector: 'app-shell',
  standalone: true,
  imports: [RouterOutlet, NavSidebarComponent, ToolbarComponent],
  templateUrl: './shell.component.html',
  styleUrl: './shell.component.scss',
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class ShellComponent implements OnInit, OnDestroy {
  private router = inject(Router);
  private hub = inject(AppHubService);
  private featureBadge = inject(FeatureBadgeService);
  private toast = inject(ToastService);
  private destroyRef = inject(DestroyRef);
  private host = inject<ElementRef<HTMLElement>>(ElementRef);

  sidebarCollapsed = signal(false);
  mobileMenuOpen = signal(false);
  isMobile = signal(false);
  readonly layoutAnimated = signal(false);

  private readonly MOBILE_BREAKPOINT = 768;
  private readonly TABLET_BREAKPOINT = 1024;
  private autoCollapsed = signal(false);
  private isTopmostOverlay!: () => boolean;

  constructor() {
    this.isTopmostOverlay = registerOverlayEffect(this.mobileMenuOpen);

    afterNextRender(() => {
      // Applies the first layout before animations switch on, or the page slides into place on load.
      this.host.nativeElement.getBoundingClientRect();
      this.layoutAnimated.set(true);
    });
  }

  ngOnInit(): void {
    this.checkMobile();
    this.hub.start();
    this.featureBadge.init();

    // Auto-close mobile menu on navigation
    this.router.events
      .pipe(
        filter((e) => e instanceof NavigationEnd),
        takeUntilDestroyed(this.destroyRef),
      )
      .subscribe(() => this.mobileMenuOpen.set(false));
  }

  /** The shell only lives while signed in, so its toasts end with the session. */
  ngOnDestroy(): void {
    this.hub.stop();
    this.toast.clear();
  }

  @HostListener('window:resize')
  onResize(): void {
    this.checkMobile();
  }

  @HostListener('document:keydown.escape')
  onEscapeKey(): void {
    if (this.mobileMenuOpen() && this.isTopmostOverlay()) {
      this.closeMobileMenu();
    }
  }

  toggleSidebar(): void {
    if (this.isMobile()) {
      this.mobileMenuOpen.set(!this.mobileMenuOpen());
    } else {
      this.sidebarCollapsed.set(!this.sidebarCollapsed());
      this.autoCollapsed.set(false);
    }
  }

  skipToContent(): void {
    document.getElementById('main-content')?.focus();
  }

  closeMobileMenu(): void {
    this.mobileMenuOpen.set(false);
  }

  private checkMobile(): void {
    const width = window.innerWidth;
    const mobile = width <= this.MOBILE_BREAKPOINT;
    const tablet = !mobile && width <= this.TABLET_BREAKPOINT;

    this.isMobile.set(mobile);

    if (mobile) {
      return;
    }

    this.mobileMenuOpen.set(false);

    if (tablet) {
      if (!this.sidebarCollapsed()) {
        this.sidebarCollapsed.set(true);
        this.autoCollapsed.set(true);
      }
    } else if (this.autoCollapsed()) {
      this.sidebarCollapsed.set(false);
      this.autoCollapsed.set(false);
    }
  }
}
