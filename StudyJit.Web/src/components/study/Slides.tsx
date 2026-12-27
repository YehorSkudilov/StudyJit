"use client";

import { AnimatePresence, motion } from "framer-motion";
import { BookOpen, ChevronLeft, ChevronRight, Download, Loader2, Maximize2, Minimize2, Presentation, RotateCcw } from "lucide-react";
import type { PDFDocumentLoadingTask, PDFDocumentProxy, RenderTask } from "pdfjs-dist";
import { useCallback, useEffect, useLayoutEffect, useRef, useState } from "react";
import { apiFetch } from "@/lib/api";
import { downloadFiles } from "@/lib/courses";
import { keyTaken } from "@/lib/hooks";
import type { SlideDeck, StudyQuiz } from "@/lib/study";
import StudyShell, { ShellStat } from "./StudyShell";

type PdfJs = typeof import("pdfjs-dist");

let pdfJs: Promise<PdfJs> | null = null;

/** PDF.js, loaded the first time slides are opened (it's big, and only works in the browser). */
function loadPdfJs() {
  pdfJs ??= import("pdfjs-dist").then((lib) => {
    lib.GlobalWorkerOptions.workerSrc = new URL("pdfjs-dist/build/pdf.worker.min.mjs", import.meta.url).toString();
    return lib;
  });
  return pdfJs;
}

/** Where the reader is in a deck: the slide at the top of the view, and how far down it (0 to 1, gap included). */
interface Position {
  page: number;
  fraction: number;
}

const START: Position = { page: 1, fraction: 0 };
const positionKey = (deckId: number) => `studyjit.slides.${deckId}`;

/** Where the reader left off in a deck (like a bookmark), kept in this browser. */
function savedPosition(deckId: number): Position {
  try {
    const saved = localStorage.getItem(positionKey(deckId));
    if (!saved) return START;
    const value = JSON.parse(saved);
    // Earlier versions kept just the slide number.
    if (typeof value === "number") return { page: value || 1, fraction: 0 };
    return { page: Number(value.page) || 1, fraction: Math.min(1, Math.max(0, Number(value.fraction) || 0)) };
  } catch {
    return START;
  }
}

function savePosition(deckId: number, position: Position) {
  try {
    localStorage.setItem(positionKey(deckId), JSON.stringify(position));
  } catch {
    // Storage blocked: it opens at the start next time.
  }
}

/** The deck asked for in the address (?deck={fileId}, from the set's file list), else the first one. */
function initialDeck(decks: SlideDeck[]) {
  if (typeof window === "undefined") return decks[0]?.id ?? null;
  const asked = Number(new URLSearchParams(window.location.search).get("deck"));
  return decks.find((d) => d.id === asked)?.id ?? decks[0]?.id ?? null;
}

