import { DynamicModule, Global, Inject, Module, OnApplicationShutdown } from '@nestjs/common';
import type { Pool } from 'pg';
import { PgConnectorContractLookup } from '../contract/pg-connector-contract-lookup';

/** DI token for the ONE connector-contract lookup ValidationService uses (E3: PgConnectorContractLookup). */
export const CONNECTOR_CONTRACT_LOOKUP = Symbol('orqentra-validate.connector-contract-lookup');

/** DI token for the contract pool, owned by this module for shutdown. */
export const CONTRACT_POOL = Symbol('orqentra-validate.contract-pool');

/** DI token for the startup verification result, read by readiness. */
export const CONTRACT_DATABASE_STATUS = Symbol('orqentra-validate.contract-database-status');

/** What startup proved about the contract database. Only a verified runtime is ever composed. */
export interface ContractDatabaseStatus {
  /** Configuration was valid, the pool connected, and PostgreSQL confirmed the E1 posture. */
  readonly verified: boolean;
}

/** The validated, posture-checked runtime — see bootstrap.ts. */
export interface ValidateRuntime {
  readonly pool: Pool;
  readonly status: ContractDatabaseStatus;
}

/** Ends the contract pool when the application closes. */
class ContractPoolLifecycle implements OnApplicationShutdown {
  constructor(@Inject(CONTRACT_POOL) private readonly pool: Pick<Pool, 'end'>) {}

  async onApplicationShutdown(): Promise<void> {
    await this.pool.end().catch(() => undefined);
  }
}

/**
 * RUNTIME EVENT-TYPE ENFORCEMENT, E3 — the E2 lookup, MOUNTED.
 *
 * Composes the reviewed production class and adds no logic of its own: one {@link PgConnectorContractLookup} over the
 * posture-checked pool. There is no other provider of {@link CONNECTOR_CONTRACT_LOOKUP} and no permissive fallback.
 */
@Global()
@Module({})
export class ContractDatabaseModule {
  static register(runtime: ValidateRuntime): DynamicModule {
    return {
      module: ContractDatabaseModule,
      providers: [
        { provide: CONTRACT_POOL, useValue: runtime.pool },
        { provide: CONNECTOR_CONTRACT_LOOKUP, useValue: new PgConnectorContractLookup(runtime.pool) },
        { provide: CONTRACT_DATABASE_STATUS, useValue: runtime.status },
        ContractPoolLifecycle,
      ],
      exports: [CONNECTOR_CONTRACT_LOOKUP, CONTRACT_DATABASE_STATUS],
    };
  }
}
