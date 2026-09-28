import * as sharedAuth from '../../../../packages/shared-auth/src/jwt-payload.interface';
import {
  EVENTS_PUBLISH_SCOPE,
  INGEST_AUDIENCE,
  SERVICE_TOKEN_USE,
} from './service-token.contract';

/**
 * The ingest copy of the service-token vocabulary must equal the issuer's.
 *
 * orqentra-iam mints from packages/shared-auth's sibling copy in its own source tree, and
 * shared-auth states the platform contract. Both are asserted, so a rename on either side fails here
 * instead of turning every service token into a 401 the day S5 mounts the verifier.
 */
describe('service-token contract — ingest copy matches the platform contract', () => {
  it('matches @orqentra/shared-auth', () => {
    expect(INGEST_AUDIENCE).toBe(sharedAuth.TokenAudience.Ingest);
    expect(SERVICE_TOKEN_USE).toBe(sharedAuth.TokenUse.Service);
    expect(EVENTS_PUBLISH_SCOPE).toBe(sharedAuth.SERVICE_TOKEN_SCOPE);
  });

  it('matches orqentra-iam’s own minting vocabulary', async () => {
    const iam = await import('../../../orqentra-iam/src/auth/jwt/jwt-payload.interface');
    expect(INGEST_AUDIENCE).toBe(iam.TokenAudience.Ingest);
    expect(SERVICE_TOKEN_USE).toBe(iam.TokenUse.Service);
    expect(EVENTS_PUBLISH_SCOPE).toBe(iam.SERVICE_TOKEN_SCOPE);
  });

  it('does not share a value with any HUMAN audience', () => {
    expect(sharedAuth.HUMAN_TOKEN_AUDIENCES).not.toContain(INGEST_AUDIENCE);
  });
});
