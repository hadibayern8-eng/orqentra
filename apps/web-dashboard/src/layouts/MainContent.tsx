import { makeStyles, tokens } from '@fluentui/react-components';
import { Outlet } from 'react-router-dom';
import { sidebarWidth, topBarHeight } from '@/theme/tokens';
import type { JSX } from 'react';

interface MainContentProps {
  sidebarCollapsed: boolean;
  children?: JSX.Element;
}

const useStyles = makeStyles({
  main: {
    transition: 'margin-left 0.2s ease',
    minHeight: '100vh',
    backgroundColor: tokens.colorNeutralBackground1,
    paddingTop: `${topBarHeight}px`,
  },
  mainExpanded: {
    marginLeft: `${sidebarWidth.expanded}px`,
  },
  mainCollapsed: {
    marginLeft: `${sidebarWidth.collapsed}px`,
  },
  canvas: {
    padding: '24px',
    maxWidth: '1440px',
  },
});

export function MainContent({ sidebarCollapsed }: MainContentProps) {
  const styles = useStyles();
  return (
    <main
      className={`${styles.main} ${sidebarCollapsed ? styles.mainCollapsed : styles.mainExpanded}`}
      id="main-content"
      aria-label="Main content"
    >
      <div className={styles.canvas}>
        <Outlet />
      </div>
    </main>
  );
}
