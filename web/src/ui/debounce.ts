import { useEffect, useState } from 'react';

/** `value`, sobald er sich `delay` ms nicht geändert hat (Suche, Vorschau der Lösch-Regeln). */
export function useDebounced<T>(value: T, delay: number): T {
  const [debounced, setDebounced] = useState(value);
  useEffect(() => {
    const timer = setTimeout(() => {
      setDebounced(value);
    }, delay);
    return () => {
      clearTimeout(timer);
    };
  }, [value, delay]);
  return debounced;
}
