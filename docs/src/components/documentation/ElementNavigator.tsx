import { useEffect } from 'react';
import { useLocation } from '@docusaurus/router';
import styles from './documentation.module.css';

export default function ElementNavigator() {
  const location = useLocation();

  useEffect(() => {
    const params = new URLSearchParams(location.search);
    const firstParam = params.keys().next();
    const elementId = firstParam.done ? null : firstParam.value;

    if (!elementId) {
      return;
    }

    let attemptCount = 0;
    let highlighted: HTMLElement | undefined;
    let highlightTimer: ReturnType<typeof setTimeout> | undefined;
    let retryTimer: ReturnType<typeof setTimeout> | undefined;

    const tryScroll = () => {
      const element = document.getElementById(elementId);
      if (element) {
        const target =
          (element.closest(`.${styles.configSection}`) as HTMLElement | null) ?? element;

        target.scrollIntoView({ behavior: 'smooth', block: 'start' });
        target.classList.add(styles.highlighted);
        highlighted = target;
        highlightTimer = setTimeout(() => {
          target.classList.remove(styles.highlighted);
        }, 2000);
        return;
      }

      attemptCount++;
      if (attemptCount < 10) {
        retryTimer = setTimeout(tryScroll, 100);
      }
    };

    tryScroll();

    return () => {
      highlighted?.classList.remove(styles.highlighted);
      if (highlightTimer) {
        clearTimeout(highlightTimer);
      }
      if (retryTimer) {
        clearTimeout(retryTimer);
      }
    };
  }, [location.search, location.pathname]);

  useEffect(() => {
    const copySectionLink = async (event: MouseEvent) => {
      const link = (event.target as Element).closest<HTMLAnchorElement>('a.hash-link');
      const opensNewTab = event.ctrlKey || event.metaKey || event.shiftKey;
      if (!link || opensNewTab || !navigator.clipboard) {
        return;
      }

      event.preventDefault();
      event.stopPropagation();

      const url = new URL(window.location.href);
      url.search = `?${link.hash.slice(1)}`;
      url.hash = '';
      try {
        await navigator.clipboard.writeText(url.toString());
      } catch {
        window.location.hash = link.hash;
        return;
      }

      link.classList.add('hash-link--copied');
      setTimeout(() => link.classList.remove('hash-link--copied'), 2000);
    };

    // Capture runs before the router handles the click.
    document.addEventListener('click', copySectionLink, true);
    return () => document.removeEventListener('click', copySectionLink, true);
  }, []);

  return null;
}
