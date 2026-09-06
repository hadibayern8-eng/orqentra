import { describe, it, expect } from 'vitest';
import {
  configurationUiState, isSecretConfigured, secretStateIsKnown,
  secretStatusMessage, blockedReasonMessage, adoptionStateLabel,
} from '@/auth/connectorConfigurationState';
import type {
  AdoptionState, ConfigurationResponse, SecretsStatus,
} from '@/types/connectorConfiguration';

/**
 * THE OWNERSHIP-STATE UI POLICY.
 *
 * Kept as a pure module rather than logic inside the component, because what the dashboard is
 * allowed to offer in each state is the security-relevant half and deserves to be asserted
 * directly rather than through rendered DOM.
 *
 * These tests never RE-DERIVE ownership — they feed in the state the server named and assert what
 * the UI does with it. A test that computed the state itself would agree with a broken mapping for
 * the same reason the mapping was broken.
 */
function config(overrides: Partial<ConfigurationResponse> = {}): ConfigurationResponse {
  return {
    connector_id: 'c1',
    source_system: 'odoo',
    provider_schema_version: 1,
    configuration_schema_version: 1,
    configuration_revision: 1,
    verified_configuration_revision: 1,
    configuration_verified: true,
    adoption_state: 'generic_active',
    recovery_required: false,
    values: {},
    secrets_status: 'available',
    secrets: [{ key: 'api_key', configured: true }],
    ...overrides,
  };
}

describe('ownership state → what the UI may offer', () => {
  /**
   * The two legacy states are READ-ONLY, and the candidate is the one that matters most: it is
   * still EXECUTING on its legacy configuration, and legacy execution and the generic document
   * share one credential. Offering a secret change there would move the credential underneath
   * something live.
   */
  it.each([
    ['legacy_managed' as AdoptionState],
    ['legacy_adoption_candidate' as AdoptionState],
  ])('%s is read-only and forbids secret changes', state => {
    const ui = configurationUiState(config({ adoption_state: state }));

    expect(ui.editable).toBe(false);
    expect(ui.secretsMutable).toBe(false);
    expect(ui.verified).toBe(false);
  });

  it('legacy_managed explains that adoption is a controlled operator step', () => {
    const ui = configurationUiState(config({ adoption_state: 'legacy_managed' }));
    expect(ui.headline).toContain('Legacy configuration');
    expect(ui.detail).toContain('controlled operator step');
  });

  /** The mirror of the candidate: identical columns server-side, opposite UI meaning. */
  it.each([
    ['generic_initial_unverified' as AdoptionState],
    ['generic_unverified_update' as AdoptionState],
    ['generic_active' as AdoptionState],
    ['unconfigured' as AdoptionState],
  ])('%s is editable', state => {
    const ui = configurationUiState(config({ adoption_state: state }));
    expect(ui.editable).toBe(true);
    expect(ui.secretsMutable).toBe(true);
  });

  it('only generic_active reports the current configuration as verified', () => {
    const states: AdoptionState[] = [
      'legacy_managed', 'legacy_adoption_candidate', 'generic_initial_unverified',
      'generic_unverified_update', 'unconfigured',
    ];
    for (const state of states) {
      expect(configurationUiState(config({ adoption_state: state })).verified).toBe(false);
    }
    expect(configurationUiState(config({ adoption_state: 'generic_active' })).verified).toBe(true);
  });

  it('unverified states tell the user that Test Connection is the way forward', () => {
    for (const state of ['generic_initial_unverified', 'generic_unverified_update'] as AdoptionState[]) {
      const ui = configurationUiState(config({ adoption_state: state }));
      expect(ui.detail).toContain('Test Connection');
      expect(ui.tone).toBe('warning');
      expect(ui.testable).toBe(true);
    }
  });

  /**
   * RECOVERY OUTRANKS EVERY OWNERSHIP STATE, mirroring the server's own precedence. A connector can
   * be generic_active AND blocked, and offering Save or Test there would invite a guaranteed
   * refusal.
   */
  it.each([
    ['generic_active' as AdoptionState],
    ['legacy_managed' as AdoptionState],
    ['unconfigured' as AdoptionState],
  ])('recovery_required disables everything, whatever the ownership (%s)', state => {
    const ui = configurationUiState(
      config({ adoption_state: state, recovery_required: true }),
    );

    expect(ui.editable).toBe(false);
    expect(ui.secretsMutable).toBe(false);
    expect(ui.testable).toBe(false);
    expect(ui.tone).toBe('warning');
  });

  /** The explanation must be safe: no Vault, no mutation id, no internal vocabulary. */
  it('the recovery explanation exposes no internals', () => {
    const ui = configurationUiState(config({ recovery_required: true }));
    const text = `${ui.headline} ${ui.detail}`.toLowerCase();

    for (const forbidden of ['vault', 'mutation', 'marker', 'cas', 'credential_ref', 'revision']) {
      expect(text).not.toContain(forbidden);
    }
  });

  it('labels every state', () => {
    const states: AdoptionState[] = [
      'legacy_managed', 'legacy_adoption_candidate', 'generic_initial_unverified',
      'generic_unverified_update', 'generic_active', 'unconfigured',
    ];
    for (const s of states) expect(adoptionStateLabel(s)).not.toBe('Unknown');
  });
});

describe('authoritative secret state', () => {
  /**
   * The ONLY source. `credentials_configured` was removed from the connector response precisely
   * because reference presence is not secret presence.
   */
  it('reports configured only when the store actually answered', () => {
    expect(isSecretConfigured(config(), 'api_key')).toBe(true);

    expect(
      isSecretConfigured(
        config({ secrets_status: 'available', secrets: [{ key: 'api_key', configured: false }] }),
        'api_key',
      ),
    ).toBe(false);
  });

  /**
   * "We could not check" must never be rendered as "there is none" — one sends an operator to
   * investigate, the other to reconfigure.
   */
  it.each([
    ['unavailable' as SecretsStatus],
    ['credential_reference_invalid' as SecretsStatus],
    ['recovery_required' as SecretsStatus],
  ])('%s is never reported as configured, and is never mistaken for not_configured', status => {
    const c = config({ secrets_status: status, secrets: null });

    expect(isSecretConfigured(c, 'api_key')).toBe(false);
    expect(secretStateIsKnown(c)).toBe(false);
    expect(secretStatusMessage(c)).not.toBeNull();
  });

  it('not_configured is a KNOWN state and needs no warning', () => {
    const c = config({ secrets_status: 'not_configured', secrets: [{ key: 'api_key', configured: false }] });

    expect(secretStateIsKnown(c)).toBe(true);
    expect(secretStatusMessage(c)).toBeNull();
    expect(isSecretConfigured(c, 'api_key')).toBe(false);
  });
});

describe('blocked_reason', () => {
  /** Branch on the stable code, never on the human-readable error text. */
  it.each([
    ['unconfigured'], ['not_verified'], ['recovery_required'],
    ['schema_unsupported'], ['credential_invalid'],
  ])('%s has its own safe message', reason => {
    const message = blockedReasonMessage(reason);
    expect(message).not.toBe('This connector cannot run in its current state.');
    expect(message.toLowerCase()).not.toContain('vault');
  });

  it('falls back safely for an unknown reason rather than echoing it', () => {
    expect(blockedReasonMessage('something_new')).toBe(
      'This connector cannot run in its current state.',
    );
    expect(blockedReasonMessage(null)).toBe('This connector cannot run in its current state.');
  });
});
