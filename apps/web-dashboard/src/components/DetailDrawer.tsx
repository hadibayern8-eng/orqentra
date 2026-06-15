import {
  makeStyles,
  tokens,
  Text,
  Button,
  Drawer,
  DrawerHeader,
  DrawerHeaderTitle,
  DrawerBody,
  DrawerFooter,
} from '@fluentui/react-components';
import { DismissRegular } from '@fluentui/react-icons';
import type { JSX } from 'react';

interface DetailDrawerProps {
  open: boolean;
  onClose: () => void;
  title: string;
  subtitle?: string;
  children: JSX.Element | JSX.Element[];
  footerActions?: JSX.Element;
}

const useStyles = makeStyles({
  header: {
    borderBottom: `1px solid ${tokens.colorNeutralStroke1}`,
    paddingBottom: '16px',
  },
  subtitle: {
    fontSize: '12px',
    color: tokens.colorNeutralForeground3,
    marginTop: '2px',
  },
  body: {
    padding: '20px',
    overflowY: 'auto',
  },
  footer: {
    borderTop: `1px solid ${tokens.colorNeutralStroke1}`,
    padding: '12px 20px',
    display: 'flex',
    gap: '8px',
    justifyContent: 'flex-end',
  },
});

export function DetailDrawer({
  open,
  onClose,
  title,
  subtitle,
  children,
  footerActions,
}: DetailDrawerProps) {
  const styles = useStyles();

  return (
    <Drawer
      type="overlay"
      position="end"
      size="medium"
      open={open}
      onOpenChange={(_, { open: isOpen }) => { if (!isOpen) onClose(); }}
    >
      <DrawerHeader className={styles.header}>
        <DrawerHeaderTitle
          action={
            <Button
              appearance="subtle"
              icon={<DismissRegular />}
              onClick={onClose}
              aria-label="Close panel"
            />
          }
        >
          {title}
        </DrawerHeaderTitle>
        {subtitle && <Text className={styles.subtitle}>{subtitle}</Text>}
      </DrawerHeader>

      <DrawerBody className={styles.body}>{children}</DrawerBody>

      {footerActions && (
        <DrawerFooter className={styles.footer}>{footerActions}</DrawerFooter>
      )}
    </Drawer>
  );
}
