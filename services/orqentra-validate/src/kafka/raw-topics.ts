/**
 * The raw-ingress topics orqentra-validate consumes: every `orqentra.raw.events.<category>` topic orqentra-ingest
 * publishes to. One definition, shared by the consumer subscription and the H1c-F5 raw-backlog barrier tool
 * (tools/raw-backlog-barrier), so the barrier can never measure a different topic set than validate reads.
 */
export const RAW_EVENTS_TOPIC_PATTERN = /^orqentra\.raw\.events\./;
