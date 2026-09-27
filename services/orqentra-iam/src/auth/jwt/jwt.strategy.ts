import { Injectable, UnauthorizedException } from '@nestjs/common';
import { ConfigService } from '@nestjs/config';
import { PassportStrategy } from '@nestjs/passport';
import { ExtractJwt, Strategy } from 'passport-jwt';
import { HumanJwtPayload, TokenAudience, TokenUse } from './jwt-payload.interface.js';
import { ErrorCode } from '@orqentra/shared-types';

/**
 * A decoded JWT body BEFORE this service has checked anything about it.
 *
 * <h3>Every claim VALUE is `unknown`, and that is the whole point</h3>
 * <p>
 * What arrives here is whatever was inside a signed blob. jsonwebtoken has verified the
 * signature, the algorithm, `iss`, `aud`, and the numeric `exp`/`nbf` — and nothing else. It does
 * not look at `sub` unless `options.subject` is set, nor at `jti` unless `options.jwtid` is set,
 * and it never inspects a custom claim such as `org`, `role` or `token_use` at all. So the body
 * may carry missing claims, wrong primitive types, wrong literal values and unexpected extras.
 * </p>
 *
 * <p>
 * `Partial<HumanJwtPayload>` was tried here and is NOT honest: it makes properties optional while
 * preserving their value types, so it would still promise that a present `token_use` can only be
 * `'user'` — a promise this file's own tests disprove by signing `'service'`, `'User'`, `'USER'`
 * and `'user '` and requiring a 401 for each. A boundary type that contradicts the tests guarding
 * that boundary is worse than none: it makes the guards look statically unreachable, and a guard
 * that looks dead is a guard somebody deletes.
 * </p>
 *
 * <p>
 * Local and unexported on purpose: nothing outside this validator should be handling a
 * half-checked token.
 * </p>
 */
type UntrustedJwtBody = Readonly<Record<string, unknown>>;

/**
 * Passport strategy for RS256 JWT access tokens.
 *
 * - Tokens are extracted from the Authorization: Bearer header.
 * - Signature verification uses the RS256 public key loaded from JWT_PUBLIC_KEY.
 * - Validated payload is attached to request.user for downstream guards.
 * - Does NOT validate refresh tokens — those are handled separately.
 *
 * <h3>Why IAM validates an audience at all</h3>
 * <p>
 * IAM is both the issuer AND a resource server: logout and the whole MFA self-service surface are
 * authenticated user operations on tenant state. Without an audience check, a token minted for
 * orqentra-ingest — correctly signed, correct issuer, unexpired, carrying a real org — would
 * authenticate here. Validating the audience makes that a 401 during AUTHENTICATION, before any
 * guard, interceptor or authorization decision runs.
 * </p>
 */
@Injectable()
export class JwtStrategy extends PassportStrategy(Strategy, 'jwt') {
  constructor(config: ConfigService) {
    super({
      jwtFromRequest: ExtractJwt.fromAuthHeaderAsBearerToken(),
      ignoreExpiration: false,
      // RS256 is pinned. Never widen this list: accepting a second algorithm reintroduces
      // downgrade attacks, and accepting 'none' would make signatures optional.
      algorithms: ['RS256'],
      // Issuer is validated here too, so IAM's own protected endpoints reject a token minted
      // by anything else — the same contract orqentra-api enforces.
      issuer: config.getOrThrow<string>('JWT_ISSUER'),
      // THIS service's own identity, not the whole human audience set. A human token carries both
      // orqentra-api and orqentra-iam and satisfies this by membership; a service token addressed
      // to orqentra-ingest does not, and jsonwebtoken rejects it before validate() is reached.
      audience: TokenAudience.Iam,
      secretOrKey: config.getOrThrow<string>('JWT_PUBLIC_KEY').replace(/\\n/g, '\n'),
    });
  }

  /**
   * Turns an untrusted decoded body into a valid human token, or refuses it.
   *
   * The parameter is deliberately {@link UntrustedJwtBody}: every check below is a real runtime
   * check on data this service has not yet vouched for, not a formality the type system has
   * already settled.
   */
  validate(payload: UntrustedJwtBody): HumanJwtPayload {
    // token_use is checked as an EXACT literal, so 'Service', 'USER' or any other spelling fails —
    // and so does a token that carries no token_use at all, which is every token minted before
    // this claim existed. It is a second, independent reason to reject a machine token: audience
    // alone already does, and neither is allowed to be the only thing standing between the two
    // principal classes.
    if (payload.token_use !== TokenUse.User) {
      throw new UnauthorizedException({
        code: ErrorCode.AUTH_TOKEN_INVALID,
        message: 'Token payload is missing required claims',
      });
    }

    if (!payload.sub || !payload.org || !payload.role) {
      throw new UnauthorizedException({
        code: ErrorCode.AUTH_TOKEN_INVALID,
        message: 'Token payload is missing required claims',
      });
    }

    // The required claims have now been checked at runtime, so the untrusted body is asserted to
    // the valid contract. The assertion is deliberately visible rather than hidden in the
    // parameter type, because it is not free:
    //
    // PRE-EXISTING DEBT, NOT CLOSED HERE. `token_use` is established soundly by the exact literal
    // comparison above, but `sub`, `org` and `role` are only checked for TRUTHINESS, so a
    // correctly signed body carrying `org: {}` or `sub: 123` would pass and then be treated
    // downstream as a string. That is exactly how this validator behaved before the audience and
    // token_use checks were added — S1a does not widen it — and tightening it to real `typeof`
    // checks would change which tokens authenticate, so it needs its own decision.
    //
    // THE SAME OBJECT IS RETURNED, not a copy. Rebuilding it — even with a spread — would be a
    // behavioural change for no benefit: request.user would be a different reference, and any
    // claim not named in the literal would have to be re-listed to survive. Returning the
    // original keeps platform_role, amr, jti, iat, exp, iss and aud flowing through untouched.
    return payload as unknown as HumanJwtPayload;
  }
}
