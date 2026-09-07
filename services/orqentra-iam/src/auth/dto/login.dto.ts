import { IsEmail, IsNotEmpty, IsString, MaxLength } from 'class-validator';
import { COMPANY_NAME_MAX_LENGTH } from '../../common/company-name.js';

/**
 * Login identity as an end user knows it.
 *
 * companyName REPLACED organizationId. The UUID was never something a person could reasonably be
 * asked to type, and it is not what the field was ever for: the organization has always been a
 * SELECTOR here, not authority — an active organization_memberships row is what authorizes the
 * tenant claim, and that is unchanged.
 *
 * The name is deliberately NOT called `organization`: that would leave a caller guessing whether a
 * UUID, a slug or a display name is expected, and a login field is the wrong place for ambiguity.
 *
 * No UUID validator here any more. Length is bounded so an absurd payload is rejected before it
 * reaches normalization or the database, but the bound is ergonomic, not a security control — the
 * security properties live in the resolver and the unified failure contract.
 */
export class LoginDto {
  @IsString()
  @IsNotEmpty()
  @MaxLength(COMPANY_NAME_MAX_LENGTH)
  companyName!: string;

  @IsEmail()
  email!: string;

  @IsString()
  @IsNotEmpty()
  password!: string;
}
