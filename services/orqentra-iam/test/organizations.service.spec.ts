import { NotFoundException } from '@nestjs/common';
import { Test, TestingModule } from '@nestjs/testing';
import { OrganizationsService } from '../src/organizations/organizations.service.js';
import { OrganizationsRepository } from '../src/organizations/organizations.repository.js';
import type { OrganizationEntity } from '../src/organizations/entities/organization.entity.js';

const MOCK_ORG: OrganizationEntity = {
  id: 'a0000000-0000-0000-0000-000000000001',
  planId: 'b0000000-0000-0000-0000-000000000001',
  name: 'Acme Corp',
  slug: 'acme-corp',
  region: 'eu-west',
  deletedAt: null,
  createdAt: new Date('2026-01-01T00:00:00Z'),
};

describe('OrganizationsService', () => {
  let service: OrganizationsService;
  let repo: jest.Mocked<OrganizationsRepository>;

  beforeEach(async () => {
    const mockRepo = {
      findById: jest.fn(),
      findBySlug: jest.fn(),
    };

    const module: TestingModule = await Test.createTestingModule({
      providers: [
        OrganizationsService,
        { provide: OrganizationsRepository, useValue: mockRepo },
      ],
    }).compile();

    service = module.get(OrganizationsService);
    repo = module.get(OrganizationsRepository);
  });

  describe('findById', () => {
    it('returns the organization when found', async () => {
      repo.findById.mockResolvedValue(MOCK_ORG);
      const result = await service.findById(MOCK_ORG.id);
      expect(result).toEqual(MOCK_ORG);
      expect(repo.findById).toHaveBeenCalledWith(MOCK_ORG.id);
    });

    it('throws NotFoundException when not found', async () => {
      repo.findById.mockResolvedValue(null);
      await expect(service.findById('nonexistent')).rejects.toThrow(NotFoundException);
    });
  });

  describe('findBySlug', () => {
    it('returns the organization when found', async () => {
      repo.findBySlug.mockResolvedValue(MOCK_ORG);
      const result = await service.findBySlug('acme-corp');
      expect(result).toEqual(MOCK_ORG);
    });

    it('throws NotFoundException when slug not found', async () => {
      repo.findBySlug.mockResolvedValue(null);
      await expect(service.findBySlug('ghost-corp')).rejects.toThrow(NotFoundException);
    });
  });

  describe('assertActive', () => {
    it('returns org when active (deletedAt is null)', async () => {
      repo.findById.mockResolvedValue(MOCK_ORG);
      const result = await service.assertActive(MOCK_ORG.id);
      expect(result).toEqual(MOCK_ORG);
    });

    it('throws NotFoundException when org is soft-deleted', async () => {
      repo.findById.mockResolvedValue({
        ...MOCK_ORG,
        deletedAt: new Date('2026-03-01T00:00:00Z'),
      });
      await expect(service.assertActive(MOCK_ORG.id)).rejects.toThrow(NotFoundException);
    });
  });
});
