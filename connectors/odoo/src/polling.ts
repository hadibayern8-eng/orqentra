/**
 * Odoo polling loop.
 *
 * Fires every polling_interval_sec (default 300 s / 5 minutes).
 * Incremental sync via the `since` checkpoint (ISO timestamp of last successful run).
 *
 * Rules:
 * - Credentials are resolved from Vault at the start of each poll cycle.
 * - Events are POSTed to orqentra-ingest, which publishes to orqentra.raw.events.*.
 * - This layer never writes to databases or calls AI services.
 * - Kafka publishing happens inside orqentra-ingest, not here.
 * - The API key must never be logged.
 */

import { resolveCredentials } from './auth';
import {
  fetchSaleOrders,
  fetchInventoryBelowThreshold,
  fetchDelayedPurchaseOrders,
  fetchOverdueInvoices,
  fetchFailedPayments,
  fetchSyncFailureLogs,
  fetchDelayedDeliveries,
  fetchStockMismatches,
  type PollOptions,
} from './client';
import { IngestClient } from './ingest-client';
import { mapToRawEvent, type MapperContext, type OdooRawEvent } from './mapper';

export interface PollingConfig {
  connectorId: string;
  organizationId: string;
  vaultRef: string;
  ingestBaseUrl: string;
  apiKey: string;
  intervalMs: number;
}

/**
 * Runs one complete poll cycle: fetches all event types from Odoo and
 * submits each mapped raw event to orqentra-ingest.
 *
 * @param config - Runtime connector configuration
 * @param since  - ISO timestamp of the last successful sync (incremental)
 * @returns      - ISO timestamp to use as checkpoint for the next cycle
 */
export async function runPollCycle(config: PollingConfig, since?: string): Promise<string> {
  const ctx: MapperContext = {
    connector_id: config.connectorId,
    organization_id: config.organizationId,
  };

  const ingest = new IngestClient({
    ingestUrl: config.ingestBaseUrl,
    apiKey: config.apiKey,
  });

  const creds = await resolveCredentials(config.vaultRef);
  const opts: PollOptions = { since };

  const fetches = await Promise.allSettled([
    fetchSaleOrders(creds, opts).then((records) =>
      records.map((r) => mapToRawEvent({ eventType: 'order_created', record: r }, ctx))),
    fetchInventoryBelowThreshold(creds, opts).then((records) =>
      records.map((r) => mapToRawEvent({ eventType: 'inventory_threshold', record: r }, ctx))),
    fetchDelayedPurchaseOrders(creds, opts).then((records) =>
      records.map((r) => mapToRawEvent({ eventType: 'supplier_delay', record: r }, ctx))),
    fetchOverdueInvoices(creds, opts).then((records) =>
      records.map((r) => mapToRawEvent({ eventType: 'invoice_overdue', record: r }, ctx))),
    fetchFailedPayments(creds, opts).then((records) =>
      records.map((r) => mapToRawEvent({ eventType: 'payment_failed', record: r }, ctx))),
    fetchSyncFailureLogs(creds, opts).then((records) =>
      records.map((r) => mapToRawEvent({ eventType: 'sync_failure', record: r }, ctx))),
    fetchDelayedDeliveries(creds, opts).then((records) =>
      records.map((r) => mapToRawEvent({ eventType: 'delivery_delay', record: r }, ctx))),
    fetchStockMismatches(creds, opts).then((records) =>
      records.map((r) => mapToRawEvent({ eventType: 'stock_mismatch', record: r }, ctx))),
  ]);

  const allEvents: OdooRawEvent[] = [];
  for (const result of fetches) {
    if (result.status === 'fulfilled') {
      allEvents.push(...result.value);
    } else {
      console.error(
        JSON.stringify({
          msg: 'Fetch failed during poll cycle',
          connector_id: config.connectorId,
          error: String(result.reason),
        }),
      );
    }
  }

  if (allEvents.length > 0) {
    const sendResults = await ingest.sendBatch(allEvents);
    for (const r of sendResults) {
      if (r.status === 'rejected') {
        console.error(
          JSON.stringify({
            msg: 'Ingest send failed',
            connector_id: config.connectorId,
            error: String(r.reason),
          }),
        );
      }
    }
  }

  return new Date().toISOString();
}

/**
 * Starts the recurring poll loop. Returns a stop function.
 */
export function startPolling(config: PollingConfig): () => void {
  let lastSync: string | undefined;
  const timer = setInterval(() => {
    void runPollCycle(config, lastSync)
      .then((checkpoint) => {
        lastSync = checkpoint;
      })
      .catch((err: unknown) => {
        console.error(
          JSON.stringify({
            msg: 'Poll cycle failed',
            connector_id: config.connectorId,
            error: String(err),
          }),
        );
      });
  }, config.intervalMs);

  return () => clearInterval(timer);
}