/** The lecture slides a set is made from, read like a book: scrolled through, reopened where you left off. */
export default function Slides({ quiz, onExit }: { quiz: StudyQuiz; onExit: () => void }) {
  const decks = quiz.slides;
  const [deckId, setDeckId] = useState<number | null>(() => initialDeck(decks));
  const deck = decks.find((d) => d.id === deckId) ?? decks[0];
  const [doc, setDoc] = useState<PDFDocumentProxy | null>(null);
  const [reading, setReading] = useState({ page: 1, progress: 0 });
  const [error, setError] = useState<string | null>(null);

  // Load the chosen deck's PDF.
  useEffect(() => {
    setDoc(null);
    setError(null);
    setReading({ page: 1, progress: 0 });
    if (!deck || deck.format !== "pdf") return;
    let live = true;
    let task: PDFDocumentLoadingTask | null = null;
    (async () => {
      const [lib, res] = await Promise.all([loadPdfJs(), apiFetch(`/api/items/files/${deck.id}/download`)]);
      if (!res.ok) throw new Error("Couldn't load these slides.");
      const data = new Uint8Array(await res.arrayBuffer());
      if (!live) return;
      // pdf.js 6 closes a document through the task that loaded it.
      task = lib.getDocument({ data });
      const loaded = await task.promise;
      if (!live) {
        task.destroy();
        return;
      }
      setDoc(loaded);
    })().catch((e) => live && setError((e as Error).message || "Couldn't open these slides."));
    return () => {
      live = false;
      task?.destroy();
    };
  }, [deck]);

  const pages = doc?.numPages ?? 0;

  return (
    <StudyShell
      mode="Slides"
      title={deck ? `${quiz.name} · ${deck.name}` : quiz.name}
      progress={pages ? reading.progress : undefined}
      onExit={onExit}
      right={pages > 0 && <ShellStat>{`${reading.page} / ${pages}`}</ShellStat>}
    >
      {decks.length > 1 && (
        <div className="-mx-4 px-4 mb-4 -mt-4 sm:-mt-6 flex gap-2 overflow-x-auto pb-1">
          {decks.map((d) => (
            <button
              key={d.id}
              onClick={() => setDeckId(d.id)}
              aria-pressed={d.id === deck?.id}
              className={`chip flex-shrink-0 max-w-[16rem] py-1.5 px-3 transition ${
                d.id === deck?.id ? "bg-btn text-white" : "bg-surface-2 text-muted hover:text-current"
              }`}
              title={d.name}
            >
              <Presentation className="w-3.5 h-3.5 flex-shrink-0" />
              <span className="truncate">{d.name}</span>
            </button>
          ))}
        </div>
      )}

      {!deck ? (
        <p className="text-muted text-center">This set has no slides.</p>
      ) : deck.format !== "pdf" ? (
        <DownloadOnly deck={deck} />
      ) : error ? (
        <div className="card p-8 text-center flex flex-col items-center gap-4">
          <p className="font-bold">{error}</p>
          <DownloadButton deck={deck} />
        </div>
      ) : !doc ? (
        <div className="card aspect-video flex flex-col items-center justify-center gap-3 text-muted">
          <Loader2 className="w-8 h-8 animate-spin text-brand" />
          Opening {deck.name}…
        </div>
      ) : (
        <Reader key={deck.id} doc={doc} deck={deck} onRead={setReading} />
      )}
    </StudyShell>
  );
}

const GAP = 16;

/**
 * Every slide in one scrolling column. Where you are is saved as you scroll (the slide at the top and how far into
 * it), so the deck reopens there, even at another window size; "Start over" goes back to the first slide.
 */
