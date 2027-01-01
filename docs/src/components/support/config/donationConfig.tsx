import React from 'react';
import {
  IconHeart,
  IconCoffee,
  IconCurrencyBitcoin,
  IconCurrencyEthereum,
  IconStar,
  IconBug,
  IconMessageCircle,
  IconSpeakerphone,
  IconCode,
  IconBook,
} from '@tabler/icons-react';

export interface DonationMethod {
  id: string;
  title: string;
  description: string;
  icon: React.ReactNode;
  buttonText: string;
  url?: string;
  type: 'link' | 'modal';
}

export interface CryptoCurrency {
  id: string;
  name: string;
  symbol: string;
  icon: React.ReactNode;
  address: string;
}

export interface AlternativeSupport {
  title: string;
  description: string;
  icon: React.ReactNode;
  link?: string;
  linkText?: string;
}

export const donationMethods: DonationMethod[] = [
  {
    id: 'github',
    title: 'GitHub Sponsors',
    description: 'Monthly or one-time contributions through GitHub Sponsors.',
    icon: <IconHeart size={24} stroke={1.5} />,
    buttonText: 'Sponsor on GitHub',
    url: 'https://github.com/sponsors/Cleanuparr',
    type: 'link'
  },
  {
    id: 'buymeacoffee',
    title: 'Buy Me A Coffee',
    description: 'One-time donations through Buy Me A Coffee.',
    icon: <IconCoffee size={24} stroke={1.5} />,
    buttonText: 'Buy me a coffee',
    url: 'https://buymeacoffee.com/flaminel',
    type: 'link'
  },
  {
    id: 'crypto',
    title: 'Cryptocurrency',
    description: 'Bitcoin and Ethereum addresses. Select a currency to view its address or scan the QR code.',
    icon: <IconCurrencyBitcoin size={24} stroke={1.5} />,
    buttonText: 'View crypto options',
    type: 'modal'
  }
];

export const cryptoCurrencies: CryptoCurrency[] = [
  {
    id: 'bitcoin',
    name: 'Bitcoin',
    symbol: 'BTC',
    icon: <IconCurrencyBitcoin size={24} stroke={1.5} />,
    address: '36dmTE24ovkLMR2SAevf6jsVS3XHZSgRTk'
  },
  {
    id: 'ethereum',
    name: 'Ethereum',
    symbol: 'ETH',
    icon: <IconCurrencyEthereum size={24} stroke={1.5} />,
    address: '0xB71b3B1Cc801DcAF76DB7855927dd68A4D310357'
  }
];

export const alternativeSupport: AlternativeSupport[] = [
  {
    title: 'Star on GitHub',
    description: 'Star the repository to help others find it.',
    icon: <IconStar size={20} stroke={1.5} />,
    link: 'https://github.com/Cleanuparr/Cleanuparr',
    linkText: 'Star the repository'
  },
  {
    title: 'Report bugs',
    description: 'Report bugs and unexpected behavior in GitHub Issues.',
    icon: <IconBug size={20} stroke={1.5} />,
    link: 'https://github.com/Cleanuparr/Cleanuparr/issues',
    linkText: 'Report an issue'
  },
  {
    title: 'Join Discord',
    description: 'Discuss Cleanuparr and get help from other users.',
    icon: <IconMessageCircle size={20} stroke={1.5} />,
    link: 'https://discord.gg/SCtMCgtsc4',
    linkText: 'Join Discord'
  },
  {
    title: 'Contribute code',
    description: 'Submit pull requests for fixes and features.',
    icon: <IconCode size={20} stroke={1.5} />,
    link: 'https://github.com/Cleanuparr/Cleanuparr/pulls',
    linkText: 'View pull requests'
  },
  {
    title: 'Write documentation',
    description: 'Improve the documentation by opening a pull request in the repository.',
    icon: <IconBook size={20} stroke={1.5} />,
    link: 'https://github.com/Cleanuparr/Cleanuparr/pulls',
    linkText: 'Open pull requests'
  },
  {
    title: 'Share the project',
    description: 'Tell others about Cleanuparr.',
    icon: <IconSpeakerphone size={20} stroke={1.5} />
  }
];
