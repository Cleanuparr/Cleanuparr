import React from 'react';
import { IconInfoCircle, IconAlertTriangle, IconAlertOctagon } from '@tabler/icons-react';
import styles from './documentation.module.css';

type AdmonitionType = 'note' | 'important' | 'warning';

interface EnhancedAdmonitionProps {
  type: AdmonitionType;
  title?: string;
  children: React.ReactNode;
  className?: string;
}

const admonitionConfig: Record<AdmonitionType, React.ReactNode> = {
  note: <IconInfoCircle size={16} stroke={1.5} />,
  important: <IconAlertTriangle size={16} stroke={1.5} />,
  warning: <IconAlertOctagon size={16} stroke={1.5} />
};

export default function EnhancedAdmonition({
  type,
  title,
  children,
  className
}: EnhancedAdmonitionProps) {
  return (
    <div
      role="note"
      aria-label={type}
      className={`${styles.admonition} ${styles[type]} ${className || ''}`}
    >
      <span className={styles.admonitionIcon} aria-hidden="true">
        {admonitionConfig[type]}
      </span>
      <div className={styles.admonitionBody}>
        {title && <strong className={styles.admonitionTitle}>{title}</strong>}
        {children}
      </div>
    </div>
  );
}

export function Note({ title, children, className }: Omit<EnhancedAdmonitionProps, 'type'>) {
  return <EnhancedAdmonition type="note" title={title} className={className}>{children}</EnhancedAdmonition>;
}

export function Important({ title, children, className }: Omit<EnhancedAdmonitionProps, 'type'>) {
  return <EnhancedAdmonition type="important" title={title} className={className}>{children}</EnhancedAdmonition>;
}

export function Warning({ title, children, className }: Omit<EnhancedAdmonitionProps, 'type'>) {
  return <EnhancedAdmonition type="warning" title={title} className={className}>{children}</EnhancedAdmonition>;
}
