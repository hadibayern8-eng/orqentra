import { IsEmail, IsNotEmpty, IsString, } from 'class-validator';
import { IsPostgresUuid } from '../../common/validators/is-postgres-uuid.validator.js';

export class LoginDto {
  @IsPostgresUuid()
  organizationId!: string;

  @IsEmail()
  email!: string;

  @IsString()
  @IsNotEmpty()
  password!: string;
}
