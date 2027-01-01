import { describe, expect, it } from 'vitest';
import type { MediaSnapshot } from '../types/api';
import { MediaPositionTracker } from './mediaPosition';

function snapshot(overrides: Partial<MediaSnapshot> = {}): MediaSnapshot {
  return {
    sessionId: 'player',
    applicationName: 'Player',
    title: 'Track A',
    artist: 'Artist',
    album: 'Album',
    artworkId: null,
    playbackStatus: 'Playing',
    positionMs: 1000,
    durationMs: 60_000,
    playbackRate: 1,
    updatedAt: 1000,
    capabilities: {
      canPlay: true,
      canPause: true,
      canToggle: true,
      canGoNext: true,
      canGoPrevious: true,
      canSeek: true,
      canStop: true,
      canShuffle: false,
      canRepeat: false,
    },
    isLive: false,
    ...overrides,
  };
}

describe('MediaPositionTracker', () => {
  it('does not restart the local clock on repeated identical positions', () => {
    const tracker = new MediaPositionTracker();
    tracker.update(snapshot(), 1000);
    expect(tracker.getPosition(2000)).toBe(2000);

    tracker.update(snapshot({ updatedAt: 1000 }), 2000);
    expect(tracker.getPosition(5000)).toBe(5000);
  });

  it('uses a real server position change as a new anchor', () => {
    const tracker = new MediaPositionTracker();
    tracker.update(snapshot(), 1000);
    tracker.update(snapshot({ positionMs: 5000, updatedAt: 5000 }), 5000);
    expect(tracker.getPosition(6000)).toBe(6000);
  });

  it('resets on track change and does not advance while paused', () => {
    const tracker = new MediaPositionTracker();
    tracker.update(snapshot(), 1000);
    tracker.update(snapshot({ title: 'Track B', positionMs: 0, updatedAt: 5000 }), 5000);
    expect(tracker.getPosition(6000)).toBe(1000);

    tracker.update(snapshot({ title: 'Track B', playbackStatus: 'Paused', positionMs: 4000, updatedAt: 7000 }), 7000);
    expect(tracker.getPosition(20_000)).toBe(4000);
  });

  it('ignores an older out-of-order snapshot', () => {
    const tracker = new MediaPositionTracker();
    tracker.update(snapshot({ positionMs: 5000, updatedAt: 5000 }), 5000);
    tracker.update(snapshot({ positionMs: 1000, updatedAt: 1000 }), 6000);
    expect(tracker.getPosition(7000)).toBe(7000);
  });

  it('honors playback rate and duration', () => {
    const tracker = new MediaPositionTracker();
    tracker.update(snapshot({ positionMs: 1000, durationMs: 3000, playbackRate: 2, updatedAt: 1000 }), 1000);
    expect(tracker.getPosition(2000)).toBe(3000);
  });

  it('keeps advancing through repeated stale snapshots', () => {
    const tracker = new MediaPositionTracker();
    tracker.update(snapshot(), 1000);
    tracker.update(snapshot({ updatedAt: 1000 }), 2000);
    tracker.update(snapshot({ updatedAt: 1000 }), 5000);
    expect(tracker.getPosition(6000)).toBe(6000);
  });

  it('advances when the server does not provide a duration', () => {
    const tracker = new MediaPositionTracker();
    tracker.update(snapshot({ durationMs: null }), 1000);
    tracker.update(snapshot({ durationMs: null, updatedAt: 1000 }), 2000);
    expect(tracker.getPosition(5000)).toBe(5000);
  });

  it('accepts a small seek instead of treating it as a duplicate', () => {
    const tracker = new MediaPositionTracker();
    tracker.update(snapshot({ positionMs: 5000, updatedAt: 1000 }), 1000);
    tracker.update(snapshot({ positionMs: 4900, updatedAt: 1100 }), 1100);
    expect(tracker.getPosition(1100)).toBe(4900);
  });

  it('freezes on a motionless timeline update and resumes on progress', () => {
    const tracker = new MediaPositionTracker();
    tracker.update(snapshot({ positionMs: 1000, updatedAt: 1000 }), 1000);
    tracker.update(snapshot({ positionMs: 1000, updatedAt: 2000 }), 2000);
    expect(tracker.getPosition(5000)).toBe(1000);
    tracker.update(snapshot({ positionMs: 2000, updatedAt: 3000 }), 3000);
    expect(tracker.getPosition(4000)).toBe(3000);
  });

  it('does not reset to zero when a snapshot has no position', () => {
    const tracker = new MediaPositionTracker();
    tracker.update(snapshot(), 1000);
    tracker.update(snapshot({ positionMs: null, updatedAt: 2000 }), 2000);
    expect(tracker.getPosition(3000)).toBe(3000);
  });
});
