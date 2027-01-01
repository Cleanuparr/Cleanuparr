import React from 'react';
import styles from './support.module.css';
import { alternativeSupport } from './config/donationConfig';

export default function AlternativeSupport() {
  return (
    <section className={styles.section}>
      <h2 className={styles.sectionTitle}>Other ways to help</h2>
      <p className={styles.alternativeLead}>
        Bug reports, documentation fixes, code contributions and help answering questions in Discord all help.
      </p>
      <div className={styles.alternativeGrid}>
        {alternativeSupport.map((item, index) => (
          <div key={index} className={styles.alternativeItem}>
            <span className={styles.alternativeIcon} aria-hidden="true">
              {item.icon}
            </span>
            <div className={styles.alternativeContent}>
              <h3>{item.title}</h3>
              <p>
                {item.description}
                {item.link && item.linkText && (
                  <>
                    {' '}
                    <a
                      href={item.link}
                      target="_blank"
                      rel="noopener noreferrer"
                      aria-label={`${item.linkText} - opens in new tab`}
                    >
                      {item.linkText}
                    </a>
                  </>
                )}
              </p>
            </div>
          </div>
        ))}
      </div>
    </section>
  );
}
