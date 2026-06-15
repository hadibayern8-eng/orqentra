import { Test, TestingModule } from '@nestjs/testing';
import {
  HealthCheckService,
  HealthCheckResult,
  TypeOrmHealthIndicator,
} from '@nestjs/terminus';
import { HealthController } from '../src/health/health.controller.js';

describe('HealthController', () => {
  let controller: HealthController;
  let healthService: jest.Mocked<HealthCheckService>;
  let dbIndicator: jest.Mocked<TypeOrmHealthIndicator>;

  beforeEach(async () => {
    const mockHealthCheckService = {
      check: jest.fn(),
    };

    const mockDbIndicator = {
      pingCheck: jest.fn(),
    };

    const module: TestingModule = await Test.createTestingModule({
      controllers: [HealthController],
      providers: [
        { provide: HealthCheckService, useValue: mockHealthCheckService },
        { provide: TypeOrmHealthIndicator, useValue: mockDbIndicator },
      ],
    }).compile();

    controller = module.get(HealthController);
    healthService = module.get(HealthCheckService);
    dbIndicator = module.get(TypeOrmHealthIndicator);
  });

  it('is defined', () => {
    expect(controller).toBeDefined();
  });

  it('calls health.check with the postgresql ping indicator', async () => {
    const mockResult: HealthCheckResult = {
      status: 'ok',
      info: { postgresql: { status: 'up' } },
      error: {},
      details: { postgresql: { status: 'up' } },
    };
    healthService.check.mockResolvedValue(mockResult);
    dbIndicator.pingCheck.mockResolvedValue({ postgresql: { status: 'up' } });

    const result = await controller.check();

    expect(healthService.check).toHaveBeenCalledWith([expect.any(Function)]);
    expect(result).toEqual(mockResult);
  });
});
