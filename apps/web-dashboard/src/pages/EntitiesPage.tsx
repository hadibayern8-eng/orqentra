import { useCallback, useState } from 'react';
import { Tab, TabList, makeStyles } from '@fluentui/react-components';
import { LockClosedRegular } from '@fluentui/react-icons';
import { PageHeader } from '@/components/PageHeader';
import { EmptyState } from '@/components/EmptyState';
import { EntityRegistry } from '@/components/entities/EntityRegistry';
import { MergeReviewQueue } from '@/components/entities/MergeReviewQueue';
import { useEntityPermissions } from '@/hooks/useEntityPermissions';

const useStyles = makeStyles({
  tabs: { marginBottom: '20px' },
});

type View = 'entities' | 'proposals';

/**
 * Entities (Build Order Step 13, S13-7): the canonical entity registry and the merge-proposal review queue, over the
 * five S13-6 routes and nothing else.
 *
 * EntityRead (admin, analyst) sees both views; EntityManage (admin) additionally gets Approve / Reject on pending
 * proposals. Any other role gets no functional surface and no request is made. This is UX: the API's EntityRead /
 * EntityManage policies are the authority.
 *
 * Deliberately absent: entity create / edit / delete, manual alias or manual merge controls, and any dependency-graph
 * view (S13-G waits for the Step 12 graph engine).
 */
export function EntitiesPage() {
  const styles = useStyles();
  const { canRead, canManage } = useEntityPermissions();
  const [view, setView] = useState<View>('entities');
  const [entitiesRefresh, setEntitiesRefresh] = useState(0);
  const onEntitiesChanged = useCallback(() => setEntitiesRefresh(n => n + 1), []);

  const header = (
    <PageHeader
      title="Entities"
      subtitle="Canonical entity registry and merge review"
      breadcrumbs={[{ label: 'Overview', path: '/' }, { label: 'Entities' }]}
    />
  );

  if (!canRead) {
    return (
      <>
        {header}
        <div data-testid="entities-no-access">
          <EmptyState
            icon={<LockClosedRegular style={{ fontSize: 40 }} />}
            heading="Entities are not available to your role"
            body="The entity registry is available to analysts and administrators. Ask an administrator if you need access."
          />
        </div>
      </>
    );
  }

  return (
    <>
      {header}
      <TabList
        className={styles.tabs}
        selectedValue={view}
        onTabSelect={(_, d) => setView(d.value as View)}
        aria-label="Entities views"
      >
        <Tab value="entities" id="entities-tab-registry" aria-controls="entities-panel-registry" data-testid="entities-tab-registry">
          Entities
        </Tab>
        <Tab value="proposals" id="entities-tab-proposals" aria-controls="entities-panel-proposals" data-testid="entities-tab-proposals">
          Merge review
        </Tab>
      </TabList>

      {/* Both panels stay mounted so filters and loaded pages survive switching views; the inactive one is hidden. */}
      <div role="tabpanel" id="entities-panel-registry" aria-labelledby="entities-tab-registry" hidden={view !== 'entities'}>
        <EntityRegistry refreshToken={entitiesRefresh} />
      </div>
      <div role="tabpanel" id="entities-panel-proposals" aria-labelledby="entities-tab-proposals" hidden={view !== 'proposals'}>
        <MergeReviewQueue canManage={canManage} onEntitiesChanged={onEntitiesChanged} />
      </div>
    </>
  );
}
