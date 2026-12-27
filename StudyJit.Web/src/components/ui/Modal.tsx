"use client";

import { useEffect, useId, useRef, useState } from "react";
import { AnimatePresence, motion, useIsPresent } from "framer-motion";
import { X } from "lucide-react";

interface ModalProps {
  isOpen: boolean;
  onClose: () => void;
  title?: string;
  /** What it's called for screen readers when it has no title. */
  label?: string;
  icon?: React.ReactNode;
  children: React.ReactNode;
  /** Tailwind max-width class for the panel. */
  width?: string;
  /** Stops Escape and the backdrop from closing it, e.g. while saving. */
  locked?: boolean;
}

/** The open dialogs, the one on top last: only it takes Escape and Tab. */
const open: object[] = [];

const focusable = "button:not(:disabled), a[href], input:not(:disabled), textarea:not(:disabled), select:not(:disabled), [tabindex='0']";

/** A centered dialog that fades and springs in, and closes on Escape or a click outside. */
export default function Modal({ isOpen, ...props }: ModalProps) {
  return <AnimatePresence>{isOpen && <Dialog key="dialog" {...props} />}</AnimatePresence>;
}

function Dialog({ onClose, title, label, icon, children, width = "max-w-md", locked }: Omit<ModalProps, "isOpen">) {
  const panel = useRef<HTMLDivElement>(null);
  const titleId = useId();
  const present = useIsPresent();
  // Where the keyboard was when it opened, to go back to.
  const [opener] = useState(() => document.activeElement as HTMLElement | null);
  const latest = useRef({ onClose, locked });
  useEffect(() => {
    latest.current = { onClose, locked };
  });

  useEffect(() => {
    const el = panel.current;
    if (!present || !el) return;
    const me = {};
    open.push(me);
    if (!el.contains(document.activeElement)) el.focus({ preventScroll: true });

    // The page behind stays put, without jumping sideways as its scrollbar goes.
    const root = document.documentElement;
    if (open.length === 1) {
      root.style.paddingRight = `${window.innerWidth - root.clientWidth}px`;
      root.style.overflow = "hidden";
    }

    const onKey = (e: KeyboardEvent) => {
      if (open[open.length - 1] !== me) return;
      if (e.key === "Escape" && !latest.current.locked) latest.current.onClose();
      if (e.key !== "Tab") return;
      const stops = [...el.querySelectorAll<HTMLElement>(focusable)].filter((x) => x.offsetParent !== null);
      const at = document.activeElement as HTMLElement | null;
      const [first, last] = [stops[0], stops[stops.length - 1]];
      const outside = !at || !el.contains(at);
      if (stops.length === 0) e.preventDefault();
      else if (e.shiftKey ? outside || at === first || at === el : outside || at === last) {
        e.preventDefault();
        (e.shiftKey ? last : first).focus();
      }
    };
    window.addEventListener("keydown", onKey);
    return () => {
      window.removeEventListener("keydown", onKey);
      open.splice(open.indexOf(me), 1);
      if (open.length === 0) {
        root.style.paddingRight = "";
        root.style.overflow = "";
      }
      const at = document.activeElement;
      if (!at || at === document.body || el.contains(at)) opener?.focus({ preventScroll: true });
    };
  }, [present, opener]);

  return (
    <motion.div
      className="fixed inset-0 z-[6000] flex items-center justify-center px-4 bg-slate-950/50 backdrop-blur-sm"
      initial={{ opacity: 0 }}
      animate={{ opacity: 1 }}
      exit={{ opacity: 0 }}
      onMouseDown={(e) => {
        if (e.target === e.currentTarget && !locked) onClose();
      }}
    >
      <motion.div
        ref={panel}
        role="dialog"
        aria-modal={present}
        aria-labelledby={title ? titleId : undefined}
        aria-label={title ? undefined : label}
        tabIndex={-1}
        className={`card w-full ${width} max-h-[88dvh] overflow-y-auto overscroll-contain p-6 flex flex-col gap-5 outline-none`}
        initial={{ opacity: 0, y: 24, scale: 0.96 }}
        animate={{ opacity: 1, y: 0, scale: 1 }}
        exit={{ opacity: 0, y: 12, scale: 0.97 }}
        transition={{ type: "spring", stiffness: 380, damping: 30 }}
      >
        {title && (
          <div className="flex items-center gap-3">
            {icon && (
              <div className="w-10 h-10 rounded-xl bg-brand-soft text-brand flex items-center justify-center flex-shrink-0">{icon}</div>
            )}
            <h2 id={titleId} className="text-lg font-bold flex-1 min-w-0 break-words">
              {title}
            </h2>
            <button type="button" className="icon-btn -mr-2 flex-shrink-0" onClick={onClose} disabled={locked} aria-label="Close">
              <X className="w-5 h-5" />
            </button>
          </div>
        )}
        {children}
      </motion.div>
    </motion.div>
  );
}
