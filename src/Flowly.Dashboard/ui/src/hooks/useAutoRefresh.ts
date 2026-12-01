import { useCallback, useEffect, useRef, useState } from 'react';

export function useAutoRefresh<T>(
  fetchFn: () => Promise<T>,
  intervalMs: number
) {
  const [data, setData] = useState<T | null>(null);
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState<string | null>(null);
  const latestRequest = useRef(0);

  const load = useCallback(async (showSpinner = false) => {
    const request = ++latestRequest.current;
    const isLatest = () => request === latestRequest.current;
    if (showSpinner) setLoading(true);
    try {
      const result = await fetchFn();
      if (!isLatest()) return;
      setData(result);
      setError(null);
    } catch (e) {
      if (!isLatest()) return;
      setError(e instanceof Error ? e.message : 'Failed to load');
    } finally {
      if (isLatest()) setLoading(false);
    }
  }, [fetchFn]);

  useEffect(() => {
    load(true);
    const id = setInterval(() => load(), intervalMs);
    return () => clearInterval(id);
  }, [load, intervalMs]);

  const refresh = useCallback(() => load(true), [load]);

  return { data, loading, error, refresh };
}
