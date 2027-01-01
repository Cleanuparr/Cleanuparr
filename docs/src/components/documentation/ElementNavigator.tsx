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
    let highlightTimer: ReturnType<typeof setTimeout> | undefined;
    let retryTimer: ReturnType<typeof setTimeout> | undefined;

    const tryScroll = () => {
      const element = document.getElementById(elementId);
      if (element) {
        const target =
          element.tagName === 'H3'
            ? (element.closest(`.${styles.configSection}`) as HTMLElement | null) ?? element
            : element;

        target.scrollIntoView({ behavior: 'smooth', block: 'center' });
        target.classList.add(styles.highlighted);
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
      if (highlightTimer) {
        clearTimeout(highlightTimer);
      }
      if (retryTimer) {
        clearTimeout(retryTimer);
      }
    };
  }, [location.search, location.pathname]);

  return null;
}
