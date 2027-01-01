import { Component, signal } from '@angular/core';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { ActivatedRoute, Router, convertToParamMap } from '@angular/router';
import { BehaviorSubject, of } from 'rxjs';
import { CfScoreApi } from '@core/api/cf-score.api';
import { SearchStatsApi } from '@core/api/search-stats.api';
import { AppHubService } from '@core/realtime/app-hub.service';
import { SeekerStatsComponent } from './seeker-stats.component';
import { QualityTabComponent } from './quality-tab/quality-tab.component';
import { IntersectionObserverStub } from '../../../testing/intersection-observer.stub';

const EMPTY_PAGE = { items: [], page: 1, pageSize: 50, totalCount: 0, totalPages: 0 };

let qualityTabCreations = 0;

@Component({
  selector: 'app-quality-tab',
  standalone: true,
  template: '',
})
class QualityTabStubComponent {
  constructor() {
    qualityTabCreations++;
  }
}

interface Harness {
  fixture: ComponentFixture<SeekerStatsComponent>;
  component: SeekerStatsComponent;
  navigate: ReturnType<typeof vi.fn>;
  route: ActivatedRoute;
  setParams: (params: Record<string, string>) => void;
}

describe('SeekerStatsComponent', () => {
  afterEach(() => {
    vi.unstubAllGlobals();
  });

  function setup(
    queryParams: Record<string, string> = {},
    options: { stubQualityTab?: boolean } = {},
  ): Harness {
    vi.stubGlobal('IntersectionObserver', IntersectionObserverStub);
    const navigate = vi.fn();
    const paramMap = new BehaviorSubject(convertToParamMap(queryParams));
    const route = {
      snapshot: { queryParamMap: paramMap.value },
      queryParamMap: paramMap.asObservable(),
    } as ActivatedRoute;

    TestBed.configureTestingModule({
      providers: [
        {
          provide: SearchStatsApi,
          useValue: {
            getSummary: () => of(null),
            getEvents: () => of(EMPTY_PAGE),
          },
        },
        {
          provide: CfScoreApi,
          useValue: {
            getStats: () => of(null),
            getInstances: () => of({ instances: [] }),
            getScores: () => of(EMPTY_PAGE),
            getRecentUpgrades: () => of(EMPTY_PAGE),
          },
        },
        {
          provide: AppHubService,
          useValue: { searchStatsVersion: signal(0), cfScoresVersion: signal(0) },
        },
        { provide: ActivatedRoute, useValue: route },
        { provide: Router, useValue: { navigate } },
      ],
    });

    if (options.stubQualityTab) {
      qualityTabCreations = 0;
      TestBed.overrideComponent(SeekerStatsComponent, {
        remove: { imports: [QualityTabComponent] },
        add: { imports: [QualityTabStubComponent] },
      });
    }

    const fixture = TestBed.createComponent(SeekerStatsComponent);
    fixture.detectChanges();

    return {
      fixture,
      component: fixture.componentInstance,
      navigate,
      route,
      setParams: (params) => {
        paramMap.next(convertToParamMap(params));
      },
    };
  }

  function renderedTabs(fixture: ComponentFixture<SeekerStatsComponent>): string[] {
    return ['app-searches-tab', 'app-quality-tab', 'app-upgrades-tab'].filter(
      (selector) => fixture.nativeElement.querySelector(selector) !== null,
    );
  }

  it('renders the searches tab by default', () => {
    const { fixture, component } = setup();

    expect(component.activeTab()).toBe('searches');
    expect(renderedTabs(fixture)).toEqual(['app-searches-tab']);
  });

  it('opens the tab named in the query parameters', () => {
    const { fixture, component } = setup({ tab: 'upgrades' });

    expect(component.activeTab()).toBe('upgrades');
    expect(renderedTabs(fixture)).toEqual(['app-upgrades-tab']);
  });

  it('ignores an unknown tab in the query parameters', () => {
    const { fixture, component } = setup({ tab: 'nonsense' });

    expect(component.activeTab()).toBe('searches');
    expect(renderedTabs(fixture)).toEqual(['app-searches-tab']);
  });

  it('swaps the rendered tab and records the selection in the query parameters', () => {
    const { fixture, component, navigate, route } = setup();

    component.onTabChange('quality');
    fixture.detectChanges();

    expect(renderedTabs(fixture)).toEqual(['app-quality-tab']);
    expect(navigate).toHaveBeenCalledWith([], {
      relativeTo: route,
      queryParams: { tab: 'quality' },
      queryParamsHandling: 'merge',
    });
  });

  it('follows the tab query parameter when it changes', () => {
    const { fixture, component, setParams } = setup();

    setParams({ tab: 'quality' });
    fixture.detectChanges();
    expect(component.activeTab()).toBe('quality');
    expect(renderedTabs(fixture)).toEqual(['app-quality-tab']);

    setParams({ tab: 'upgrades' });
    fixture.detectChanges();
    expect(component.activeTab()).toBe('upgrades');
    expect(renderedTabs(fixture)).toEqual(['app-upgrades-tab']);
  });

  it('falls back to searches when the tab query parameter becomes unknown', () => {
    const { fixture, component, setParams } = setup({ tab: 'quality' });

    setParams({ tab: 'nonsense' });
    fixture.detectChanges();

    expect(component.activeTab()).toBe('searches');
    expect(renderedTabs(fixture)).toEqual(['app-searches-tab']);
  });

  it('falls back to searches when the tab query parameter is removed', () => {
    const { fixture, component, setParams } = setup({ tab: 'upgrades' });

    setParams({});
    fixture.detectChanges();

    expect(component.activeTab()).toBe('searches');
    expect(renderedTabs(fixture)).toEqual(['app-searches-tab']);
  });

  it('control: clicks one tab with one navigation and one tab component', () => {
    const { fixture, component, navigate, setParams } = setup({}, { stubQualityTab: true });
    const tabs: HTMLButtonElement[] = Array.from(fixture.nativeElement.querySelectorAll('[role="tab"]'));
    const qualityTab = tabs.find((tab) => tab.textContent!.trim() === 'Quality Scores')!;

    qualityTab.click();
    fixture.detectChanges();

    expect(component.activeTab()).toBe('quality');
    expect(navigate).toHaveBeenCalledTimes(1);
    expect(qualityTabCreations).toBe(1);

    setParams({ tab: 'quality' });
    fixture.detectChanges();

    expect(navigate).toHaveBeenCalledTimes(1);
    expect(qualityTabCreations).toBe(1);
  });
});
