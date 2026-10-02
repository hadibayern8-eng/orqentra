import { closeSync, openSync, readFileSync, writeSync } from 'node:fs';
import { Kafka } from 'kafkajs';
import {
  BarrierError,
  buildBarrierArtifact,
  parseBarrierArtifact,
  serializeBarrierArtifact,
  verifyBarrier,
} from './barrier';
import { readCapturedState, readCurrentState } from './kafka-source';

/**
 * RUNTIME EVENT-TYPE H1c-F5 — the raw-backlog barrier CLI. Operator tooling, NOT part of the validate image
 * (tsconfig.build.json excludes tools/). Driven by scripts/validate-runtime.ps1 (-Action barrier-capture, and the
 * activation gate); run directly only against a disposable cluster.
 *
 *   capture --brokers <host:port[,..]> --group <consumer group> --out <new file>
 *       reads the cluster id and every raw partition's log-start / log-end offsets and writes a NEW artifact
 *       (exclusive create: an existing artifact is never overwritten).
 *   verify  --brokers <host:port[,..]> --group <consumer group> --artifact <file>
 *       re-reads the cluster and the group's committed offsets and decides drained / refused.
 *
 * STDOUT is exactly one closed line: `BARRIER_CAPTURED partitions=<n>`, `BARRIER_DRAINED partitions=<n> vacuous=<n>`,
 * or `BARRIER_REFUSED <reason>[ <topic>/<partition>]`. Exit 0 only for CAPTURED / DRAINED; 2 for a refusal; 1 for a
 * usage or tooling failure (Kafka unreachable, file unreadable). A Kafka error is NEVER read as drained. There is no
 * force, skip or override option.
 */

type Args = { command: string; brokers: string; group: string; file: string };

function parseArgs(argv: string[]): Args {
  const [command, ...rest] = argv;
  const flags = new Map<string, string>();
  for (let i = 0; i < rest.length; i += 2) {
    const name = rest[i];
    const value = rest[i + 1];
    if (!name?.startsWith('--') || value === undefined || flags.has(name)) throw new Error('usage');
    flags.set(name, value);
  }
  const fileFlag = command === 'capture' ? '--out' : '--artifact';
  const allowed = new Set(['--brokers', '--group', fileFlag]);
  if (!['capture', 'verify'].includes(command) || [...flags.keys()].some((k) => !allowed.has(k)) || flags.size !== 3) {
    throw new Error('usage');
  }
  return { command, brokers: flags.get('--brokers')!, group: flags.get('--group')!, file: flags.get(fileFlag)! };
}

function emit(line: string, code: number): never {
  process.stdout.write(`${line}\n`);
  process.exit(code);
}

async function main(): Promise<void> {
  let args: Args;
  try {
    args = parseArgs(process.argv.slice(2));
  } catch {
    emit('BARRIER_ERROR usage', 1);
  }

  const kafka = new Kafka({
    clientId: 'orqentra-validate-raw-backlog-barrier',
    brokers: args.brokers.split(','),
    connectionTimeout: 5000,
    requestTimeout: 15000,
    retry: { retries: 2 },
    logCreator: () => () => undefined,
  });
  const admin = kafka.admin();
  try {
    await admin.connect();
    if (args.command === 'capture') {
      const artifact = buildBarrierArtifact(await readCapturedState(admin), args.group, new Date());
      const fd = openSync(args.file, 'wx'); // never overwrite an existing barrier
      try {
        writeSync(fd, serializeBarrierArtifact(artifact));
      } finally {
        closeSync(fd);
      }
      emit(`BARRIER_CAPTURED partitions=${artifact.partitions.length}`, 0);
    }
    let text: string;
    try {
      text = readFileSync(args.file, 'utf8');
    } catch {
      throw new BarrierError('artifact_unreadable');
    }
    const verdict = verifyBarrier(parseBarrierArtifact(text), args.group, await readCurrentState(admin, args.group));
    if (verdict.drained) emit(`BARRIER_DRAINED partitions=${verdict.partitions} vacuous=${verdict.vacuous}`, 0);
    emit(`BARRIER_REFUSED ${verdict.reason}${verdict.where ? ` ${verdict.where}` : ''}`, 2);
  } catch (error) {
    if (error instanceof BarrierError) emit(`BARRIER_REFUSED ${error.message}`, 2);
    if ((error as NodeJS.ErrnoException)?.code === 'EEXIST') emit('BARRIER_REFUSED artifact_exists', 2);
    emit('BARRIER_ERROR kafka_or_io', 1);
  } finally {
    await admin.disconnect().catch(() => undefined);
  }
}

void main();
