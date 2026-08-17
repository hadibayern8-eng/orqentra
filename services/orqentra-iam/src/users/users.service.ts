import {
  ConflictException,
  Injectable,
  NotFoundException,
  UnauthorizedException,
} from '@nestjs/common';
import { InjectRepository } from '@nestjs/typeorm';
import { QueryFailedError, Repository } from 'typeorm';
import { UserEntity, UserRole } from './entities/user.entity.js';
import { assertOrganizationId } from '@orqentra/shared-events';
import { ErrorCode } from '@orqentra/shared-types';

export interface CreateUserInput {
  organizationId: string;
  email: string;
  passwordHash: string;
  role: UserRole;
}

@Injectable()
export class UsersService {
  constructor(
    @InjectRepository(UserEntity)
    private readonly repo: Repository<UserEntity>,
  ) {}

  async findById(id: string, organizationId: string): Promise<UserEntity> {
    assertOrganizationId(organizationId);

    const user = await this.repo.findOne({
      where: { id, organizationId },
    });

    if (!user) {
      throw new NotFoundException({
        code: ErrorCode.ENTITY_NOT_FOUND,
        message: `User ${id} not found`,
      });
    }

    return user;
  }

  /**
   * Finds an active user by email within the given organization.
   * Used during authentication — callers must set organization_id first.
   */
  async findByEmail(email: string, organizationId: string): Promise<UserEntity> {
    assertOrganizationId(organizationId);

    const user = await this.repo.findOne({
      where: { email: email.toLowerCase(), organizationId },
    });

    if (!user) {
      // Intentionally generic message — do not leak whether the email exists.
      throw new UnauthorizedException({
        code: ErrorCode.AUTH_TOKEN_INVALID,
        message: 'Invalid credentials',
      });
    }

    if (user.deactivatedAt !== null) {
      throw new UnauthorizedException({
        code: ErrorCode.AUTH_INSUFFICIENT_ROLE,
        message: 'Account is deactivated',
      });
    }

    return user;
  }

  async findAdminByOrg(organizationId: string): Promise<UserEntity | null> {
    assertOrganizationId(organizationId);
    return this.repo.findOne({ where: { organizationId, role: 'admin' } });
  }

  /**
   * Inserts a new user. Throws ConflictException if the email is already taken
   * (V005 enforces globally unique emails — one account per email across all orgs).
   */
  async createUser(input: CreateUserInput): Promise<UserEntity> {
    assertOrganizationId(input.organizationId);

    const user = this.repo.create({
      organizationId: input.organizationId,
      email: input.email.toLowerCase(),
      passwordHash: input.passwordHash,
      role: input.role,
    });

    try {
      return await this.repo.save(user);
    } catch (err: unknown) {
      // PostgreSQL unique_violation code
      if (err instanceof QueryFailedError && (err as unknown as { code: string }).code === '23505') {
        throw new ConflictException({
          code: ErrorCode.VALIDATION_INVALID_FORMAT,
          message: 'Email address is already registered',
        });
      }
      throw err;
    }
  }

  /**
   * findByEmailWithCredentials loads password_hash for authentication.
   * Only call this in the auth flow — never serialize the result.
   */
  async findByEmailWithCredentials(
    email: string,
    organizationId: string,
  ): Promise<UserEntity & { passwordHash: string | null }> {
    assertOrganizationId(organizationId);

    const user = await this.repo
      .createQueryBuilder('u')
      // addSelect takes the ENTITY PROPERTY name, not the database column name. With
      // 'u.password_hash' TypeORM silently selects nothing, leaving passwordHash undefined —
      // which made every password login fail as if the account were SSO-only.
      .addSelect('u.passwordHash')
      .where('u.email = :email AND u.organization_id = :organizationId', {
        email: email.toLowerCase(),
        organizationId,
      })
      .getOne();

    if (!user) {
      throw new UnauthorizedException({
        code: ErrorCode.AUTH_TOKEN_INVALID,
        message: 'Invalid credentials',
      });
    }

    return user as UserEntity & { passwordHash: string | null };
  }
}
