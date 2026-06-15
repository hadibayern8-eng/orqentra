import { Injectable, Logger, OnModuleInit } from '@nestjs/common';
import * as fs from 'fs';
import * as path from 'path';
import Ajv, { ValidateFunction } from 'ajv';
import addFormats from 'ajv-formats';

export interface ValidationResult {
  valid: true;
}
export interface ValidationFailure {
  valid: false;
  errors: string[];
}
export type UesValidationResult = ValidationResult | ValidationFailure;

@Injectable()
export class UesValidatorService implements OnModuleInit {
  private readonly logger = new Logger(UesValidatorService.name);
  private validate!: ValidateFunction;

  onModuleInit(): void {
    const schemaPath = path.resolve(
      __dirname,
      '../../../../../contracts/universal-event-schema.json',
    );

    const raw = fs.readFileSync(schemaPath, 'utf-8');
    const schema = JSON.parse(raw) as object;

    // strict: false — the UES schema uses a custom "version" keyword that AJV 8 would otherwise reject
    const ajv = new Ajv({ allErrors: true, strict: false });
    addFormats(ajv);
    this.validate = ajv.compile(schema);

    this.logger.log('UES validator initialized');
  }

  check(event: unknown): UesValidationResult {
    const isValid = this.validate(event);
    if (isValid) {
      return { valid: true };
    }
    const errors = (this.validate.errors ?? []).map((e) => {
      const base = `${e.instancePath || '(root)'} ${e.message ?? 'unknown error'}`;
      const params = e.params as Record<string, unknown> | undefined;
      if (e.keyword === 'additionalProperties' && params?.additionalProperty) {
        return `${base}: ${params.additionalProperty as string}`;
      }
      return base;
    });
    return { valid: false, errors };
  }
}
