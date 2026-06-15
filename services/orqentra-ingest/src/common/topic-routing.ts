export const ALLOWED_CATEGORIES = [
  'erp',
  'collaboration',
  'security',
  'infrastructure',
  'industrial',
] as const;

export type SourceCategory = (typeof ALLOWED_CATEGORIES)[number];

export function resolveRawEventTopic(
  category: SourceCategory,
  topicPrefix: string,
): string {
  return `${topicPrefix}.${category}`;
}
