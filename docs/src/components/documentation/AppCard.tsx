import React from 'react';
import { IconArrowUpRight } from '@tabler/icons-react';
import styles from './documentation.module.css';

interface App {
  name: string;
  iconLight: string;
  iconDark: string;
  description?: string;
  url: string;
}

interface AppCardProps {
  apps: App[];
}

export default function AppCard({ apps }: Readonly<AppCardProps>) {
  return (
    <div className={styles.appGrid}>
      {apps.map((app) => (
        <a
          key={app.name}
          href={app.url}
          target="_blank"
          rel="noopener noreferrer"
          className={styles.appCard}
        >
          <img src={app.iconLight} alt="" className={`${styles.appIcon} ${styles.appIconLight}`} />
          <img src={app.iconDark} alt="" className={`${styles.appIcon} ${styles.appIconDark}`} />
          <span className={styles.appName}>{app.name}</span>
          {app.description && <span className={styles.appDescription}>{app.description}</span>}
          <IconArrowUpRight size={16} stroke={1.5} className={styles.appArrow} aria-hidden="true" />
        </a>
      ))}
    </div>
  );
}
