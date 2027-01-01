import React from 'react';
import styles from './support.module.css';
import { DonationMethod } from './config/donationConfig';

interface DonationCardProps {
  method: DonationMethod;
  onOpenModal?: () => void;
}

export default function DonationCard({ method, onOpenModal }: DonationCardProps) {
  const buttonClass = `button${method.id === 'github' ? 'Primary' : 'Secondary'} ${styles.cardButton}`;

  return (
    <div className={styles.card}>
      <span className={styles.cardIcon} aria-hidden="true">
        {method.icon}
      </span>
      <h3 className={styles.cardTitle}>{method.title}</h3>
      <p className={styles.cardDescription}>{method.description}</p>
      {method.type === 'modal' ? (
        <button type="button" className={buttonClass} onClick={onOpenModal}>
          {method.buttonText}
        </button>
      ) : (
        <a
          className={buttonClass}
          href={method.url}
          target="_blank"
          rel="noopener noreferrer"
        >
          {method.buttonText}
        </a>
      )}
    </div>
  );
}
