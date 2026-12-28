// Status events this soon after a terminal event are stragglers from the finished run.
const ADOPTION_GRACE_AFTER_TERMINAL_MS = 10_000;

export class RunTracker {
  // Trail-clock anchor per thread; each step records its offset from this.
  private readonly runStartedAtMsByThread = new Map<string, number>();
  // When each thread's run last ended.
  private readonly terminatedAtMsByThread = new Map<string, number>();
  // Threads whose messages are already fetched for the current run.
  private readonly runMessagesRefreshedThreads = new Set<string>();
  private readonly pendingStartsByThread = new Map<string, Promise<void>>();

  markStarted(threadId: string): void {
    this.terminatedAtMsByThread.delete(threadId);
    // No adoption refetch needed — this tab wrote the user message itself.
    this.runMessagesRefreshedThreads.add(threadId);
    this.runStartedAtMsByThread.set(threadId, performance.now());
  }

  markStartFailed(threadId: string): void {
    this.runMessagesRefreshedThreads.delete(threadId);
    this.runStartedAtMsByThread.delete(threadId);
  }

  markTerminated(threadId: string): void {
    this.terminatedAtMsByThread.set(threadId, performance.now());
    this.runMessagesRefreshedThreads.delete(threadId);
    // The next run must anchor its own trail clock.
    this.runStartedAtMsByThread.delete(threadId);
  }

  markStillRunning(threadId: string): void {
    this.terminatedAtMsByThread.delete(threadId);
  }

  isRecentlyTerminated(threadId: string): boolean {
    const terminatedAtMs = this.terminatedAtMsByThread.get(threadId);
    return (
      terminatedAtMs !== undefined &&
      performance.now() - terminatedAtMs < ADOPTION_GRACE_AFTER_TERMINAL_MS
    );
  }

  anchorTrailClock(threadId: string, elapsedMs: number | undefined): void {
    // elapsed_ms (time since run start, set by the assistant service) is
    // authoritative for the trail clock.
    if (elapsedMs !== undefined) {
      this.runStartedAtMsByThread.set(threadId, performance.now() - elapsedMs);
    } else if (!this.runStartedAtMsByThread.has(threadId)) {
      this.runStartedAtMsByThread.set(threadId, performance.now());
    }
  }

  getRunStartedAtMs(threadId: string): number | undefined {
    return this.runStartedAtMsByThread.get(threadId);
  }

  // A run that this tab did not start needs the user message from the tab that started it.
  claimAdoptedRunRefresh(threadId: string): boolean {
    if (this.isRecentlyTerminated(threadId)) return false;
    if (this.runMessagesRefreshedThreads.has(threadId)) return false;
    this.runMessagesRefreshedThreads.add(threadId);
    return true;
  }

  setPendingStart(threadId: string, start: Promise<void>): void {
    this.pendingStartsByThread.set(threadId, start);
  }

  getPendingStart(threadId: string): Promise<void> | undefined {
    return this.pendingStartsByThread.get(threadId);
  }

  clearPendingStart(threadId: string, start: Promise<void>): void {
    if (this.pendingStartsByThread.get(threadId) === start) {
      this.pendingStartsByThread.delete(threadId);
    }
  }
}
