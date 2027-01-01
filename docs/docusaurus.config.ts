import {themes as prismThemes} from 'prism-react-renderer';
import type {Config} from '@docusaurus/types';
import type * as Preset from '@docusaurus/preset-classic';
import remarkSectionHeadings, { remarkRestoreSectionIds } from './plugins/remark-section-headings.mjs';

const config: Config = {
  title: 'Cleanuparr',
  tagline: 'Cleaning *arrs since \'24.',
  favicon: 'img/favicon.ico',

  url: 'https://cleanuparr.github.io',
  baseUrl: '/',

  organizationName: 'Cleanuparr',
  projectName: 'Cleanuparr.github.io',

  onBrokenLinks: 'throw',
  onBrokenAnchors: 'throw',

  markdown: {
    hooks: {
      onBrokenMarkdownLinks: 'warn',
    }
  },

  i18n: {
    defaultLocale: 'en',
    locales: ['en'],
  },

  themes: [
    [
      '@easyops-cn/docusaurus-search-local',
      {
        hashed: true,
        indexBlog: false,
        indexPages: true,
        explicitSearchResultPath: true,
        removeDefaultStopWordFilter: true,
      },
    ],
  ],

  presets: [
    [
      'classic',
      {
        docs: {
          sidebarPath: './sidebars.ts',
          sidebarCollapsible: false,
          breadcrumbs: false,
          beforeDefaultRemarkPlugins: [remarkSectionHeadings],
          remarkPlugins: [remarkRestoreSectionIds],
        },
        theme: {
          customCss: './src/css/custom.css',
        },
      } satisfies Preset.Options,
    ],
  ],

  plugins: [
    [
      '@docusaurus/plugin-ideal-image',
      {
        quality: 60,
        max: 1030, // max resized image's size.
        min: 640, // min resized image's size. if original is lower, use that size.
        steps: 2, // the max number of images generated between min and max (inclusive)
        disableInDev: false,
      },
    ],
  ],

  themeConfig: {
    colorMode: {
      defaultMode: 'dark',
      disableSwitch: false,
      respectPrefersColorScheme: false,
    },
    navbar: {
      title: 'Cleanuparr',
      logo: {
        alt: 'Cleanuparr Logo',
        src: 'img/cleanuparr-light.svg',
        srcDark: 'img/cleanuparr.svg',
      },
      items: [
        {
          to: '/support',
          label: 'Support',
          position: 'right',
        },
        {
          href: 'https://github.com/Cleanuparr/Cleanuparr',
          label: 'GitHub',
          position: 'right',
        },
        {
          href: 'https://discord.gg/SCtMCgtsc4',
          label: 'Discord',
          position: 'right',
        }
      ],
    },
    footer: {
      style: 'dark',
      links: [],
      copyright: `Copyright © ${new Date().getFullYear()} Cleanuparr. Built with Docusaurus.`,
    },
    prism: {
      theme: {
        ...prismThemes.vsLight,
        styles: [...prismThemes.vsLight.styles, { types: ['attr-name'], style: { color: '#0451a5' } }],
      },
      darkTheme: {
        ...prismThemes.vsDark,
        styles: [...prismThemes.vsDark.styles, { types: ['constant'], style: { color: '#9cdcfe' } }],
      },
      additionalLanguages: ['bash', 'ini', 'json', 'nginx', 'powershell'],
    },
  } satisfies Preset.ThemeConfig,
};

export default config;
