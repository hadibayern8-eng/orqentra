import {
  Body,
  Controller,
  HttpCode,
  HttpStatus,
  Inject,
  Logger,
  Post,
  Req,
  UseGuards,
} from '@nestjs/common';
import { Request } from 'express';
import { EventsService } from './events.service';
import { IngestEventDto } from './dto/ingest-event.dto';
import { ConnectorBinder } from '../auth/connector-binding';
import { bindingRefusal } from '../auth/binding-refusal';
import { CONNECTOR_BINDER } from '../auth/ingest-auth.module';
import { ServiceTokenGuard, VerifiedPrincipal } from '../auth/service-token.guard';
import { canonicalRequestId } from './request-id';
import { eventTypeFenceRejection, verifyEventTypeFence } from './event-type-fence';
import type { VerifiedServicePrincipal } from '../auth/service-token-verifier';

@Controller('v1/events')
export class EventsController {
  private readonly logger = new Logger(EventsController.name);

  constructor(
    private readonly eventsService: EventsService,
    @Inject(CONNECTOR_BINDER) private readonly binder: ConnectorBinder,
  ) {}

  /**
   * Accept a raw connector event and publish it to orqentra.raw.events.
   *
   * ITEM 12, S5a — AUTHENTICATED AND BOUND, IN THIS ORDER:
   *   1. ServiceTokenGuard: a verified IAM service token (401 otherwise, one body for every reason);
   *   2. the global ValidationPipe: the existing DTO rules (400);
   *   3. the S3b binder, with the VERIFIED principal and the body's three identity values — the token's
   *      organization is the only tenant authority; the body's is compared for equality and discarded;
   *   4. only then the existing ingestion and Kafka publish, using the BINDING's values.
   *   5. RUNTIME EVENT-TYPE H1c-F4 — only for a SUCCESSFUL binding: the X-Orqentra-Event-Type-Fence request header
   *      must equal the connector's current generation (read in the binding's own statement). Any defect —
   *      missing, repeated, malformed, stale or future — is one fixed 409, decided before Kafka is touched, so a
   *      foreign or missing connector can never be probed through the fence (it is refused at 3 first).
   * Nothing reaches Kafka unless 1–3 and 5 succeeded. Returns 202 only after the publish resolves.
   *
   * X-Request-Id — the connector OPERATION's request id, sent by orqentra-api's dispatcher — becomes the Kafka
   * `request_id` header after canonicalization (./request-id.ts): a canonical value is kept verbatim, anything
   * else (absent, empty, duplicated, overlong, ...) is replaced by one minted UUID. It is tracing metadata only:
   * it is read after the guard and never influences authentication, binding or validation.
   */
  @Post()
  @HttpCode(HttpStatus.ACCEPTED)
  @UseGuards(ServiceTokenGuard)
  async ingest(
    @Body() dto: IngestEventDto,
    @Req() req: Request,
    @VerifiedPrincipal() principal: VerifiedServicePrincipal,
  ) {
    const requestId = canonicalRequestId(req.headers['x-request-id']);

    const bound = await this.binder.bind(principal, {
      organizationId: dto.organization_id,
      connectorId: dto.connector_id,
      sourceSystem: dto.source_system,
    });

    if (!bound.ok) {
      // The closed category only — never the organization, connector or source system that was refused.
      this.logger.warn(JSON.stringify({ msg: 'Connector binding refused', category: bound.rejection }));
      throw bindingRefusal(bound.rejection);
    }

    // H1c-F4: the raw header list keeps every occurrence, so a repeated fence cannot hide behind normalization.
    const fence = verifyEventTypeFence(req.rawHeaders, bound.binding.eventTypeFenceGeneration);
    if (!fence.ok) {
      // A closed category only — never the requested or current generation, never which of stale / future it was.
      this.logger.warn(JSON.stringify({ msg: 'Event-type fence rejected', category: fence.defect }));
      throw eventTypeFenceRejection();
    }

    return this.eventsService.ingest(bound.binding, dto, requestId, fence.fence);
  }
}
