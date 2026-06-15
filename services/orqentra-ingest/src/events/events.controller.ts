import {
  Body,
  Controller,
  HttpCode,
  HttpStatus,
  Post,
  Req,
} from '@nestjs/common';
import { Request } from 'express';
import { EventsService } from './events.service';
import { IngestEventDto } from './dto/ingest-event.dto';

@Controller('v1/events')
export class EventsController {
  constructor(private readonly eventsService: EventsService) {}

  /**
   * Accept a raw connector event and publish it to orqentra.raw.events.
   *
   * Returns 202 Accepted — the event is durably queued in Kafka
   * but not yet validated or normalized.
   *
   * X-Request-Id header (set by orqentra-gateway) is forwarded to Kafka headers
   * for end-to-end trace correlation.
   */
  @Post()
  @HttpCode(HttpStatus.ACCEPTED)
  async ingest(
    @Body() dto: IngestEventDto,
    @Req() req: Request,
  ) {
    const requestId =
      (req.headers['x-request-id'] as string) ?? crypto.randomUUID();
    return this.eventsService.ingest(dto, requestId);
  }
}
