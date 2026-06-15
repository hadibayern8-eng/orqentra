import { Controller, Get } from '@nestjs/common';
import { HealthCheck, HealthCheckService, TypeOrmHealthIndicator } from '@nestjs/terminus';

/**
 * GET /v1/health
 *
 * Liveness + readiness probe. Checks:
 *   - PostgreSQL connectivity (TypeORM ping)
 *
 * Returns HTTP 200 when all indicators are healthy, 503 otherwise.
 * Kubernetes liveness and readiness probes both point here.
 */
@Controller('health')
export class HealthController {
  constructor(
    private readonly health: HealthCheckService,
    private readonly db: TypeOrmHealthIndicator,
  ) {}

  @Get()
  @HealthCheck()
  check() {
    return this.health.check([() => this.db.pingCheck('postgresql')]);
  }
}
