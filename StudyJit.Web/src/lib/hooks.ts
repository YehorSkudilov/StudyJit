"use client";

import { useEffect, useRef } from "react";

/** Runs poll every so many seconds while on: one at a time, and not in a hidden tab. A failed one waits for the next. */
export function usePoll(on: boolean, seconds: number, poll: () => Promise<unknown>) {
  const latest = useRef(poll);
  useEffect(() => {
    latest.current = poll;
  });
  useEffect(() => {
    if (!on) return;
    let live = true;
    let timer: ReturnType<typeof setTimeout>;
    const wait = () => {
      timer = setTimeout(async () => {
        if (!document.hidden) await latest.current().catch(() => {});
        if (live) wait();
      }, seconds * 1000);
    };
    wait();
    return () => {
      live = false;
      clearTimeout(timer);
    };
  }, [on, seconds]);
}

/** The browser tab's title while a page is open. */
export function usePageTitle(title: string | null | undefined) {
  useEffect(() => {
    if (title) document.title = `${title} · StudyJit`;
  }, [title]);
}

// Whether the keyboard moved to where it is (Tab), rather than a click leaving it there. :focus-visible can't say: it
// turns on at the first key pressed after a click.
let tabbed = false;
if (typeof window !== "undefined") {
  window.addEventListener("keydown", (e) => e.key === "Tab" && (tabbed = true), true);
  window.addEventListener("pointerdown", () => (tabbed = false), true);
}

/**
 * Whether a key press isn't a page shortcut's to take: a browser shortcut (Ctrl+F), typing in a field, or Enter or Space
 * on the button Tab went to.
 */
export function keyTaken(e: KeyboardEvent) {
  if (e.defaultPrevented || e.ctrlKey || e.metaKey || e.altKey) return true;
  const target = e.target instanceof Element ? e.target : null;
  if (document.querySelector("[aria-modal='true']")) return true;
  if (target?.closest("input:not(:disabled), textarea, select")) return true;
  return tabbed && (e.key === "Enter" || e.key === " ") && !!target?.closest("button, a");
}
