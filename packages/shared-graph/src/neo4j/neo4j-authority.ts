import { GraphClientError } from '../graph-errors';
import { assertDefinedVocabulary, type GraphVocabulary } from '../graph-vocabulary';
import { assertConnection, NEO4J_PRINCIPALS, type Neo4jGraphConnection } from './neo4j-connection';
import { runNeo4jWork, type Neo4jRows } from './neo4j-session';
import {
  NEO4J_ADMIN,
  NEO4J_PUBLIC_MODEL,
  NEO4J_STATEMENTS,
  neo4jCreateRole,
  neo4jCreateUser,
  neo4jGrantModel,
  neo4jGrantRole,
  neo4jPrivilegeModel,
  neo4jPublicQualified,
  neo4jRevokeReported,
  neo4jRevokeRoleFromUser,
  neo4jRoleQualified,
  neo4jSetPassword,
  type Neo4jPrincipalRole,
  type Neo4jStatement,
} from './neo4j-statements';

/**
 * BUILD ORDER STEP 12, S12-G4 — THE NEO4J AUTHORITY BOOTSTRAP (operator only; never a runtime service). NOT MOUNTED.
 *
 * Run with the instance's initial admin (`bootstrap` connection) against the system database. Idempotent and
 * NORMALIZING: PUBLIC is hardened to home-database access only; each Orqentra role is created if absent and its
 * privileges are made EXACTLY the model (everything Neo4j reports beyond it is revoked, anything missing granted); each
 * principal user exists (password set only when the operator supplies one — as a parameter, never in text or logs) and
 * holds exactly its own role. Passwords are never read back. One admin command per transaction (Neo4j's rule).
 */
export interface Neo4jPrincipalPasswords {
  readonly reader?: string;
  readonly writer?: string;
  readonly provisioner?: string;
}

const ROLES: readonly [keyof typeof NEO4J_PRINCIPALS, Neo4jPrincipalRole][] = [
  ['reader', 'orqentra_graph_reader'],
  ['writer', 'orqentra_graph_writer'],
  ['provisioner', 'orqentra_graph_provisioner'],
];
const ADMIN_TIMEOUT_MS = 4000;

export function neo4jRoleModel(role: Neo4jPrincipalRole, vocabulary: GraphVocabulary): string[] {
  const v = assertDefinedVocabulary(vocabulary);
  return neo4jPrivilegeModel(role, v.vertexLabels, v.edgeLabels);
}

export class Neo4jAuthorityBootstrap {
  private readonly connection: Neo4jGraphConnection;
  private readonly vocabulary: GraphVocabulary;

  constructor(connection: Neo4jGraphConnection, vocabulary: GraphVocabulary) {
    this.connection = assertConnection(connection, 'bootstrap');
    this.vocabulary = assertDefinedVocabulary(vocabulary);
  }

  private async system(statement: Neo4jStatement, parameters?: Record<string, unknown>): Promise<Neo4jRows> {
    return runNeo4jWork(this.connection, null, { mode: 'write', timeoutMs: ADMIN_TIMEOUT_MS, checkBinding: false, database: 'system' },
      (q) => q(statement, parameters));
  }

  async apply(passwords: Neo4jPrincipalPasswords = {}): Promise<void> {
    for (const statement of NEO4J_ADMIN.publicHardening) await this.system(statement);
    const publicNow = (await this.system(NEO4J_ADMIN.publicPrivileges)).map((r) => String(r['command']));
    const publicExpected = NEO4J_PUBLIC_MODEL.map(neo4jPublicQualified);
    if (publicNow.sort().join('|') !== [...publicExpected].sort().join('|')) throw new GraphClientError('graph_misconfigured');

    for (const [key, role] of ROLES) {
      await this.system(neo4jCreateRole(role));
      const model = neo4jRoleModel(role, this.vocabulary);
      const expected = new Set(model.map((c) => neo4jRoleQualified(c, role)));
      const reported = await this.rolePrivileges(role);
      for (const command of reported) if (!expected.has(command)) await this.system(neo4jRevokeReported(command, role));
      const after = new Set(await this.rolePrivileges(role));
      for (const command of model) if (!after.has(neo4jRoleQualified(command, role))) await this.system(neo4jGrantModel(command, role, model));

      const password = passwords[key];
      const users = await this.system(NEO4J_ADMIN.users);
      const existing = users.find((u) => u['user'] === role);
      if (existing === undefined) {
        if (typeof password !== 'string' || password.length < 24) throw new GraphClientError('graph_misconfigured');
        await this.system(neo4jCreateUser(role), { password });
      } else if (typeof password === 'string') {
        if (password.length < 24) throw new GraphClientError('graph_misconfigured');
        await this.system(neo4jSetPassword(role), { password });
      }
      const roles = ((existing?.['roles'] as unknown[] | undefined) ?? []).map(String);
      for (const r of roles) if (r !== role && r !== 'PUBLIC') await this.system(neo4jRevokeRoleFromUser(r, role));
      if (!roles.includes(role)) await this.system(neo4jGrantRole(role));
    }
  }

  /** Neo4j's own report of a role's privileges (GRANT / DENY lines qualified with the role), sorted */
  async rolePrivileges(role: Neo4jPrincipalRole): Promise<string[]> {
    const rows = await runNeo4jWork(this.connection, null, { mode: 'read', timeoutMs: ADMIN_TIMEOUT_MS, checkBinding: false, database: 'system' },
      (q) => q(NEO4J_STATEMENTS.rolePrivileges, { role }));
    return rows.map((r) => String(r['command'])).sort();
  }
}
