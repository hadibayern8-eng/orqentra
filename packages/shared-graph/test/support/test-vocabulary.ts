import { defineGraphVocabulary } from '../../src';

/**
 * TEST-ONLY vocabulary. S12-G1 has no production vocabulary: entity nodes and DEPENDS_ON edges are S13-G. These labels
 * are synthetic and exist only in disposable proofs.
 */
export const TEST_VOCABULARY = defineGraphVocabulary({
  vertexLabels: [{ name: 'S12g1ProofNode', properties: ['proof_rank', 'proof_tag'] }],
  edgeLabels: [{ name: 'S12G1_PROOF_LINK', properties: ['proof_weight'] }],
});

export const NODE = TEST_VOCABULARY.vertexLabels[0]!;
export const LINK = TEST_VOCABULARY.edgeLabels[0]!;

export const ORG_A = '5a5a5a5a-1111-4111-8111-00000000000a';
export const ORG_B = '5b5b5b5b-2222-4222-8222-00000000000b';
