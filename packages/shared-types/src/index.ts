export { UES_SCHEMA_VERSION } from './universal-event.types.js';
export type {
  SourceCategory,
  EventCategory,
  Severity,
  FinalSeverity,
  EntityRole,
  EntityResolutionStatus,
  ResolutionStatus,
  EntityRef,
  BusinessImpact,
  EventResolution,
  UniversalEvent,
  RawConnectorEvent,
} from './universal-event.types.js';

export type {
  ConnectorType,
  AuthMethod,
  TransportMode,
  BackoffStrategy,
  EventTypeDefinition,
  UesMapping,
  RetryPolicy,
  RateLimitPolicy,
  ConnectorContract,
  ConnectorHealthStatus,
} from './connector-contract.types.js';

export type { ApiMeta, Pagination, ApiError, ApiResponse } from './api-response.types.js';

export type {
  RequiredKafkaHeaders,
  OptionalKafkaHeaders,
  KafkaHeaders,
  KafkaHeadersWire,
} from './kafka-headers.types.js';

export { ErrorCode } from './error-codes.js';
export type { ErrorCode as ErrorCodeType } from './error-codes.js';
