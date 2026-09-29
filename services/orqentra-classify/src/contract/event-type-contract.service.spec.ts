import { readFileSync } from 'node:fs';
import { join } from 'node:path';
import { EventTypeContract, EventTypeContractService } from './event-type-contract.service';

/** The real service with its placeholder lookup replaced by a given contract. */
function withContract(contract: EventTypeContract | null): EventTypeContractService {
  const svc = new EventTypeContractService();
  (svc as unknown as { lookupContract: () => Promise<EventTypeContract | null> }).lookupContract = async () => contract;
  return svc;
}

const declared = (types: string[]): EventTypeContract => ({
  connector_id: 'conn-1', organization_id: 'org-1', declared_event_types: types,
});

describe('EventTypeContractService — matching a SOURCE EVENT TYPE (not source_raw)', () => {
  it('an exactly declared event type is declared', async () => {
    const svc = withContract(declared(['customer_snapshot', 'sales_order_upserted']));
    await expect(svc.isEventTypeDeclared('conn-1', 'org-1', 'sales_order_upserted')).resolves.toBe(true);
  });

  it('matching is ordinal: a different case is NOT declared', async () => {
    const svc = withContract(declared(['sales_order_upserted']));
    await expect(svc.isEventTypeDeclared('conn-1', 'org-1', 'Sales_Order_Upserted')).resolves.toBe(false);
    await expect(svc.isEventTypeDeclared('conn-1', 'org-1', 'SALES_ORDER_UPSERTED')).resolves.toBe(false);
  });

  it('no trimming: surrounding whitespace is NOT declared', async () => {
    const svc = withContract(declared(['sales_order_upserted']));
    await expect(svc.isEventTypeDeclared('conn-1', 'org-1', ' sales_order_upserted')).resolves.toBe(false);
    await expect(svc.isEventTypeDeclared('conn-1', 'org-1', 'sales_order_upserted ')).resolves.toBe(false);
  });

  it('an unrelated event type is not declared', async () => {
    const svc = withContract(declared(['customer_snapshot']));
    await expect(svc.isEventTypeDeclared('conn-1', 'org-1', 'vendor_snapshot')).resolves.toBe(false);
  });

  it('a record reference such as source_raw never matches a declared type', async () => {
    const svc = withContract(declared(['customer_snapshot']));
    await expect(svc.isEventTypeDeclared('conn-1', 'org-1', 'Customer: Acme')).resolves.toBe(false);
  });

  it('a missing event type (null) is NOT declared when declarations exist', async () => {
    const svc = withContract(declared(['customer_snapshot']));
    await expect(svc.isEventTypeDeclared('conn-1', 'org-1', null)).resolves.toBe(false);
  });

  it('empty declarations stay permissive (current behaviour)', async () => {
    const svc = withContract(declared([]));
    await expect(svc.isEventTypeDeclared('conn-1', 'org-1', 'anything')).resolves.toBe(true);
    await expect(svc.isEventTypeDeclared('conn-1', 'org-1', null)).resolves.toBe(true);
  });

  it('no contract found stays permissive (current behaviour)', async () => {
    const svc = withContract(null);
    await expect(svc.isEventTypeDeclared('conn-1', 'org-1', 'anything')).resolves.toBe(true);
    await expect(svc.isEventTypeDeclared('conn-1', 'org-1', null)).resolves.toBe(true);
  });

  it('the REAL placeholder lookup is still permissive: global enforcement is not active', async () => {
    const svc = new EventTypeContractService();
    await expect(svc.isEventTypeDeclared('conn-1', 'org-1', 'never_declared_anywhere')).resolves.toBe(true);
    await expect(svc.isEventTypeDeclared('conn-1', 'org-1', null)).resolves.toBe(true);
  });

  it('the event-type path is source-neutral: no connector names or connector event families', () => {
    const src = (f: string) => readFileSync(join(__dirname, f), 'utf8').toLowerCase();
    for (const code of [src('event-type-contract.service.ts'), src('../classification/event-type-carrier.ts')]) {
      for (const forbidden of ['odoo', 'businesscentral', 'business_central', 'sales_order_upserted', 'inventory_ledger_entry_upserted']) {
        expect(code).not.toContain(forbidden);
      }
    }
  });
});
