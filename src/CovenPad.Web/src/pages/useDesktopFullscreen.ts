import { useEffect, useRef, useState } from 'react';

export function useDesktopFullscreen() {
  const container = useRef<HTMLDivElement>(null);
  const [expanded, setExpanded] = useState(false);
  const [compact, setCompact] = useState(false);

  useEffect(() => {
    const root = container.current;
    const changed = () => {
      if (document.fullscreenElement !== root) { setExpanded(false); setCompact(false); }
    };
    const escape = (event: KeyboardEvent) => {
      if (event.key === 'Escape' && !document.fullscreenElement && !root?.querySelector('dialog[open]')) changed();
    };
    document.addEventListener('fullscreenchange', changed);
    window.addEventListener('keydown', escape);
    return () => {
      document.removeEventListener('fullscreenchange', changed);
      window.removeEventListener('keydown', escape);
      if (root && document.fullscreenElement === root) void document.exitFullscreen().catch(() => {});
    };
  }, []);

  function toggle() {
    const root = container.current;
    if (!root) return;
    setExpanded(!expanded);
    setCompact(!expanded);
    // On iPhone, the Home Screen web app can use the whole safe viewport even
    // when the browser doesn't expose the Fullscreen API for arbitrary elements.
    if (expanded) {
      if (document.fullscreenElement === root) void document.exitFullscreen().catch(() => {});
    } else if (document.fullscreenEnabled && root.requestFullscreen) {
      void root.requestFullscreen({ navigationUI: 'hide' }).catch(() => {});
    }
  }
  return { container, expanded, compact, setCompact, toggle };
}
