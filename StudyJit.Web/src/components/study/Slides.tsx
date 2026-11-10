"use client";

import { motion } from "framer-motion";
import { ChevronLeft, ChevronRight, Download, Loader2, Maximize2, Minimize2, Presentation } from "lucide-react";
import type { PDFDocumentProxy, RenderTask } from "pdfjs-dist";
import { useCallback, useEffect, useRef, useState } from "react";
import { apiFetch } from "@/lib/api";
import { downloadFiles } from "@/lib/courses";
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

const pageKey = (deckId: number) => `studyjit.slides.${deckId}`;

function savedPage(deckId: number) {
  try {
    return Number(localStorage.getItem(pageKey(deckId))) || 1;
  } catch {
    return 1;
  }
}

function savePage(deckId: number, page: number) {
  try {
    localStorage.setItem(pageKey(deckId), String(page));
  } catch {
    // Storage blocked: it starts from the first slide next time.
  }
}

/** The deck asked for in the address (?deck={fileId}, from the set's file list), else the first one. */
function initialDeck(decks: SlideDeck[]) {
  if (typeof window === "undefined") return decks[0]?.id ?? null;
  const asked = Number(new URLSearchParams(window.location.search).get("deck"));
  return decks.find((d) => d.id === asked)?.id ?? decks[0]?.id ?? null;
}

