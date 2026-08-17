import { Injectable } from '@nestjs/common';
import { InjectRepository } from '@nestjs/typeorm';
import { Repository } from 'typeorm';
import { UserSessionEntity } from '../entities/user-session.entity.js';

export interface CreateSessionInput {
  userId: string;
  organizationId: string;
  refreshTokenHash: string;
  expiresAt: Date;
  ipAddress: string | null;
  userAgent: string | null;
}

@Injectable()
export class UserSessionsRepository {
  constructor(
    @InjectRepository(UserSessionEntity)
    private readonly repo: Repository<UserSessionEntity>,
  ) {}

  async create(input: CreateSessionInput): Promise<UserSessionEntity> {
    const session = this.repo.create({
      userId: input.userId,
      organizationId: input.organizationId,
      refreshTokenHash: input.refreshTokenHash,
      expiresAt: input.expiresAt,
      ipAddress: input.ipAddress,
      userAgent: input.userAgent,
    });
    return this.repo.save(session);
  }

  /**
   * Returns an active (non-revoked, non-expired) session with its token hash.
   * The hash is explicitly selected here to enable Argon2id verification.
   * Callers must not log or serialize the returned entity.
   */
  async findActiveById(id: string): Promise<UserSessionEntity | null> {
    return this.repo
      .createQueryBuilder('s')
      // Entity PROPERTY name, not the column name — see the same fix in UsersService.
      // 's.refresh_token_hash' selects nothing, which would make every refresh fail.
      .addSelect('s.refreshTokenHash')
      .where('s.id = :id AND s.revoked_at IS NULL AND s.expires_at > NOW()', { id })
      .getOne();
  }

  async revoke(id: string): Promise<void> {
    await this.repo.update(id, { revokedAt: new Date() });
  }
}
