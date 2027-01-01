import React, { useState, useEffect } from 'react';
import { IconCurrencyBitcoin, IconCheck, IconCopy, IconX } from '@tabler/icons-react';
import styles from './support.module.css';
import { cryptoCurrencies, CryptoCurrency } from './config/donationConfig';
import { useClipboard } from './hooks/useClipboard';

interface CryptoModalProps {
  isOpen: boolean;
  onClose: () => void;
}

export default function CryptoModal({ isOpen, onClose }: CryptoModalProps) {
  const [selectedCrypto, setSelectedCrypto] = useState<CryptoCurrency | null>(null);
  const [step, setStep] = useState<'selection' | 'address'>('selection');
  const { copied, copyToClipboard } = useClipboard();

  useEffect(() => {
    if (isOpen) {
      setStep('selection');
      setSelectedCrypto(null);
    }
  }, [isOpen]);

  const handleBackdropClick = (e: React.MouseEvent) => {
    if (e.target === e.currentTarget) {
      onClose();
    }
  };

  const handleCryptoSelect = (crypto: CryptoCurrency) => {
    setSelectedCrypto(crypto);
    setStep('address');
  };

  const handleBack = () => {
    setStep('selection');
    setSelectedCrypto(null);
  };

  const handleCopyAddress = async () => {
    if (selectedCrypto) {
      await copyToClipboard(selectedCrypto.address);
    }
  };

  const generateQRCodeUrl = (address: string) => {
    return `https://api.qrserver.com/v1/create-qr-code/?size=200x200&data=${encodeURIComponent(address)}`;
  };

  if (!isOpen) {
    return null;
  }

  return (
    <div className={styles.modal} onClick={handleBackdropClick}>
      <div className={styles.modalContent} role="dialog" aria-modal="true" aria-label="Crypto donation">
        <button
          type="button"
          className={styles.modalClose}
          onClick={onClose}
          aria-label="Close modal"
        >
          <IconX size={20} stroke={1.5} />
        </button>

        {step === 'selection' && (
          <>
            <h2 className={styles.modalTitle}>
              <IconCurrencyBitcoin size={24} stroke={1.5} />
              Choose cryptocurrency
            </h2>
            <p className={styles.modalText}>
              Select a currency to view its donation address.
            </p>
            <div className={styles.cryptoSelection}>
              {cryptoCurrencies.map((crypto) => (
                <button
                  key={crypto.id}
                  type="button"
                  className={styles.cryptoOption}
                  onClick={() => handleCryptoSelect(crypto)}
                  aria-label={`Select ${crypto.name}`}
                >
                  <span className={styles.cryptoIcon} aria-hidden="true">
                    {crypto.icon}
                  </span>
                  <span className={styles.cryptoName}>{crypto.name}</span>
                  <span className={styles.cryptoSymbol}>{crypto.symbol}</span>
                </button>
              ))}
            </div>
          </>
        )}

        {step === 'address' && selectedCrypto && (
          <>
            <h2 className={styles.modalTitle}>
              <span className={styles.cryptoIcon} aria-hidden="true">
                {selectedCrypto.icon}
              </span>
              {selectedCrypto.name} address
            </h2>
            <p className={styles.modalText}>
              Send {selectedCrypto.name} ({selectedCrypto.symbol}) to this address:
            </p>
            <div className={styles.cryptoAddress}>
              {selectedCrypto.address}
            </div>
            <div className={styles.modalActions}>
              <button
                type="button"
                className="buttonPrimary"
                onClick={handleCopyAddress}
                aria-label={`Copy ${selectedCrypto.name} address to clipboard`}
              >
                {copied ? (
                  <>
                    <IconCheck size={16} stroke={2} />
                    Copied!
                  </>
                ) : (
                  <>
                    <IconCopy size={16} stroke={1.5} />
                    Copy address
                  </>
                )}
              </button>
            </div>
            <div className={styles.qrCode}>
              <p className={styles.modalText}>Or scan this QR code:</p>
              <div className={styles.qrCodeImage}>
                <img
                  src={generateQRCodeUrl(selectedCrypto.address)}
                  alt={`QR code for ${selectedCrypto.name} address`}
                  width="200"
                  height="200"
                />
              </div>
            </div>
            <div className={styles.modalActions}>
              <button type="button" className="buttonSecondary" onClick={handleBack}>
                Back to cryptocurrency selection
              </button>
            </div>
          </>
        )}
      </div>
    </div>
  );
}
