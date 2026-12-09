import { mkdirSync } from 'node:fs';
import { join } from 'node:path';
import { DatabaseSync, type SQLInputValue } from 'node:sqlite';

import type { NewRun, ResultDetails, RunStore } from '../application/ports.ts';
import type { FailureCategory, Finding, FindingKind, Outcome } from '../domain/results.ts';
import { type AppResult, type Run, type RunStatus, statusCounts } from '../domain/run.ts';

const SCHEMA = `
  CREATE TABLE IF NOT EXISTS runs (
    id INTEGER PRIMARY KEY,
    selection TEXT NOT NULL,
    level TEXT NOT NULL,
    concurrency INTEGER NOT NULL,
    status TEXT NOT NULL,
    created_at TEXT NOT NULL,
    started_at TEXT,
    finished_at TEXT
  );
  CREATE TABLE IF NOT EXISTS app_results (
    id INTEGER PRIMARY KEY,
    run_id INTEGER NOT NULL REFERENCES runs(id),
    app_id TEXT NOT NULL,
    app_dir TEXT NOT NULL,
    status TEXT NOT NULL,
    category TEXT,
    reason TEXT,
    detail TEXT,
    pages_clean INTEGER,
    pages_checked INTEGER,
    seconds REAL,
    started_at TEXT,
    finished_at TEXT,
    report_json TEXT,
    UNIQUE (run_id, app_id)
  );
  CREATE INDEX IF NOT EXISTS app_results_by_app ON app_results (app_id, id DESC);
  CREATE TABLE IF NOT EXISTS findings (
    id INTEGER PRIMARY KEY,
    result_id INTEGER NOT NULL REFERENCES app_results(id),
    kind TEXT NOT NULL,
    page TEXT,
    message TEXT NOT NULL
  );
  CREATE INDEX IF NOT EXISTS findings_by_result ON findings (result_id);
`;

const RESULT_COLUMNS = `id, run_id, app_id, app_dir, status, category, reason, pages_clean, pages_checked, seconds,
  started_at, finished_at`;

type Row = Record<string, SQLInputValue>;

const now = () => new Date().toISOString();
const optional = <T>(value: SQLInputValue): T | undefined =>
  value === null ? undefined : (value as T);

function toResult(row: Row): AppResult {
  return {
    id: Number(row.id),
    runId: Number(row.run_id),
    appId: String(row.app_id),
    appDir: String(row.app_dir),
    status: row.status as AppResult['status'],
    category: optional<FailureCategory>(row.category),
    reason: optional<string>(row.reason),
    pagesClean: optional<number>(row.pages_clean),
    pagesChecked: optional<number>(row.pages_checked),
    seconds: optional<number>(row.seconds),
    startedAt: optional<string>(row.started_at),
    finishedAt: optional<string>(row.finished_at),
  };
}

const toFinding = (row: Row): Finding => ({
  kind: row.kind as FindingKind,
  page: optional<string>(row.page),
  message: String(row.message),
});

const secondsSince = (startedAt: string | undefined) =>
  startedAt ? Math.round((Date.now() - Date.parse(startedAt)) / 100) / 10 : undefined;

/** Runs, results and findings in a SQLite file, kept between restarts. */
export class SqliteStore implements RunStore {
  readonly #db: DatabaseSync;

  constructor(dataDir: string) {
    mkdirSync(dataDir, { recursive: true });
    this.#db = new DatabaseSync(join(dataDir, 'app-test-lab.sqlite'));
    this.#db.exec('PRAGMA journal_mode = WAL; PRAGMA foreign_keys = ON;');
    this.#db.exec(SCHEMA);
  }

