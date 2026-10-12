import type { AgePool, AgePoolClient, AgeQueryResult } from '../../src';

export interface Call {
  readonly text: string;
  readonly values: readonly unknown[] | undefined;
}

export type Handler = (text: string, values: readonly unknown[] | undefined) => AgeQueryResult | Promise<AgeQueryResult>;

export const rows = (...r: Record<string, unknown>[]): AgeQueryResult => ({ rows: r, rowCount: r.length });

/** Echoes the tenant context, reports the namespace present, and answers everything else with no rows. */
export function happyHandler(overrides: (text: string, values: readonly unknown[] | undefined) => AgeQueryResult | undefined = () => undefined): Handler {
  return (text, values) => {
    const o = overrides(text, values);
    if (o) return o;
    if (text.includes("set_config('app.current_organization_id'")) return rows({ organization_id: values?.[0] });
    if (text.includes('FROM ag_catalog.ag_graph WHERE name')) return rows({ present: 1 });
    return rows();
  };
}

export class FakePool implements AgePool {
  readonly calls: Call[] = [];
  connects = 0;
  releases: (boolean | Error | undefined)[] = [];
  connectError: unknown = null;

  constructor(private readonly handler: Handler) {}

  async connect(): Promise<AgePoolClient> {
    this.connects++;
    if (this.connectError) throw this.connectError;
    return {
      query: async (text: string, values?: readonly unknown[]) => {
        this.calls.push({ text, values });
        return this.handler(text, values);
      },
      release: (destroy?: boolean | Error) => {
        this.releases.push(destroy);
      },
    };
  }

  texts(): string[] {
    return this.calls.map((c) => c.text);
  }
}

export function pgError(code: string, message = 'server error'): Error {
  return Object.assign(new Error(message), { code });
}