/** The lecture slides a set is made from, paged through one at a time with PDF.js. */
export default function Slides({ quiz, onExit }: { quiz: StudyQuiz; onExit: () => void }) {
  const decks = quiz.slides;
  const [deckId, setDeckId] = useState<number | null>(() => initialDeck(decks));
  const deck = decks.find((d) => d.id === deckId) ?? decks[0];
  const [doc, setDoc] = useState<PDFDocumentProxy | null>(null);
  const [page, setPage] = useState(1);
  const [error, setError] = useState<string | null>(null);

  // Load the chosen deck's PDF.
  useEffect(() => {
    setDoc(null);
    setError(null);
    if (!deck || deck.format !== "pdf") return;
    let live = true;
    let loaded: PDFDocumentProxy | null = null;
    (async () => {
      const [lib, res] = await Promise.all([loadPdfJs(), apiFetch(`/api/items/files/${deck.id}/download`)]);
      if (!res.ok) throw new Error("Couldn't load these slides.");
      const data = new Uint8Array(await res.arrayBuffer());
      if (!live) return;
      loaded = await lib.getDocument({ data }).promise;
      if (!live) {
        loaded.destroy();
        return;
      }
      setPage(Math.min(savedPage(deck.id), loaded.numPages));
      setDoc(loaded);
    })().catch((e) => live && setError((e as Error).message || "Couldn't open these slides."));
    return () => {
      live = false;
      loaded?.destroy();
    };
  }, [deck]);

  const pages = doc?.numPages ?? 0;
  const go = useCallback(
    (to: number) => {
      if (!deck || !pages) return;
      const next = Math.min(pages, Math.max(1, to));
      setPage(next);
      savePage(deck.id, next);
    },
    [deck, pages]
  );

  return (
    <StudyShell
      mode="Slides"
      title={deck ? `${quiz.name} · ${deck.name}` : quiz.name}
      progress={pages ? page / pages : undefined}
      onExit={onExit}
      right={pages > 0 && <ShellStat>{`${page} / ${pages}`}</ShellStat>}
    >
      {decks.length > 1 && (
        <div className="-mx-4 px-4 mb-5 flex gap-2 overflow-x-auto pb-1">
          {decks.map((d) => (
            <button
              key={d.id}
              onClick={() => setDeckId(d.id)}
              className={`chip flex-shrink-0 max-w-[16rem] py-1.5 px-3 transition ${
                d.id === deck?.id ? "bg-brand text-white" : "bg-surface-2 text-muted hover:text-current"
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
        <Viewer key={deck.id} doc={doc} deck={deck} page={page} go={go} />
      )}
    </StudyShell>
  );
}

function Viewer({ doc, deck, page, go }: { doc: PDFDocumentProxy; deck: SlideDeck; page: number; go: (page: number) => void }) {
  const frame = useRef<HTMLDivElement>(null);
  const [fullscreen, setFullscreen] = useState(false);
  const pages = doc.numPages;

  useEffect(() => {
    const onKey = (e: KeyboardEvent) => {
      if (e.target instanceof HTMLInputElement || e.target instanceof HTMLTextAreaElement) return;
      if (["ArrowRight", "ArrowDown", "PageDown", " "].includes(e.key)) go(page + 1);
      else if (["ArrowLeft", "ArrowUp", "PageUp"].includes(e.key)) go(page - 1);
      else if (e.key === "Home") go(1);
      else if (e.key === "End") go(pages);
      else if (e.key === "f") toggleFullscreen();
      else return;
      e.preventDefault();
    };
    window.addEventListener("keydown", onKey);
    return () => window.removeEventListener("keydown", onKey);
  });

  useEffect(() => {
    const onChange = () => setFullscreen(document.fullscreenElement === frame.current);
    document.addEventListener("fullscreenchange", onChange);
    return () => document.removeEventListener("fullscreenchange", onChange);
  }, []);

  function toggleFullscreen() {
    if (document.fullscreenElement) document.exitFullscreen().catch(() => {});
    else frame.current?.requestFullscreen?.().catch(() => {});
  }

  // Swipe left or right on a phone.
  const touchX = useRef<number | null>(null);

  return (
    <div className="flex flex-col gap-4">
      <div
        ref={frame}
        className={`relative group select-none ${fullscreen ? "bg-black flex items-center justify-center" : ""}`}
        onTouchStart={(e) => (touchX.current = e.touches[0].clientX)}
        onTouchEnd={(e) => {
          if (touchX.current == null) return;
          const dx = e.changedTouches[0].clientX - touchX.current;
          touchX.current = null;
          if (Math.abs(dx) > 50) go(dx < 0 ? page + 1 : page - 1);
        }}
      >
        <PageCanvas doc={doc} page={page} fullscreen={fullscreen} />

        <button
          onClick={() => go(page - 1)}
          disabled={page <= 1}
          aria-label="Previous slide"
          className="absolute left-2 top-1/2 -translate-y-1/2 w-11 h-11 rounded-full bg-black/45 text-white flex items-center justify-center backdrop-blur transition opacity-0 group-hover:opacity-100 focus:opacity-100 disabled:!opacity-0"
        >
          <ChevronLeft className="w-6 h-6" />
        </button>
        <button
          onClick={() => go(page + 1)}
          disabled={page >= pages}
          aria-label="Next slide"
          className="absolute right-2 top-1/2 -translate-y-1/2 w-11 h-11 rounded-full bg-black/45 text-white flex items-center justify-center backdrop-blur transition opacity-0 group-hover:opacity-100 focus:opacity-100 disabled:!opacity-0"
        >
          <ChevronRight className="w-6 h-6" />
        </button>
        <button
          onClick={toggleFullscreen}
          aria-label={fullscreen ? "Exit full screen" : "Full screen"}
          className="absolute right-2 top-2 w-10 h-10 rounded-full bg-black/45 text-white flex items-center justify-center backdrop-blur transition opacity-0 group-hover:opacity-100 focus:opacity-100"
        >
          {fullscreen ? <Minimize2 className="w-5 h-5" /> : <Maximize2 className="w-5 h-5" />}
        </button>
        {fullscreen && (
          <span className="absolute bottom-3 left-1/2 -translate-x-1/2 rounded-full bg-black/55 px-3 py-1 text-sm font-semibold text-white tabular-nums">
            {page} / {pages}
          </span>
        )}
      </div>

      <div className="flex items-center gap-2">
        <button onClick={() => go(page - 1)} disabled={page <= 1} className="btn-secondary px-3">
          <ChevronLeft className="w-4 h-4" /> <span className="hidden sm:inline">Previous</span>
        </button>
        <label className="flex-1 flex items-center justify-center gap-2 text-sm text-muted">
          Slide
          <input
            type="number"
            min={1}
            max={pages}
            value={page}
            onChange={(e) => go(Number(e.target.value))}
            className="input w-20 py-1.5 text-center tabular-nums"
            aria-label="Slide number"
          />
          of {pages}
        </label>
        <button onClick={() => go(page + 1)} disabled={page >= pages} className="btn-secondary px-3">
          <span className="hidden sm:inline">Next</span> <ChevronRight className="w-4 h-4" />
        </button>
      </div>

      <Thumbnails doc={doc} page={page} go={go} />

      <div className="flex justify-center">
        <DownloadButton deck={deck} subtle />
      </div>
    </div>
  );
}

/** One page, drawn to fit the width (and, in full screen, the screen), sharp on high-density displays. */
function PageCanvas({ doc, page, fullscreen }: { doc: PDFDocumentProxy; page: number; fullscreen: boolean }) {
  const box = useRef<HTMLDivElement>(null);
  const canvas = useRef<HTMLCanvasElement>(null);
  const [size, setSize] = useState({ width: 0, height: 0 });
  const [drawn, setDrawn] = useState(false);

  useEffect(() => {
    const el = box.current;
    if (!el) return;
    const measure = () => setSize({ width: el.clientWidth, height: window.innerHeight });
    measure();
    const observer = new ResizeObserver(measure);
    observer.observe(el);
    window.addEventListener("resize", measure);
    return () => {
      observer.disconnect();
      window.removeEventListener("resize", measure);
    };
  }, [fullscreen]);

  useEffect(() => {
    if (!size.width || !canvas.current) return;
    let task: RenderTask | null = null;
    let live = true;
    (async () => {
      const pdfPage = await doc.getPage(page);
      if (!live || !canvas.current) return;
      const base = pdfPage.getViewport({ scale: 1 });
      // Fit the width; leave room for the header and controls (or the whole screen in full screen).
      const maxHeight = fullscreen ? size.height : Math.max(240, size.height - 260);
      const scale = Math.min(size.width / base.width, maxHeight / base.height);
      const viewport = pdfPage.getViewport({ scale });
      const ratio = window.devicePixelRatio || 1;
      const el = canvas.current;
      el.width = Math.floor(viewport.width * ratio);
      el.height = Math.floor(viewport.height * ratio);
      el.style.width = `${Math.floor(viewport.width)}px`;
      el.style.height = `${Math.floor(viewport.height)}px`;
      task = pdfPage.render({ canvas: el, viewport, transform: ratio !== 1 ? [ratio, 0, 0, ratio, 0, 0] : undefined });
      await task.promise;
      if (live) setDrawn(true);
    })().catch(() => {
      // A render cancelled by turning the page; the next one takes over.
    });
    return () => {
      live = false;
      task?.cancel();
    };
  }, [doc, page, size, fullscreen]);

  return (
    <div ref={box} className={`w-full flex justify-center ${fullscreen ? "h-full items-center" : ""}`}>
      <canvas
        ref={canvas}
        className={`bg-white ${fullscreen ? "" : "rounded-xl shadow-lg ring-1 ring-stroke/60"} ${drawn ? "" : "opacity-0"}`}
      />
    </div>
  );
}

/** A strip of small slides to jump between; each is drawn once it scrolls into view. */
function Thumbnails({ doc, page, go }: { doc: PDFDocumentProxy; page: number; go: (page: number) => void }) {
  const strip = useRef<HTMLDivElement>(null);

  useEffect(() => {
    const current = strip.current?.querySelector<HTMLElement>(`[data-page="${page}"]`);
    current?.scrollIntoView({ block: "nearest", inline: "center", behavior: "smooth" });
  }, [page]);

  return (
    <div ref={strip} className="-mx-4 px-4 flex gap-3 overflow-x-auto pb-2 snap-x">
      {Array.from({ length: doc.numPages }, (_, i) => i + 1).map((n) => (
        <button
          key={n}
          data-page={n}
          onClick={() => go(n)}
          className={`snap-center flex-shrink-0 flex flex-col items-center gap-1 rounded-lg p-1 transition ${
            n === page ? "bg-brand-soft ring-2 ring-brand" : "hover:bg-surface-2"
          }`}
          aria-label={`Slide ${n}`}
          aria-current={n === page ? "true" : undefined}
        >
          <Thumbnail doc={doc} page={n} root={strip} />
          <span className={`text-xs tabular-nums ${n === page ? "font-bold text-brand" : "text-muted"}`}>{n}</span>
        </button>
      ))}
    </div>
  );
}

const ThumbWidth = 128;

function Thumbnail({ doc, page, root }: { doc: PDFDocumentProxy; page: number; root: React.RefObject<HTMLDivElement | null> }) {
  const canvas = useRef<HTMLCanvasElement>(null);
  const [visible, setVisible] = useState(false);

  useEffect(() => {
    const el = canvas.current;
    if (!el || visible) return;
    const observer = new IntersectionObserver((entries) => entries.some((e) => e.isIntersecting) && setVisible(true), {
      root: root.current,
      rootMargin: "0px 400px",
    });
    observer.observe(el);
    return () => observer.disconnect();
  }, [root, visible]);

  useEffect(() => {
    if (!visible) return;
    let task: RenderTask | null = null;
    let live = true;
    (async () => {
      const pdfPage = await doc.getPage(page);
      if (!live || !canvas.current) return;
      const base = pdfPage.getViewport({ scale: 1 });
      const ratio = window.devicePixelRatio || 1;
      const viewport = pdfPage.getViewport({ scale: (ThumbWidth / base.width) * ratio });
      const el = canvas.current;
      el.width = Math.floor(viewport.width);
      el.height = Math.floor(viewport.height);
      el.style.height = `${Math.floor(viewport.height / ratio)}px`;
      task = pdfPage.render({ canvas: el, viewport });
      await task.promise;
    })().catch(() => {});
    return () => {
      live = false;
      task?.cancel();
    };
  }, [doc, page, visible]);

  return <canvas ref={canvas} style={{ width: ThumbWidth, height: (ThumbWidth * 9) / 16 }} className="rounded bg-white ring-1 ring-stroke/60" />;
}

function DownloadButton({ deck, subtle }: { deck: SlideDeck; subtle?: boolean }) {
  const [busy, setBusy] = useState(false);
  return (
    <button
      onClick={async () => {
        setBusy(true);
        await downloadFiles([deck]).catch(() => {});
        setBusy(false);
      }}
      disabled={busy}
      className={subtle ? "btn-ghost text-sm" : "btn-primary"}
    >
      {busy ? <Loader2 className="w-4 h-4 animate-spin" /> : <Download className="w-4 h-4" />} Download {deck.name}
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