function Reader({
  doc,
  deck,
  onRead,
}: {
  doc: PDFDocumentProxy;
  deck: SlideDeck;
  onRead: (reading: { page: number; progress: number }) => void;
}) {
  const scroller = useRef<HTMLDivElement>(null);
  const pageEls = useRef<(HTMLDivElement | null)[]>([]);
  const position = useRef<Position>(savedPosition(deck.id));
  const [sizes, setSizes] = useState<{ width: number; height: number }[] | null>(null);
  const [box, setBox] = useState({ width: 0, height: 0 });
  const [near, setNear] = useState<Set<number>>(() => new Set());
  const [current, setCurrent] = useState(1);
  const [fullscreen, setFullscreen] = useState(false);
  const [resumed, setResumed] = useState<number | null>(() => (position.current.page > 1 || position.current.fraction > 0.05 ? position.current.page : null));
  const pages = doc.numPages;

  // Every page's size up front, so the column has its full height before anything is drawn and a saved place can be scrolled to.
  useEffect(() => {
    let live = true;
    Promise.all(Array.from({ length: pages }, (_, i) => doc.getPage(i + 1).then((p) => p.getViewport({ scale: 1 }))))
      .then((viewports) => live && setSizes(viewports.map((v) => ({ width: v.width, height: v.height }))))
      .catch(() => {});
    return () => {
      live = false;
    };
  }, [doc, pages]);

  useEffect(() => {
    const el = scroller.current;
    if (!el) return;
    const measure = () => setBox({ width: el.clientWidth, height: el.clientHeight });
    measure();
    const observer = new ResizeObserver(measure);
    observer.observe(el);
    return () => observer.disconnect();
  }, []);

  // Slides fit the width, but never taller than the view, so a whole slide is always on screen.
  const widthOf = (i: number) => {
    if (!sizes) return 0;
    const s = sizes[i];
    return Math.max(0, Math.min(box.width, ((box.height - GAP) * s.width) / s.height));
  };

  const topOf = (page: number) => pageEls.current[page - 1]?.offsetTop ?? 0;

  const scrollToPosition = useCallback((p: Position, smooth = false) => {
    const el = scroller.current;
    const pageEl = pageEls.current[p.page - 1];
    if (!el || !pageEl) return;
    el.scrollTo({ top: pageEl.offsetTop + p.fraction * (pageEl.offsetHeight + GAP), behavior: smooth ? "smooth" : "auto" });
  }, []);

  // Open at the saved place, and stay on it when the size changes (a resize, full screen).
  useLayoutEffect(() => {
    if (sizes && box.width) scrollToPosition(position.current);
  }, [sizes, box.width, box.height, fullscreen, scrollToPosition]);

  // Draw only the slides near the view, and let go of the rest.
  useEffect(() => {
    const root = scroller.current;
    if (!root || !sizes) return;
    const observer = new IntersectionObserver(
      (entries) =>
        setNear((before) => {
          const next = new Set(before);
          for (const e of entries) {
            const n = Number((e.target as HTMLElement).dataset.page);
            if (e.isIntersecting) next.add(n);
            else next.delete(n);
          }
          return next;
        }),
      { root, rootMargin: "150% 0px" }
    );
    pageEls.current.forEach((el) => el && observer.observe(el));
    return () => observer.disconnect();
  }, [sizes]);

  const saveTimer = useRef<ReturnType<typeof setTimeout> | null>(null);
  const reported = useRef("");
  const onScroll = () => {
    const el = scroller.current;
    if (!el || !sizes) return;
    const top = el.scrollTop;
    let page = 1;
    for (let n = 1; n <= pages; n++) {
      if (topOf(n) <= top + 1) page = n;
      else break;
    }
    const pageEl = pageEls.current[page - 1];
    const fraction = pageEl ? Math.min(1, Math.max(0, (top - pageEl.offsetTop) / (pageEl.offsetHeight + GAP))) : 0;
    position.current = { page, fraction };
    // The slide shown is the one across the middle of the view (so the last one counts once you reach the end).
    const middle = top + el.clientHeight / 2;
    let shown = 1;
    for (let n = 1; n <= pages; n++) if (topOf(n) <= middle) shown = n;
    const max = el.scrollHeight - el.clientHeight;
    setCurrent(shown);
    // To the nearest percent, so the page around the slides isn't drawn again at every pixel.
    const read = Math.round((max > 0 ? top / max : 1) * 100) / 100;
    if (reported.current !== `${shown}/${read}`) {
      reported.current = `${shown}/${read}`;
      onRead({ page: shown, progress: read });
    }
    if (resumed && Math.abs(page - resumed) > 1) setResumed(null);
    if (saveTimer.current) clearTimeout(saveTimer.current);
    saveTimer.current = setTimeout(() => savePosition(deck.id, position.current), 250);
  };

  useEffect(
    () => () => {
      if (saveTimer.current) clearTimeout(saveTimer.current);
      savePosition(deck.id, position.current);
    },
    [deck.id]
  );

  const go = (page: number) => {
    const to = Math.min(pages, Math.max(1, page));
    position.current = { page: to, fraction: 0 };
    savePosition(deck.id, position.current);
    scrollToPosition(position.current, true);
  };

  // The slide number being typed: it's gone to on Enter or on leaving the box, not at each digit.
  const [typed, setTyped] = useState<string | null>(null);
  const goTyped = () => {
    if (typed && Number(typed) !== current) go(Math.round(Number(typed)));
    setTyped(null);
  };

  const startOver = () => {
    setResumed(null);
    go(1);
  };

  useEffect(() => {
    const onKey = (e: KeyboardEvent) => {
      if (keyTaken(e)) return;
      if (["ArrowRight", "PageDown"].includes(e.key)) go(current + 1);
      else if (["ArrowLeft", "PageUp"].includes(e.key)) go(current - 1);
      else if (e.key === "Home") startOver();
      else if (e.key === "End") go(pages);
      else if (e.key === "f") toggleFullscreen();
      else return;
      e.preventDefault();
    };
    window.addEventListener("keydown", onKey);
    return () => window.removeEventListener("keydown", onKey);
  });

  useEffect(() => {
    const onChange = () => setFullscreen(document.fullscreenElement === scroller.current?.parentElement);
    document.addEventListener("fullscreenchange", onChange);
    return () => document.removeEventListener("fullscreenchange", onChange);
  }, []);

  function toggleFullscreen() {
    if (document.fullscreenElement) document.exitFullscreen().catch(() => {});
    else scroller.current?.parentElement?.requestFullscreen?.().catch(() => {});
  }

  useEffect(() => {
    if (!resumed) return;
    const timer = setTimeout(() => setResumed(null), 8000);
    return () => clearTimeout(timer);
  }, [resumed]);

  return (
    <div className="flex flex-col gap-3">
      <div className="flex items-center gap-2">
        <button onClick={startOver} disabled={current <= 1 && position.current.fraction === 0} className="btn-secondary px-3" title="Back to the first slide (Home)">
          <RotateCcw className="w-4 h-4" /> <span className="hidden sm:inline">Start over</span>
        </button>
        <div className="flex-1 flex items-center justify-center gap-2 text-sm text-muted">
          <button onClick={() => go(current - 1)} disabled={current <= 1} className="icon-btn" aria-label="Previous slide">
            <ChevronLeft className="w-5 h-5" />
          </button>
          <input
            type="number"
            min={1}
            max={pages}
            value={typed ?? current}
            onChange={(e) => setTyped(e.target.value)}
            onFocus={(e) => e.target.select()}
            onBlur={goTyped}
            onKeyDown={(e) => {
              if (e.key === "Enter") goTyped();
              if (e.key === "Escape") setTyped(null);
            }}
            className="input w-20 py-1.5 text-center tabular-nums"
            aria-label="Slide number"
          />
          <span className="hidden sm:inline">of {pages}</span>
          <button onClick={() => go(current + 1)} disabled={current >= pages} className="icon-btn" aria-label="Next slide">
            <ChevronRight className="w-5 h-5" />
          </button>
        </div>
        <button onClick={toggleFullscreen} className="icon-btn" aria-label="Full screen" title="Full screen (F)">
          <Maximize2 className="w-5 h-5" />
        </button>
      </div>

      <div className={`relative ${fullscreen ? "bg-black" : ""}`}>
        <div
          ref={scroller}
          onScroll={onScroll}
          tabIndex={0}
          className={`overflow-y-auto overscroll-contain outline-none rounded-2xl ${
            fullscreen ? "h-screen rounded-none" : "h-[calc(100dvh-15rem)] min-h-80 bg-surface-2/60"
          }`}
        >
          <div className="relative flex flex-col items-center" style={{ gap: GAP, paddingBottom: fullscreen ? 0 : GAP }}>
            {Array.from({ length: pages }, (_, i) => {
              const size = sizes?.[i];
              const width = widthOf(i);
              return (
                <div
                  key={i}
                  ref={(el) => {
                    pageEls.current[i] = el;
                  }}
                  data-page={i + 1}
                  className={`relative flex-shrink-0 bg-white ${fullscreen ? "" : "rounded-xl shadow-md ring-1 ring-stroke/60"} overflow-hidden`}
                  style={size ? { width, height: (width * size.height) / size.width } : { width: "100%", aspectRatio: "16 / 9" }}
                >
                  {size && near.has(i + 1) && <PageCanvas doc={doc} page={i + 1} width={width} />}
                </div>
              );
            })}
          </div>
        </div>

        <AnimatePresence>
          {resumed && (
            <motion.div
              initial={{ opacity: 0, y: -8 }}
              animate={{ opacity: 1, y: 0 }}
              exit={{ opacity: 0, y: -8 }}
              className="absolute top-3 left-1/2 -translate-x-1/2 z-10 flex items-center gap-3 rounded-full bg-black/75 pl-4 pr-1.5 py-1.5 text-sm text-white shadow-lg backdrop-blur"
            >
              <BookOpen className="w-4 h-4 flex-shrink-0" />
              <span className="whitespace-nowrap">Picked up at slide {current}</span>
              <button onClick={startOver} className="rounded-full bg-white/15 hover:bg-white/25 px-3 py-1 font-semibold whitespace-nowrap">
                Start from the beginning
              </button>
            </motion.div>
          )}
        </AnimatePresence>

        {fullscreen && (
          <>
            <button
              onClick={toggleFullscreen}
              aria-label="Exit full screen"
              className="absolute right-3 top-3 w-10 h-10 rounded-full bg-black/55 text-white flex items-center justify-center backdrop-blur"
            >
              <Minimize2 className="w-5 h-5" />
            </button>
            <span className="absolute bottom-3 left-1/2 -translate-x-1/2 rounded-full bg-black/55 px-3 py-1 text-sm font-semibold text-white tabular-nums">
              {current} / {pages}
            </span>
          </>
        )}
      </div>

      <div className="flex justify-center">
        <DownloadButton deck={deck} subtle />
      </div>
    </div>
  );
}

