import React from 'react';
import styles from './support.module.css';
import SupportHero from './SupportHero';
import DonationMethods from './DonationMethods';
import AlternativeSupport from './AlternativeSupport';

export default function SupportPage() {
  return (
    <main className={styles.supportPage}>
      <div className={styles.content}>
        <SupportHero />
        <DonationMethods />
        <AlternativeSupport />
      </div>
    </main>
  );
}
