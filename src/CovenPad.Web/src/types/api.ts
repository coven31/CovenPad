export interface MediaCapabilities {
  canPlay: boolean; canPause: boolean; canToggle: boolean; canGoNext: boolean;
  canGoPrevious: boolean; canSeek: boolean; canStop: boolean; canShuffle: boolean; canRepeat: boolean;
}

export interface MediaSnapshot {
  sessionId: string | null;
  applicationName: string | null;
  title: string | null;
  artist: string | null;
  album: string | null;
  artworkId: string | null;
  playbackStatus: 'Unknown' | 'Playing' | 'Paused' | 'Stopped' | 'Closed';
  positionMs: number | null;
  durationMs: number | null;
  playbackRate: number | null;
  updatedAt?: number;
  capabilities: MediaCapabilities;
  isLive: boolean;
}

export interface AudioSnapshot {
  masterVolume: number;
  muted: boolean;
  outputDeviceId: string | null;
  outputDeviceName: string | null;
}

export interface AudioSessionInfo {
  sessionId: string;
  displayName: string;
  volume: number;
  muted: boolean;
  active: boolean;
}

export interface TransferInfo {
  id: string;
  deviceId: string;
  direction: 'Upload' | 'Download';
  originalName: string;
  sizeBytes: number;
  receivedBytes: number;
  state: string;
  progressPercent: number;
  contentType: string | null;
  chunkSize: number;
  sha256: string | null;
}

export interface TextMessage {
  id: string;
  deviceId: string;
  direction: 'Upload' | 'Download';
  content: string;
  createdAt: number;
  pinned: boolean;
}

export interface DeviceInfo {
  id: string;
  displayName: string;
  trusted: boolean;
  permissions: string[];
}

export type ConnectionStatus = 'disconnected' | 'connecting' | 'connected';
