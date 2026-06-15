import { Injectable, Logger } from '@nestjs/common';
import { JoinEntry, NormalizedEventShape } from './interfaces/join-entry.interface';
import { AnomalyEvent } from './interfaces/anomaly-event.interface';

/**
 * In-memory join window that pairs normalized events with their anomaly scores.
 *
 * Production implementation: this will be backed by Redis using HSET per event_id
 * with a TTL of (JOIN_WINDOW_MS + 5000)ms, so the window survives service restarts.
 * Placeholder: uses an in-memory Map — safe for single-instance development.
 *
 * Called only for the join path:
 *   - receiveNormalized: on every orqentra.normalized.events message
 *   - receiveAnomaly:    on every orqentra.ai.anomalies message
 *   - drainComplete:     polled every BATCH_MAX_AGE_MS (100ms)
 *   - drainTimedOut:     polled every 5000ms
 */
@Injectable()
export class JoinService {
  private readonly logger = new Logger(JoinService.name);
  private readonly window = new Map<string, JoinEntry>();

  receiveNormalized(eventId: string, normalized: NormalizedEventShape): void {
    const existing = this.window.get(eventId);
    if (existing) {
      existing.normalized = normalized;
      if (existing.normalizedAt === 0) {
        existing.normalizedAt = Date.now();
      }
    } else {
      this.window.set(eventId, {
        normalized,
        anomaly: null,
        normalizedAt: Date.now(),
      });
    }
    this.logger.debug(
      JSON.stringify({
        msg: 'Join window: normalized received',
        event_id: eventId,
        organization_id: normalized.organization_id,
        pending_count: this.window.size,
      }),
    );
  }

  receiveAnomaly(eventId: string, anomaly: AnomalyEvent): void {
    const existing = this.window.get(eventId);
    if (existing) {
      existing.anomaly = anomaly;
    } else {
      // Anomaly arrived before normalized — store and wait
      this.window.set(eventId, {
        normalized: null,
        anomaly,
        normalizedAt: 0,
      });
    }
    this.logger.debug(
      JSON.stringify({
        msg: 'Join window: anomaly received',
        event_id: eventId,
        pending_count: this.window.size,
      }),
    );
  }

  /**
   * Returns all entries where both normalized and anomaly are present.
   * Removes matched entries from the window.
   */
  drainComplete(): JoinEntry[] {
    const ready: JoinEntry[] = [];
    for (const [id, entry] of this.window) {
      if (entry.normalized !== null && entry.anomaly !== null) {
        ready.push(entry);
        this.window.delete(id);
      }
    }
    return ready;
  }

  /**
   * Returns normalized events that have waited longer than windowMs without receiving an anomaly.
   * These will be written to ClickHouse with null anomaly fields (join_complete = false).
   * Removes timed-out entries from the window.
   */
  drainTimedOut(windowMs: number): JoinEntry[] {
    const now = Date.now();
    const timedOut: JoinEntry[] = [];
    for (const [id, entry] of this.window) {
      const isTimedOut =
        entry.normalized !== null &&
        entry.anomaly === null &&
        entry.normalizedAt > 0 &&
        now - entry.normalizedAt >= windowMs;

      if (isTimedOut) {
        timedOut.push(entry);
        this.window.delete(id);
        this.logger.log(
          JSON.stringify({
            msg: 'Join window: timed out — writing with null anomaly fields',
            event_id: id,
            organization_id: entry.normalized?.organization_id,
            age_ms: now - entry.normalizedAt,
          }),
        );
      }
    }
    return timedOut;
  }

  pendingCount(): number {
    return this.window.size;
  }
}
