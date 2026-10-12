import { GraphClientError } from './graph-errors';

/**
 * A CLOSED, CODE-DEFINED graph vocabulary. Labels and property names are never taken from a caller at run time: they
 * are declared once in source with defineGraphVocabulary(), validated against a fixed safe character set, frozen, and
 * the adapter accepts only label objects that are members (by identity) of the vocabulary it was constructed with. A
 * hand-built `{ kind: 'vertex', name: '...' }` is rejected before anything is sent to the engine.
 *
 * S12-G1 defines NO production vocabulary. The domain vocabulary (entity nodes, DEPENDS_ON edges) belongs to S13-G;
 * the S12-G1 proofs use a clearly test-only vocabulary.
 */
export interface GraphVertexLabel {
  readonly kind: 'vertex';
  readonly name: string;
  /** property names a caller may set on this label, besides the adapter-owned organization_id and key */
  readonly properties: readonly string[];
}

export interface GraphEdgeLabel {
  readonly kind: 'edge';
  readonly name: string;
  readonly properties: readonly string[];
}

export interface GraphVocabulary {
  readonly vertexLabels: readonly GraphVertexLabel[];
  readonly edgeLabels: readonly GraphEdgeLabel[];
}

export interface GraphVocabularySpec {
  readonly vertexLabels: readonly { readonly name: string; readonly properties?: readonly string[] }[];
  readonly edgeLabels: readonly { readonly name: string; readonly properties?: readonly string[] }[];
}

/** PascalCase vertex labels, UPPER_SNAKE edge labels, snake_case properties; all start with a letter. */
export const VERTEX_LABEL_PATTERN = /^[A-Z][A-Za-z0-9]{0,47}$/;
export const EDGE_LABEL_PATTERN = /^[A-Z][A-Z0-9_]{0,47}$/;
export const PROPERTY_NAME_PATTERN = /^[a-z][a-z0-9_]{0,47}$/;
/** set by the adapter on every element; a vocabulary may not declare them */
export const RESERVED_PROPERTY_NAMES: readonly string[] = Object.freeze(['organization_id', 'key']);
export const MAX_DECLARED_PROPERTIES = 16;

const DEFINED = new WeakSet<GraphVocabulary>();

function properties(names: readonly string[] | undefined): readonly string[] {
  const list = names ?? [];
  if (list.length > MAX_DECLARED_PROPERTIES || new Set(list).size !== list.length) {
    throw new GraphClientError('invalid_request');
  }
  for (const p of list) {
    if (typeof p !== 'string' || !PROPERTY_NAME_PATTERN.test(p) || RESERVED_PROPERTY_NAMES.includes(p)) {
      throw new GraphClientError('invalid_request');
    }
  }
  return Object.freeze([...list]);
}

export function defineGraphVocabulary(spec: GraphVocabularySpec): GraphVocabulary {
  const vertexLabels = spec.vertexLabels.map((v) => {
    if (typeof v.name !== 'string' || !VERTEX_LABEL_PATTERN.test(v.name)) throw new GraphClientError('invalid_request');
    return Object.freeze({ kind: 'vertex' as const, name: v.name, properties: properties(v.properties) });
  });
  const edgeLabels = spec.edgeLabels.map((e) => {
    if (typeof e.name !== 'string' || !EDGE_LABEL_PATTERN.test(e.name)) throw new GraphClientError('invalid_request');
    return Object.freeze({ kind: 'edge' as const, name: e.name, properties: properties(e.properties) });
  });
  const names = [...vertexLabels, ...edgeLabels].map((l) => l.name);
  if (names.length === 0 || new Set(names).size !== names.length) throw new GraphClientError('invalid_request');
  const vocabulary = Object.freeze({ vertexLabels: Object.freeze(vertexLabels), edgeLabels: Object.freeze(edgeLabels) });
  DEFINED.add(vocabulary);
  return vocabulary;
}

export function assertDefinedVocabulary(vocabulary: GraphVocabulary): GraphVocabulary {
  if (!DEFINED.has(vocabulary)) throw new GraphClientError('invalid_request');
  return vocabulary;
}

export function assertVertexLabel(vocabulary: GraphVocabulary, label: unknown): GraphVertexLabel {
  if (!(vocabulary.vertexLabels as readonly unknown[]).includes(label)) throw new GraphClientError('invalid_request');
  return label as GraphVertexLabel;
}

export function assertEdgeLabel(vocabulary: GraphVocabulary, label: unknown): GraphEdgeLabel {
  if (!(vocabulary.edgeLabels as readonly unknown[]).includes(label)) throw new GraphClientError('invalid_request');
  return label as GraphEdgeLabel;
}
