import type { ReactNode } from 'react';
import Link from '@docusaurus/Link';
import useBaseUrl from '@docusaurus/useBaseUrl';
import Layout from '@theme/Layout';
import CodeBlock from '@theme/CodeBlock';
import {
  IconShieldLock,
  IconBolt,
  IconSeedling,
  IconSearch,
  IconBell,
  IconPlugConnected,
} from '@tabler/icons-react';
import styles from './index.module.css';

interface Card {
  title: string;
  description: string;
  to: string;
  icon: ReactNode;
}

const cards: Card[] = [
  {
    title: 'Malware Blocker',
    description: 'Blocks downloads with files that match a blocklist, or that are not on a whitelist.',
    to: '/docs/configuration/malware-blocker',
    icon: <IconShieldLock size={24} stroke={1.5} />,
  },
  {
    title: 'Queue Cleaner',
    description: 'Gives a strike to downloads that stall, run too slowly or fail to import, and removes them at the limit you set.',
    to: '/docs/configuration/queue-cleaner',
    icon: <IconBolt size={24} stroke={1.5} />,
  },
  {
    title: 'Download Cleaner',
    description: 'Removes finished downloads by seeding time or ratio, and moves files that no download uses anymore.',
    to: '/docs/configuration/download-cleaner',
    icon: <IconSeedling size={24} stroke={1.5} />,
  },
  {
    title: 'Seeker',
    description: 'Searches for replacements, missing items and quality upgrades.',
    to: '/docs/configuration/seeker',
    icon: <IconSearch size={24} stroke={1.5} />,
  },
  {
    title: 'Notifications',
    description: 'Sends strikes, removals and cleanups to Discord, Telegram, email and other services.',
    to: '/docs/configuration/notifications',
    icon: <IconBell size={24} stroke={1.5} />,
  },
  {
    title: 'Supported apps',
    description: 'Connects to Sonarr, Radarr, Lidarr, Readarr, Chaptarr, Whisparr v2 and v3, Sportarr, LazyLibrarian, qBittorrent, Deluge, Transmission, uTorrent, rTorrent, aMule and SABnzbd.',
    to: '/docs/supported-apps',
    icon: <IconPlugConnected size={24} stroke={1.5} />,
  },
];

const dockerCommand = `docker run -d --name cleanuparr \\
  --restart unless-stopped \\
  -p 11011:11011 \\
  -v /path/to/config:/config \\
  -e PORT=11011 \\
  -e BASE_PATH= \\
  -e PUID=1000 \\
  -e PGID=1000 \\
  -e UMASK=022 \\
  -e TZ=Etc/UTC \\
  ghcr.io/cleanuparr/cleanuparr:latest`;

export default function Home(): ReactNode {
  const dashboardSrc = useBaseUrl('/img/screenshots/dashboard.webp');

  return (
    <Layout
      title="Cleanuparr - Download cleanup for Sonarr, Radarr and download clients"
      description="Removes stalled, failed and blocked downloads from arr queues, searches for replacements, and manages seeding and orphaned files."
    >
      <main className={styles.home}>
        <div className={styles.container}>
          <section className={styles.hero}>
            <h1 className={styles.heroTitle}>Cleanuparr</h1>
            <p className={styles.heroLead}>
              Removes stalled, failed and malicious downloads from your Sonarr, Radarr and other *arr queues, then searches for a replacement.
            </p>
            <div className={styles.heroActions}>
              <Link className="buttonPrimary" to="/docs/installation">
                Install
              </Link>
              <Link className="buttonSecondary" to="/docs/supported-apps">
                Supported apps
              </Link>
            </div>
          </section>

          <img
            className={styles.screenshot}
            src={dashboardSrc}
            alt="Cleanuparr dashboard showing items that need manual intervention and activity statistics for the last day, week, month and year."
          />

          <div className={styles.cards}>
            {cards.map((card) => (
              <Link key={card.title} className={styles.card} to={card.to}>
                <span className={styles.cardIcon} aria-hidden="true">
                  {card.icon}
                </span>
                <span className={styles.cardTitle}>{card.title}</span>
                <span className={styles.cardDescription}>{card.description}</span>
              </Link>
            ))}
          </div>

          <section className={styles.installSection}>
            <h2>Install with Docker</h2>
            <CodeBlock language="bash">{dockerCommand}</CodeBlock>
            <p className={styles.installLink}>
              <Link to="/docs/installation/detailed">Other ways to install</Link>
            </p>
          </section>

          <p className={styles.supportLine}>
            Cleanuparr is free and open source. <Link to="/support">Support the project</Link>
          </p>
        </div>
      </main>
    </Layout>
  );
}
