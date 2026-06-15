import { useState } from 'react';
import { TopCommandBar } from './TopCommandBar';
import { Sidebar } from './Sidebar';
import { MainContent } from './MainContent';

export function AppShell() {
  const [sidebarCollapsed, setSidebarCollapsed] = useState(false);

  return (
    <>
      <TopCommandBar
        sidebarCollapsed={sidebarCollapsed}
        onToggleSidebar={() => setSidebarCollapsed((v) => !v)}
      />
      <Sidebar collapsed={sidebarCollapsed} />
      <MainContent sidebarCollapsed={sidebarCollapsed} />
    </>
  );
}
