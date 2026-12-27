"use client";

import { AlertCircle, RefreshCw } from "lucide-react";

/** What shows in place of something that couldn't be loaded, with a button to try again. */
export default function LoadError({ message, onRetry }: { message: string; onRetry: () => void }) {
  return (
    <div role="alert" className="card p-8 flex flex-col items-center text-center gap-4">
      <span className="w-12 h-12 rounded-2xl bg-red-500/12 text-red-500 flex items-center justify-center">
        <AlertCircle className="w-6 h-6" />
      </span>
      <p className="font-semibold">{message}</p>
      <button onClick={onRetry} className="btn-secondary">
        <RefreshCw className="w-4 h-4" /> Try again
      </button>
    </div>
  );
}

/** The message for a failed request: the API's own, or that it couldn't be reached. */
export const loadMessage = (e: unknown) => (e instanceof TypeError ? "Couldn't reach the server. Check your connection." : (e as Error).message);
