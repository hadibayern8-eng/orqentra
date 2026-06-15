import {
  makeStyles,
  tokens,
  Text,
  Breadcrumb,
  BreadcrumbItem,
  BreadcrumbButton,
  BreadcrumbDivider,
} from '@fluentui/react-components';
import { Link } from 'react-router-dom';
import type { PageMeta } from '@/types/ui';

const useStyles = makeStyles({
  header: {
    paddingBottom: '20px',
    borderBottom: `1px solid ${tokens.colorNeutralStroke1}`,
    marginBottom: '24px',
  },
  breadcrumbRow: {
    marginBottom: '6px',
  },
  titleRow: {
    display: 'flex',
    alignItems: 'baseline',
    gap: '12px',
    flexWrap: 'wrap',
  },
  title: {
    fontSize: '22px',
    fontWeight: '600',
    lineHeight: '1.3',
    color: tokens.colorNeutralForeground1,
  },
  subtitle: {
    fontSize: '13px',
    color: tokens.colorNeutralForeground3,
  },
});

export function PageHeader({ title, subtitle, breadcrumbs }: PageMeta) {
  const styles = useStyles();

  return (
    <header className={styles.header}>
      {breadcrumbs && breadcrumbs.length > 0 && (
        <div className={styles.breadcrumbRow}>
          <Breadcrumb size="small">
            {breadcrumbs.map((crumb, index) => (
              <span key={crumb.label} style={{ display: 'inline-flex', alignItems: 'center' }}>
                <BreadcrumbItem>
                  {crumb.path ? (
                    <Link to={crumb.path} style={{ textDecoration: 'none', color: 'inherit' }}>
                      <BreadcrumbButton>{crumb.label}</BreadcrumbButton>
                    </Link>
                  ) : (
                    <BreadcrumbButton current>{crumb.label}</BreadcrumbButton>
                  )}
                </BreadcrumbItem>
                {index < breadcrumbs.length - 1 && <BreadcrumbDivider />}
              </span>
            ))}
          </Breadcrumb>
        </div>
      )}
      <div className={styles.titleRow}>
        <Text as="h1" className={styles.title}>{title}</Text>
        {subtitle && <Text className={styles.subtitle}>{subtitle}</Text>}
      </div>
    </header>
  );
}
