import type {SidebarsConfig} from '@docusaurus/plugin-content-docs';

const sidebars: SidebarsConfig = {
  configurationSidebar: [
    {
      type: 'category',
      label: 'Get started',
      collapsible: false,
      items: ['index', 'features', 'how_it_works', 'supported-apps', 'screenshots', 'faq'],
    },
    {
      type: 'category',
      label: 'Installation',
      collapsible: false,
      link: {
        type: 'generated-index',
        slug: '/category/installation',
        title: 'Installation',
      },
      items: [
        {type: 'doc', id: 'installation/index', label: 'Prerequisites'},
        'installation/quick_start',
        'installation/detailed',
        'installation/versioning',
        'installation/freebsd',
        'installation/database',
      ],
    },
    {
      type: 'category',
      label: 'Setup scenarios',
      collapsible: false,
      link: {
        type: 'generated-index',
        slug: '/category/setup-scenarios',
        title: 'Setup scenarios',
        description:
          'This page provides documentation on the various setup scenarios for using the application.',
      },
      items: [
        'setup-scenarios/qbit-built-in',
        'setup-scenarios/cleanuperr-blocklist',
        'setup-scenarios/failed-imports',
      ],
    },
    {
      type: 'category',
      label: 'Configuration',
      collapsible: false,
      link: {
        type: 'generated-index',
        slug: '/category/configuration',
        title: 'Configuration',
        description:
          'This page provides documentation for all the environment variables and settings used in the application.',
      },
      items: [
        'configuration/general/index',
        'configuration/arr/index',
        'configuration/download-client/index',
        'configuration/queue-cleaner/index',
        'configuration/download-cleaner/index',
        'configuration/malware-blocker/index',
        'configuration/blacklist-sync/index',
        'configuration/seeker/index',
        'configuration/health-checks/index',
        'configuration/stats/index',
        'configuration/account/index',
        {
          type: 'category',
          label: 'Notifications',
          collapsible: true,
          collapsed: true,
          items: [
            'configuration/notifications/index',
            'configuration/notifications/apprise',
            'configuration/notifications/notifiarr',
            'configuration/notifications/ntfy',
            'configuration/notifications/pushover',
            'configuration/notifications/telegram',
            'configuration/notifications/discord',
            'configuration/notifications/gotify',
            'configuration/notifications/webhook',
            'configuration/notifications/email',
          ],
        },
      ],
    },
  ],
};

export default sidebars;
