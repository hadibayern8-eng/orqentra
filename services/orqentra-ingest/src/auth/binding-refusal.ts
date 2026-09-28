import {
  BadRequestException,
  ForbiddenException,
  HttpException,
  InternalServerErrorException,
  ServiceUnavailableException,
} from '@nestjs/common';
import { ConnectorBindingRejection } from './connector-binding';

/**
 * ITEM 12, S5a — THE PUBLIC ANSWER TO A REFUSED S3b BINDING. Fixed bodies, no values.
 *
 *   403  organization mismatch, connector not found (missing OR another tenant's — byte-identical),
 *        connector disabled, source_system mismatch
 *   400  malformed connector id, malformed source system — request syntax, never echoed
 *   503  the binding read could not be completed (database unavailable or failing)
 *   500  an invalid principal reached the binder despite the guard — a programming invariant
 *
 * Exhaustive over the closed classification: adding a rejection without a mapping fails to compile.
 */
export function bindingRefusal(rejection: ConnectorBindingRejection): HttpException {
  switch (rejection) {
    case ConnectorBindingRejection.OrganizationMismatch:
    case ConnectorBindingRejection.ConnectorNotFound:
    case ConnectorBindingRejection.ConnectorDisabled:
    case ConnectorBindingRejection.SourceSystemMismatch:
      return new ForbiddenException({ statusCode: 403, message: 'Forbidden' });
    case ConnectorBindingRejection.MalformedConnectorId:
    case ConnectorBindingRejection.MalformedSourceSystem:
      return new BadRequestException({ statusCode: 400, message: 'Bad Request' });
    case ConnectorBindingRejection.Unavailable:
      return new ServiceUnavailableException({ statusCode: 503, message: 'Service Unavailable' });
    case ConnectorBindingRejection.InvalidPrincipal:
      return new InternalServerErrorException({ statusCode: 500, message: 'Internal Server Error' });
    default: {
      const unreachable: never = rejection;
      return unreachable;
    }
  }
}
