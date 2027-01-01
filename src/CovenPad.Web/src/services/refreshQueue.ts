/** Merge bursts of push notifications, retaining one update if the network is busy. */
export function refreshQueue(load: () => Promise<void>, delay = 150) {
  let pending = false;
  let active = false;
  let timer: ReturnType<typeof setTimeout> | undefined;

  const schedule = () => {
    pending = true;
    if (active || timer !== undefined) return;
    timer = setTimeout(async () => {
      timer = undefined;
      active = true;
      pending = false;
      try { await load(); }
      finally {
        active = false;
        if (pending) schedule();
      }
    }, delay);
  };
  const cancel = () => {
    clearTimeout(timer);
    timer = undefined;
    pending = false;
  };
  return { schedule, cancel };
}
