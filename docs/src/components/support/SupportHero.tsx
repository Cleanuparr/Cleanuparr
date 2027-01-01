import React from 'react';
import styles from './support.module.css';

export default function SupportHero() {
  return (
    <header className={styles.hero}>
      <h1 className={styles.heroTitle}>Support Cleanuparr</h1>
      <p className={styles.heroLead}>
        Cleanuparr is free and open source. Donations cover hosting and maintenance costs;
        bug reports, documentation and code contributions help as well.
      </p>
    </header>
  );
}
