import { NotFoundException, UnauthorizedException } from '@nestjs/common';
import { Test, TestingModule } from '@nestjs/testing';
import { getRepositoryToken } from '@nestjs/typeorm';
import { UsersService } from '../src/users/users.service.js';
import { UserEntity } from '../src/users/entities/user.entity.js';

const ORG_ID = 'c0000000-0000-0000-0000-000000000001';

const MOCK_USER: UserEntity = {
  id: 'd0000000-0000-0000-0000-000000000001',
  organizationId: ORG_ID,
  email: 'ali@acme.com',
  role: 'analyst',
  platformRole: null,
  passwordHash: null,
  mfaSecret: null,
  deactivatedAt: null,
  createdAt: new Date('2026-01-01T00:00:00Z'),
};

describe('UsersService', () => {
  let service: UsersService;
  let mockRepo: {
    findOne: jest.Mock;
    createQueryBuilder: jest.Mock;
  };

  beforeEach(async () => {
    mockRepo = {
      findOne: jest.fn(),
      createQueryBuilder: jest.fn(),
    };

    const module: TestingModule = await Test.createTestingModule({
      providers: [
        UsersService,
        { provide: getRepositoryToken(UserEntity), useValue: mockRepo },
      ],
    }).compile();

    service = module.get(UsersService);
  });

  describe('findById', () => {
    it('returns user when found within the same organization', async () => {
      mockRepo.findOne.mockResolvedValue(MOCK_USER);
      const result = await service.findById(MOCK_USER.id, ORG_ID);
      expect(result).toEqual(MOCK_USER);
      expect(mockRepo.findOne).toHaveBeenCalledWith({
        where: { id: MOCK_USER.id, organizationId: ORG_ID },
      });
    });

    it('throws NotFoundException when user not found', async () => {
      mockRepo.findOne.mockResolvedValue(null);
      await expect(service.findById('nonexistent', ORG_ID)).rejects.toThrow(NotFoundException);
    });

    it('throws when organizationId is empty (isolation enforcement)', async () => {
      await expect(service.findById(MOCK_USER.id, '')).rejects.toThrow();
    });
  });

  describe('findByEmail', () => {
    it('returns user when found within the same organization', async () => {
      mockRepo.findOne.mockResolvedValue(MOCK_USER);
      const result = await service.findByEmail('ali@acme.com', ORG_ID);
      expect(result).toEqual(MOCK_USER);
    });

    it('lowercases the email before querying', async () => {
      mockRepo.findOne.mockResolvedValue(MOCK_USER);
      await service.findByEmail('ALI@ACME.COM', ORG_ID);
      expect(mockRepo.findOne).toHaveBeenCalledWith({
        where: { email: 'ali@acme.com', organizationId: ORG_ID },
      });
    });

    it('throws UnauthorizedException when user not found', async () => {
      mockRepo.findOne.mockResolvedValue(null);
      await expect(service.findByEmail('ghost@acme.com', ORG_ID)).rejects.toThrow(
        UnauthorizedException,
      );
    });

    it('throws UnauthorizedException when user is deactivated', async () => {
      mockRepo.findOne.mockResolvedValue({
        ...MOCK_USER,
        deactivatedAt: new Date('2026-03-01T00:00:00Z'),
      });
      await expect(service.findByEmail('ali@acme.com', ORG_ID)).rejects.toThrow(
        UnauthorizedException,
      );
    });

    it('throws when organizationId is missing (cross-tenant prevention)', async () => {
      await expect(service.findByEmail('ali@acme.com', '')).rejects.toThrow();
    });
  });
});
