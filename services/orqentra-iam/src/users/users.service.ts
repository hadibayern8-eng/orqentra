import {
  ConflictException,
  Injectable,
  NotFoundException,
  UnauthorizedException,
} from '@nestjs/common';
import { InjectRepository } from '@nestjs/typeorm';
import { EntityManager, QueryFailedError, Repository } from 'typeorm';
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

  /**
   * Resolves which repository to use.
   *
   * `users` is under FORCED row-level security, so a query only sees rows once
   * `app.current_organization_id` is set on the very connection it runs on. Callers in the auth
   * flows therefore pass the EntityManager of the transaction that established that context;
   * going through `this.repo` instead would take a fresh pooled connection with no context and
   * silently find nothing. See TenantContext.
   */
  private repoFor(manager?: EntityManager): Repository<UserEntity> {
    return manager ? manager.getRepository(UserEntity) : this.repo;
  }

  async findById(id: string, organizationId: string, manager?: EntityManager): Promise<UserEntity> {
    assertOrganizationId(organizationId);

    const user = await this.repoFor(manager).findOne({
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
  async findByEmail(
    email: string,
    organizationId: string,
    manager?: EntityManager,
  ): Promise<UserEntity> {
    assertOrganizationId(organizationId);

    const user = await this.repoFor(manager).findOne({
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

  async findAdminByOrg(
    organizationId: string,
    manager?: EntityManager,
  ): Promise<UserEntity | null> {
    assertOrganizationId(organizationId);
    return this.repoFor(manager).findOne({ where: { organizationId, role: 'admin' } });
  }

  /**
   * Inserts a new user. Throws ConflictException if the email is already taken
   * (V005 enforces globally unique emails — one account per email across all orgs).
   */
  async createUser(input: CreateUserInput, manager?: EntityManager): Promise<UserEntity> {
    assertOrganizationId(input.organizationId);

    const repo = this.repoFor(manager);
    const user = repo.create({
      organizationId: input.organizationId,
      email: input.email.toLowerCase(),
      passwordHash: input.passwordHash,
      role: input.role,
    });

    try {
      return await repo.save(user);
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
    manager?: EntityManager,
  ): Promise<UserEntity & { passwordHash: string | null }> {
    assertOrganizationId(organizationId);

    const user = await this.repoFor(manager)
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

  /**
   * Loads a user BY ID with their password hash, for re-authentication.
   *
   * Used by the MFA self-service endpoints, where the caller is already authenticated and the
   * subject comes from the verified token rather than from a submitted email. Looking the user
   * up by id closes the gap that an email-keyed lookup would leave: a caller could otherwise
   * name someone else's address and have their password checked against it.
   *
   * Same handling rules as findByEmailWithCredentials — auth flow only, never serialized.
   */
  async findByIdWithCredentials(
    id: string,
    organizationId: string,
    manager?: EntityManager,
  ): Promise<UserEntity & { passwordHash: string | null }> {
    assertOrganizationId(organizationId);

    const user = await this.repoFor(manager)
      .createQueryBuilder('u')
      .addSelect('u.passwordHash')
      .where('u.id = :id AND u.organization_id = :organizationId', { id, organizationId })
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
