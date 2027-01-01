import React from 'react';
import styles from './documentation.module.css';

interface ConfigSectionProps {
  className?: string;
  children: React.ReactNode;
}

export default function ConfigSection({ className, children }: Readonly<ConfigSectionProps>) {
  return (
    <section className={`${styles.configSection} ${className || ''}`}>
      {children}
    </section>
  );
}
