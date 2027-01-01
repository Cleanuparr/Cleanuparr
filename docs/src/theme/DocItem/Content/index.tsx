import type { ComponentProps } from 'react';
import Original from '@theme-original/DocItem/Content';
import { useLocation } from '@docusaurus/router';
import {
  isActiveSidebarItem,
  useDocsSidebar,
  type SidebarItem,
} from '@docusaurus/plugin-content-docs/client';
import ElementNavigator from '@site/src/components/documentation/ElementNavigator';

function GroupLabel() {
  const { pathname } = useLocation();
  const sidebar = useDocsSidebar();
  const group = sidebar?.items.find(
    (item: SidebarItem): item is Extract<SidebarItem, { type: 'category' }> =>
      item.type === 'category' && isActiveSidebarItem(item, pathname),
  );

  if (!group) {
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
