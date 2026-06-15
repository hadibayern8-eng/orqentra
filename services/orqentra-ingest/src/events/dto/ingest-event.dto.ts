import {
  IsIn,
  IsISO8601,
  IsNotEmpty,
  IsObject,
  IsOptional,
  IsString,
  IsUUID,
} from 'class-validator';
import { ALLOWED_CATEGORIES, SourceCategory } from '../../common/topic-routing';

/**
 * Payload sent by a connector to report a raw event.
 *
 * organization_id and connector_id are required — orqentra-validate uses them
 * for tenant isolation and connector contract lookup.
 *
 * event_time is the source-reported timestamp (may be in the past for late arrivals).
 * orqentra-ingest computes arrival_lag_sec = processing_time - event_time.
 *
 * payload is opaque — orqentra-ingest does not inspect it. Normalization begins
 * only in orqentra-validate and downstream stages.
 */
export class IngestEventDto {
  @IsString()
  @IsNotEmpty()
  organization_id: string;

  @IsString()
  @IsNotEmpty()
  connector_id: string;

  @IsISO8601()
  event_time: string;

  @IsString()
  @IsIn([...ALLOWED_CATEGORIES])
  source_category: SourceCategory;

  @IsString()
  @IsNotEmpty()
  source_system: string;

  @IsString()
  @IsNotEmpty()
  source_raw: string;

  @IsObject()
  payload: Record<string, unknown>;

  @IsOptional()
  @IsString()
  department?: string;

  @IsOptional()
  @IsString()
  location?: string;

  @IsOptional()
  @IsUUID()
  correlation_id?: string;
}
