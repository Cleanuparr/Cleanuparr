import { IconBrandGithub, IconBrandDiscord } from '@tabler/icons-react';

export default function Footer() {
  const year = new Date().getFullYear();

  return (
    <footer className="siteFooter">
      <div className="siteFooterInner">
        <span className="siteFooterCopyright">Copyright © {year} Cleanuparr.</span>
        <div className="siteFooterSocial">
          <a
            href="https://github.com/Cleanuparr/Cleanuparr"
            aria-label="GitHub"
            target="_blank"
            rel="noopener noreferrer"
          >
            <IconBrandGithub size={18} stroke={1.5} aria-hidden="true" />
          </a>
          <a
            href="https://discord.gg/SCtMCgtsc4"
            aria-label="Discord"
            target="_blank"
            rel="noopener noreferrer"
          >
            <IconBrandDiscord size={18} stroke={1.5} aria-hidden="true" />
          </a>
        </div>
      </div>
    </footer>
  );
}
