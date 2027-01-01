import type { ComponentProps } from 'react';
import Original from '@theme-original/DocItem/Content';
import { useLocation } from '@docusaurus/router';
import {
  isActiveSidebarItem,
  useDocsSidebar,
} from '@docusaurus/plugin-content-docs/client';
import ElementNavigator from '@site/src/components/documentation/ElementNavigator';

function GroupLabel() {
  const { pathname } = useLocation();
  const sidebar = useDocsSidebar();
  const group = sidebar?.items.find(
    (item) => item.type === 'category' && isActiveSidebarItem(item, pathname),
  );

  if (!group || group.type !== 'category') {
    return null;
  }

  return <div className="doc-group-label">{group.label}</div>;
}

export default function DocItemContent(props: ComponentProps<typeof Original>) {
  return (
    <>
      <ElementNavigator />
      <GroupLabel />
      <Original {...props} />
    </>
  );
}
