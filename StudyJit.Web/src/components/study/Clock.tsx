"use client";

import { useEffect, useState } from "react";

/**
 * A time that keeps itself current. It's a component of its own so only it is drawn again at each tick, not the
 * questions or tiles beside it.
 */
export default function Clock({ every, text }: { every: number; text: (now: number) => string }) {
  const [now, setNow] = useState(() => Date.now());
  useEffect(() => {
    const timer = setInterval(() => setNow(Date.now()), every);
    return () => clearInterval(timer);
  }, [every]);
  return <>{text(now)}</>;
}
