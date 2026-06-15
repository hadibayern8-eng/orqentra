import type { ApiResponse, ApiMeta, Pagination, ApiError } from '@orqentra/shared-types';

/**
 * Builds the ApiMeta block included in every API response.
 */
export function buildMeta(
  requestId: string,
  organizationId: string,
  apiVersion = '1',
): ApiMeta {
  return {
    request_id: requestId,
    timestamp: new Date().toISOString(),
    api_version: apiVersion,
    organization_id: organizationId,
  };
}

/**
 * Wraps a single resource or empty value in the standard success envelope.
 */
export function successResponse<T>(
  data: T,
  requestId: string,
  organizationId: string,
  apiVersion = '1',
): ApiResponse<T> {
  return {
    data,
    meta: buildMeta(requestId, organizationId, apiVersion),
    pagination: null,
    errors: [],
  };
}

/**
 * Wraps a list result in the standard paginated envelope.
 */
export function paginatedResponse<T>(
  data: T[],
  pagination: Pagination,
  requestId: string,
  organizationId: string,
  apiVersion = '1',
): ApiResponse<T[]> {
  return {
    data,
    meta: buildMeta(requestId, organizationId, apiVersion),
    pagination,
    errors: [],
  };
}

/**
 * Builds an error response envelope.
 * `data` is null on error responses — typed as `null` to signal no payload.
 */
export function errorResponse(
  errors: ApiError[],
  requestId: string,
  organizationId: string,
  apiVersion = '1',
): ApiResponse<null> {
  return {
    data: null,
    meta: buildMeta(requestId, organizationId, apiVersion),
    pagination: null,
    errors,
  };
}

/** Convenience: single-error shorthand */
export function singleErrorResponse(
  code: string,
  message: string,
  requestId: string,
  organizationId: string,
  field?: string,
): ApiResponse<null> {
  const error: ApiError = { code, message };
  if (field !== undefined) error.field = field;
  return errorResponse([error], requestId, organizationId);
}
