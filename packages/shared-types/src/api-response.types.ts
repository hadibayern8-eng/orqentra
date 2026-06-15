/**
 * Standard API response envelope.
 * Mirrors /contracts/standard-api-response.json v1.
 * Every response from the Orqentra REST API uses this shape.
 */

export interface ApiMeta {
  request_id: string;
  timestamp: string;
  api_version: string;
  organization_id: string;
}

export interface Pagination {
  total: number;
  limit: number;
  cursor: string | null;
  has_more: boolean;
}

export interface ApiError {
  code: string;
  message: string;
  field?: string;
}

export interface ApiResponse<T> {
  data: T;
  meta: ApiMeta;
  pagination: Pagination | null;
  errors: ApiError[];
}