  createRun({ selection, level, concurrency, apps }: NewRun): Run {
    const insertResult = this.#db.prepare(
      `INSERT INTO app_results (run_id, app_id, app_dir, status) VALUES (?, ?, ?, 'queued')`,
    );
    this.#db.exec('BEGIN');
    const { lastInsertRowid } = this.#db
      .prepare(
        `INSERT INTO runs (selection, level, concurrency, status, created_at) VALUES (?, ?, ?, 'queued', ?)`,
      )
      .run(selection, level, concurrency, now());
    for (const app of apps) {
      insertResult.run(lastInsertRowid, app.id, app.dir);
    }
    this.#db.exec('COMMIT');
    return this.run(Number(lastInsertRowid))!;
  }

  setRunStatus(runId: number, status: RunStatus) {
    const timestamp = status === 'running' ? 'started_at' : 'finished_at';
    this.#db
      .prepare(`UPDATE runs SET status = ?, ${timestamp} = ? WHERE id = ?`)
      .run(status, now(), runId);
  }

  setResultStatus(runId: number, appId: string, status: AppResult['status']) {
    this.#db
      .prepare(
        `UPDATE app_results SET status = ?, started_at = COALESCE(started_at, ?) WHERE run_id = ? AND app_id = ?`,
      )
      .run(status, now(), runId, appId);
  }

  finishResult(runId: number, appId: string, outcome: Outcome) {
    const row = this.#db
      .prepare(`SELECT id, started_at FROM app_results WHERE run_id = ? AND app_id = ?`)
      .get(runId, appId) as Row;
    const resultId = Number(row.id);
    const insertFinding = this.#db.prepare(
      `INSERT INTO findings (result_id, kind, page, message) VALUES (?, ?, ?, ?)`,
    );
    this.#db.exec('BEGIN');
    this.#db
      .prepare(
        `UPDATE app_results SET status = ?, category = ?, reason = ?, detail = ?, pages_clean = ?,
           pages_checked = ?, seconds = ?, finished_at = ?, report_json = ? WHERE id = ?`,
      )
      .run(
        outcome.status,
        outcome.category ?? null,
        outcome.reason ?? null,
        outcome.detail ?? null,
        outcome.pagesClean ?? null,
        outcome.pagesChecked ?? null,
        secondsSince(optional<string>(row.started_at)) ?? null,
        now(),
        outcome.report ? JSON.stringify(outcome.report) : null,
        resultId,
      );
    for (const finding of outcome.findings) {
      insertFinding.run(resultId, finding.kind, finding.page ?? null, finding.message);
    }
    this.#db.exec('COMMIT');
  }

  abortUnfinishedRuns(): number {
    const finishedAt = now();
    this.#db
      .prepare(
        `UPDATE app_results SET status = 'cancelled', finished_at = ?
           WHERE status IN ('queued', 'building', 'starting', 'testing')`,
      )
      .run(finishedAt);
    const { changes } = this.#db
      .prepare(
        `UPDATE runs SET status = 'aborted', finished_at = ? WHERE status IN ('queued', 'running')`,
      )
      .run(finishedAt);
    return Number(changes);
  }

  runs(): Run[] {
    const rows = this.#db.prepare(`SELECT * FROM runs ORDER BY id DESC`).all() as Row[];
    return rows.map((row) => this.#toRun(row));
  }

  run(runId: number): Run | undefined {
    const row = this.#db.prepare(`SELECT * FROM runs WHERE id = ?`).get(runId) as Row | undefined;
    return row && this.#toRun(row);
  }

  results(runId: number): AppResult[] {
    return this.#resultRows(`WHERE run_id = ? ORDER BY app_id`, runId);
  }

  findingsOfRun(runId: number): Map<number, Finding[]> {
    const rows = this.#db
      .prepare(
        `SELECT findings.* FROM findings JOIN app_results ON app_results.id = findings.result_id
           WHERE app_results.run_id = ? ORDER BY findings.id`,
      )
      .all(runId) as Row[];
    const byResult = Map.groupBy(rows, (row) => Number(row.result_id));
    return new Map(
      [...byResult].map(([resultId, findings]) => [resultId, findings.map(toFinding)]),
    );
  }

  latestResults(perApp: number): Map<string, AppResult[]> {
    const rows = this.#db
      .prepare(
        `SELECT ${RESULT_COLUMNS} FROM (
           SELECT *, ROW_NUMBER() OVER (PARTITION BY app_id ORDER BY id DESC) AS position
           FROM app_results WHERE status IN ('passed', 'failed', 'skipped')
         ) WHERE position <= ? ORDER BY app_id, id DESC`,
      )
      .all(perApp) as Row[];
    return Map.groupBy(rows.map(toResult), (result) => result.appId);
  }

  resultsOfApp(appId: string): AppResult[] {
    return this.#resultRows(`WHERE app_id = ? ORDER BY id DESC`, appId);
  }

  details(resultId: number): ResultDetails {
    const row = this.#db
      .prepare(`SELECT detail, report_json FROM app_results WHERE id = ?`)
      .get(resultId) as Row | undefined;
    const findings = this.#db
      .prepare(`SELECT * FROM findings WHERE result_id = ? ORDER BY id`)
      .all(resultId) as Row[];
    const reportJson = row && optional<string>(row.report_json);
    return {
      findings: findings.map(toFinding),
      detail: row && optional<string>(row.detail),
      report: reportJson ? JSON.parse(reportJson) : undefined,
    };
  }

  #resultRows(where: string, ...parameters: SQLInputValue[]): AppResult[] {
    const rows = this.#db
      .prepare(`SELECT ${RESULT_COLUMNS} FROM app_results ${where}`)
      .all(...parameters) as Row[];
    return rows.map(toResult);
  }

  #toRun(row: Row): Run {
    const counts = statusCounts(
      this.#db
        .prepare(
          `SELECT status, COUNT(*) AS apps FROM app_results WHERE run_id = ? GROUP BY status`,
        )
        .all(row.id) as { status: AppResult['status']; apps: number }[],
    );
    return {
      id: Number(row.id),
      selection: String(row.selection),
      level: row.level as Run['level'],
      concurrency: Number(row.concurrency),
      status: row.status as RunStatus,
      createdAt: String(row.created_at),
      startedAt: optional<string>(row.started_at),
      finishedAt: optional<string>(row.finished_at),
      total: Object.values(counts).reduce((sum, apps) => sum + apps, 0),
      counts,
    };
  }
}
