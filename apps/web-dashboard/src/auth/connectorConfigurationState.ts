import type { AdoptionState, ConfigurationResponse } from '@/types/connectorConfiguration';

/**
 * WHAT THE UI MAY OFFER, given the ownership state the SERVER reported.
 *
 * THIS DOES NOT RE-DERIVE OWNERSHIP. The backend decides that from one row version — four durable
 * columns plus the presence of the frozen legacy snapshot — and re-computing any part of it here
 * would be a second implementation of the rule that can drift from the first. This maps a state the
 * server named onto what the dashboard renders, and nothing more.
 *
 * ROLE vs STATE, kept distinct exactly as D3D-C settled it:
 *   role forbids it   -> the control is NOT RENDERED
 *   role allows it,
 *   state prevents it -> the control renders DISABLED with a reason the user can act on
 *
 * So everything here is STATE. Role gating stays in `useConnectorPermissions`.
 */
export interface ConfigurationUiState {
  /** May the form be edited and saved at all in this state? */
  editable: boolean;
  /** May secrets be Set or Cleared? Frozen candidates share one credential with live execution. */
  secretsMutable: boolean;
  /** Is an ordinary Test Connection meaningful here? */
  testable: boolean;
  /** Has the CURRENT revision been proven end to end? */
  verified: boolean;
  /** Short, safe explanation of the state. Never mentions Vault, mutation ids or internals. */
  headline: string;
  /** Longer guidance, or null when the state needs none. */
  detail: string | null;
  /** Severity for the badge. */
  tone: 'neutral' | 'info' | 'warning';
}

const STATE_LABELS: Record<AdoptionState, string> = {
  legacy_managed: 'Legacy configuration',
  legacy_adoption_candidate: 'Adopted — awaiting verification',
  generic_initial_unverified: 'Not verified',
  generic_unverified_update: 'Changes not verified',
  generic_active: 'Verified',
  unconfigured: 'Not configured',
};

export function adoptionStateLabel(state: AdoptionState): string {
  return STATE_LABELS[state] ?? 'Unknown';
}

export function configurationUiState(configuration: ConfigurationResponse): ConfigurationUiState {
  // RECOVERY OUTRANKS EVERYTHING, mirroring the server's own precedence. A credential change is in
  // flight and its outcome is not settled, so nothing may be edited or exercised until an operator
  // resolves it — whatever the ownership underneath happens to be.
  if (configuration.recovery_required) {
    return {
      editable: false,
      secretsMutable: false,
      testable: false,
      verified: false,
      headline: 'Credential change in progress',
      detail:
        'A credential change for this connector has not finished. Configuration and connection ' +
        'tests are unavailable until an administrator resolves it.',
      tone: 'warning',
    };
  }

  switch (configuration.adoption_state) {
    case 'legacy_managed':
      // Editing here would be an ownership transition, and those are deliberate operator actions
      // performed out of band — never something an ordinary Save quietly does.
      return {
        editable: false,
        secretsMutable: false,
        testable: true,
        verified: false,
        headline: 'Legacy configuration — awaiting controlled adoption',
        detail:
          'This connector still uses its original configuration. Adoption into the generic ' +
          'configuration system is performed as a controlled operator step; until then its ' +
          'settings are shown read-only and it continues to run normally.',
        tone: 'info',
      };

    case 'legacy_adoption_candidate':
      // FROZEN, and the reason is not cosmetic: this connector is still EXECUTING on its legacy
      // configuration, and legacy execution and the generic document share one credential. A secret
      // change here would move the credential underneath something that is live.
      return {
        editable: false,
        secretsMutable: false,
        testable: true,
        verified: false,
        headline: 'Adopted — awaiting verification',
        detail:
          'This connector has been adopted but not yet verified, so its configuration is frozen ' +
          'while it continues to run on its previous settings. Verification is a controlled ' +
          'operator step.',
        tone: 'info',
      };

    case 'generic_initial_unverified':
      return {
        editable: true,
        secretsMutable: true,
        testable: true,
        verified: false,
        headline: 'Saved, not yet verified',
        detail:
          'This configuration has been saved but never proven against the live system. Run Test ' +
          'Connection to verify it — syncs and discovery stay paused until then.',
        tone: 'warning',
      };

    case 'generic_unverified_update':
      return {
        editable: true,
        secretsMutable: true,
        testable: true,
        verified: false,
        headline: 'Changes not verified',
        detail:
          'The configuration changed since it was last verified. Run Test Connection to verify ' +
          'it — syncs and discovery are paused until then.',
        tone: 'warning',
      };

    case 'generic_active':
      return {
        editable: true,
        secretsMutable: true,
        testable: true,
        verified: true,
        headline: 'Verified',
        detail: null,
        tone: 'neutral',
      };

    case 'unconfigured':
    default:
      return {
        editable: true,
        secretsMutable: true,
        testable: false,
        verified: false,
        headline: 'Not configured',
        detail: 'Enter this connector’s connection details to configure it.',
        tone: 'info',
      };
  }
}

/**
 * Stable, machine-readable reasons an operation was refused by connector STATE.
 *
 * Branch on these, never on the human-readable `error` text — that is prose for a person and is
 * free to change wording without notice.
 */
export type BlockedReason =
  | 'unconfigured'
  | 'not_verified'
  | 'recovery_required'
  | 'schema_unsupported'
  | 'credential_invalid';

const BLOCKED_MESSAGES: Record<BlockedReason, string> = {
  unconfigured: 'This connector has no configuration yet.',
  not_verified:
    'The current configuration has not been verified. Run Test Connection first.',
  recovery_required:
    'A credential change for this connector has not finished. An administrator must resolve it.',
  schema_unsupported:
    'This connector’s stored configuration was written for a different version and must be ' +
    'saved again before it can run.',
  credential_invalid:
    'This connector’s credential could not be used. Check its configuration.',
};

/** Safe explanation for a blocked run. Falls back without ever echoing internal error text. */
export function blockedReasonMessage(reason: string | null | undefined): string {
  if (reason && reason in BLOCKED_MESSAGES) {
    return BLOCKED_MESSAGES[reason as BlockedReason];
  }
  return 'This connector cannot run in its current state.';
}

/**
 * Whether stored secret material genuinely exists for a declared field.
 *
 * AUTHORITATIVE, and deliberately not `credentials_configured` — that field was REMOVED from the
 * connector response in D5 because it meant "a credential reference string exists", which the
 * server now derives at registration and is therefore true for every connector from birth. Only
 * the configuration response can answer this, because only it asks the credential store.
 */
export function isSecretConfigured(
  configuration: ConfigurationResponse,
  key: string,
): boolean {
  if (configuration.secrets_status !== 'available') return false;
  return configuration.secrets?.some(s => s.key === key && s.configured) ?? false;
}

/** Whether the secret state is knowable at all right now. */
export function secretStateIsKnown(configuration: ConfigurationResponse): boolean {
  return (
    configuration.secrets_status === 'available' ||
    configuration.secrets_status === 'not_configured'
  );
}

/** Safe wording for a secret state that could not be determined. */
export function secretStatusMessage(configuration: ConfigurationResponse): string | null {
  switch (configuration.secrets_status) {
    case 'unavailable':
      return 'Stored credentials could not be checked right now. This does not mean none are set.';
    case 'credential_reference_invalid':
      return 'This connector’s credential configuration is invalid and needs investigation.';
    case 'recovery_required':
      return 'A credential change is in progress, so stored credentials cannot be checked.';
    default:
      return null;
  }
}
