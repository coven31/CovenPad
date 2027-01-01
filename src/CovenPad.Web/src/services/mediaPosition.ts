import type { MediaSnapshot } from '../types/api';

interface PositionAnchor {
  key: string;
  status: MediaSnapshot['playbackStatus'];
  serverPositionMs: number;
  serverUpdatedAtMs: number;
  basePositionMs: number;
  anchorTimeMs: number;
  rate: number;
  durationMs: number | null;
  stalled: boolean;
}

const duplicateToleranceMs = 250;
const correctionToleranceMs = 500;

function trackKey(snapshot: MediaSnapshot): string {
  return JSON.stringify([snapshot.sessionId, snapshot.applicationName, snapshot.title, snapshot.artist, snapshot.album]);
}

function positionOf(snapshot: MediaSnapshot): number | null {
  return typeof snapshot.positionMs === 'number' && Number.isFinite(snapshot.positionMs)
    ? Math.max(0, snapshot.positionMs)
    : null;
}

function rateOf(snapshot: MediaSnapshot): number {
  return typeof snapshot.playbackRate === 'number' && Number.isFinite(snapshot.playbackRate) && snapshot.playbackRate > 0
    ? snapshot.playbackRate
    : 1;
}

function durationOf(snapshot: MediaSnapshot, positionMs: number): number | null {
  return typeof snapshot.durationMs === 'number' && Number.isFinite(snapshot.durationMs)
    && snapshot.durationMs > positionMs
    ? snapshot.durationMs
    : null;
}

/** Keeps a local playback clock without hiding a real timeline stall. */
export class MediaPositionTracker {
  private anchor: PositionAnchor | null = null;

  update(snapshot: MediaSnapshot, receivedAtMs = Date.now()): void {
    const key = trackKey(snapshot);
    const status = snapshot.playbackStatus;
    const position = positionOf(snapshot);
    const updatedAt = typeof snapshot.updatedAt === 'number' && Number.isFinite(snapshot.updatedAt)
      ? snapshot.updatedAt
      : receivedAtMs;

    if (!this.anchor || this.anchor.key !== key || this.anchor.status !== status) {
      this.setAnchor(snapshot, key, position ?? 0, updatedAt, receivedAtMs);
      return;
    }

    // Ignore an older response if a request completed out of order. A missing
    // position is not a seek and must not reset the current display to zero.
    if (updatedAt < this.anchor.serverUpdatedAtMs || position === null) return;

    const predicted = this.getPosition(receivedAtMs);
    const serverDelta = position - this.anchor.serverPositionMs;
    const sameSample = updatedAt === this.anchor.serverUpdatedAtMs;

    if (this.anchor.stalled) {
      if (Math.abs(serverDelta) <= duplicateToleranceMs) {
        // The newer sample still reports no movement. Keep the frozen position.
        this.anchor.serverPositionMs = position;
        this.anchor.serverUpdatedAtMs = updatedAt;
        this.anchor.durationMs = durationOf(snapshot, this.anchor.basePositionMs);
        this.anchor.rate = rateOf(snapshot);
        return;
      }
      // The server reports progress or a seek; resume from that authoritative sample.
      this.setAnchor(snapshot, key, position, updatedAt, receivedAtMs);
      return;
    }

    if (sameSample && serverDelta !== 0 && Math.abs(position - predicted) <= correctionToleranceMs) {
      this.setAnchor(snapshot, key, position, updatedAt, receivedAtMs);
      return;
    }

    if (sameSample) {
      if (Math.abs(serverDelta) > duplicateToleranceMs) {
        this.setAnchor(snapshot, key, position, updatedAt, receivedAtMs);
        return;
      }
      // Repeated push of the same timeline sample: preserve the local clock.
      this.rebaseLocal(predicted, this.anchor.serverPositionMs, updatedAt, receivedAtMs, snapshot);
      return;
    }

    if (status === 'Playing' && serverDelta === 0) {
      // A newer timeline sample with no movement is a real stall, not a reason
      // to let the local clock run away indefinitely.
      this.setAnchor(snapshot, key, position, updatedAt, receivedAtMs, true);
      return;
    }

    if (status === 'Playing' && Math.abs(position - predicted) <= correctionToleranceMs) {
      // Normal timeline progress: use the exact server position to correct drift.
      this.setAnchor(snapshot, key, position, updatedAt, receivedAtMs);
      return;
    }

    if (status === 'Playing' && Math.abs(serverDelta) <= duplicateToleranceMs) {
      this.setAnchor(snapshot, key, position, updatedAt, receivedAtMs, true);
      return;
    }

    // A real track/status/position change (including a seek) starts a new anchor.
    this.setAnchor(snapshot, key, position, updatedAt, receivedAtMs);
  }

  getPosition(nowMs = Date.now()): number {
    if (!this.anchor) return 0;
    let position = this.anchor.basePositionMs;
    if (this.anchor.status === 'Playing' && !this.anchor.stalled) {
      position += Math.max(0, nowMs - this.anchor.anchorTimeMs) * this.anchor.rate;
    }
    if (this.anchor.durationMs && this.anchor.durationMs > 0) {
      position = Math.min(position, this.anchor.durationMs);
    }
    return Math.max(0, position);
  }

  reset(): void {
    this.anchor = null;
  }

  private rebaseLocal(
    predictedPositionMs: number,
    serverPositionMs: number,
    serverUpdatedAtMs: number,
    receivedAtMs: number,
    snapshot: MediaSnapshot,
  ): void {
    if (!this.anchor) return;
    this.anchor.basePositionMs = predictedPositionMs;
    this.anchor.anchorTimeMs = receivedAtMs;
    this.anchor.serverPositionMs = serverPositionMs;
    this.anchor.serverUpdatedAtMs = serverUpdatedAtMs;
    this.anchor.rate = rateOf(snapshot);
    this.anchor.durationMs = durationOf(snapshot, predictedPositionMs);
  }

  private setAnchor(
    snapshot: MediaSnapshot,
    key: string,
    position: number,
    updatedAt: number,
    receivedAtMs: number,
    stalled = false,
  ): void {
    this.anchor = {
      key,
      status: snapshot.playbackStatus,
      serverPositionMs: position,
      serverUpdatedAtMs: updatedAt,
      basePositionMs: position,
      anchorTimeMs: receivedAtMs,
      rate: rateOf(snapshot),
      durationMs: durationOf(snapshot, position),
      stalled,
    };
  }
}
