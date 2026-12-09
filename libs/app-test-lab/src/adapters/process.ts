import { spawn } from 'node:child_process';

import type { StepResult } from '../application/ports.ts';

const KEPT_OUTPUT_CHARACTERS = 8000;

export interface ProcessResult {
  exitCode: number | null;
  stdout: string;
  stderr: string;
}

export function runProcess(
  command: string,
  args: readonly string[],
  options: { signal?: AbortSignal; cwd?: string } = {},
): Promise<ProcessResult> {
  return new Promise((resolve) => {
    const child = spawn(command, args, { cwd: options.cwd, signal: options.signal });
    let stdout = '';
    let stderr = '';
    child.stdout.on('data', (chunk: Buffer) => (stdout += chunk));
    child.stderr.on('data', (chunk: Buffer) => (stderr += chunk));
    child.on('error', (error) =>
      resolve({ exitCode: null, stdout, stderr: stderr + error.message }),
    );
    child.on('close', (exitCode) => resolve({ exitCode, stdout, stderr }));
  });
}

/** The step as the lab keeps it: whether it went well, the line that says why not, and the end of its output. */
export function stepResult(
  result: ProcessResult,
  isSummaryLine: (line: string) => boolean = () => true,
): StepResult {
  const output = `${result.stdout}${result.stderr}`.trim();
  const lines = output.split('\n').map((line) => line.trim());
  return {
    ok: result.exitCode === 0,
    summary: lines.find(isSummaryLine) ?? lines.at(-1) ?? '',
    output: output.slice(-KEPT_OUTPUT_CHARACTERS),
  };
}
