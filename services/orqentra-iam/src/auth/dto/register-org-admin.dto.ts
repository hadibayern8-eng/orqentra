import { IsEmail, IsNotEmpty, IsString, MinLength } from 'class-validator';
import { IsPostgresUuid } from '../../common/validators/is-postgres-uuid.validator.js';

export class RegisterOrgAdminDto {
  @IsPostgresUuid()
  organizationId!: string;

  @IsEmail()
  email!: string;

  @IsString()
  @IsNotEmpty()
  @MinLength(12)
  password!: string;
}