/** One slide drawn at its box's width, sharp on high-density screens; its pixels go when it scrolls far away. */
function PageCanvas({ doc, page, width }: { doc: PDFDocumentProxy; page: number; width: number }) {
  const canvas = useRef<HTMLCanvasElement>(null);
  const [drawn, setDrawn] = useState(false);

  useEffect(() => {
    if (!width || !canvas.current) return;
    let task: RenderTask | null = null;
    let live = true;
    (async () => {
      const pdfPage = await doc.getPage(page);
      if (!live || !canvas.current) return;
      const base = pdfPage.getViewport({ scale: 1 });
      // Past 2x nothing looks sharper, and a phone's 3x would take over twice the memory and time.
      const ratio = Math.min(2, window.devicePixelRatio || 1);
      const viewport = pdfPage.getViewport({ scale: (width / base.width) * ratio });
      const el = canvas.current;
      el.width = Math.floor(viewport.width);
      el.height = Math.floor(viewport.height);
      task = pdfPage.render({ canvas: el, viewport });
      await task.promise;
      if (live) setDrawn(true);
    })().catch(() => {
      // Cancelled by scrolling away or resizing; the next render takes over.
    });
    return () => {
      live = false;
      task?.cancel();
    };
  }, [doc, page, width]);

  useEffect(
    () => () => {
      // Free the bitmap; a long deck would otherwise hold every slide in memory.
      if (canvas.current) {
        canvas.current.width = 0;
        canvas.current.height = 0;
      }
    },
    []
  );

  return <canvas ref={canvas} className={`absolute inset-0 w-full h-full transition-opacity ${drawn ? "opacity-100" : "opacity-0"}`} />;
}

function DownloadButton({ deck, subtle }: { deck: SlideDeck; subtle?: boolean }) {
  const [busy, setBusy] = useState(false);
  const [failed, setFailed] = useState(false);
  return (
    <button
      onClick={async () => {
        setBusy(true);
        setFailed(false);
        await downloadFiles([deck]).catch(() => setFailed(true));
        setBusy(false);
      }}
      disabled={busy}
      className={subtle ? "btn-ghost text-sm" : "btn-primary"}
    >
      {busy ? <Loader2 className="w-4 h-4 animate-spin" /> : <Download className="w-4 h-4" />}
      <span className="min-w-0 break-words">{failed ? "Couldn't download it. Try again" : `Download ${deck.name}`}</span>
    </button>
  );
}

/** PowerPoint, Keynote and other presentation files, which the browser can't show. */
function DownloadOnly({ deck }: { deck: SlideDeck }) {
  return (
    <motion.div initial={{ opacity: 0, y: 16 }} animate={{ opacity: 1, y: 0 }} className="card p-8 sm:p-12 text-center flex flex-col items-center gap-4">
      <span className="w-14 h-14 rounded-2xl bg-gradient-to-br from-orange-500 to-red-500 text-white flex items-center justify-center shadow-md">
        <Presentation className="w-7 h-7" />
      </span>
      <div>
        <p className="text-xl font-bold">{deck.name}</p>
        <p className="text-muted mt-1 max-w-md">
          This is a presentation file, which opens in PowerPoint, Keynote or Google Slides. Upload it as a PDF to page through it here.
        </p>
      </div>
      <DownloadButton deck={deck} />
    </motion.div>
  );
}
