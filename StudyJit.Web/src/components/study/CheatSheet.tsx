"use client";

import { motion } from "framer-motion";
import { AlertTriangle, ArrowUpDown, BookA, Check, Copy, Lightbulb, ListOrdered, Loader2, Maximize2, Printer, ScrollText, Sigma, Sparkles, type LucideIcon } from "lucide-react";
import { Fragment, useCallback, useEffect, useLayoutEffect, useMemo, useRef, useState } from "react";
import { loadQuiz, type StudyQuiz } from "@/lib/study";
import { usePoll } from "@/lib/hooks";
import { cheatSheetSizes, quizStatus, setCheatSheetOrder, type CheatSheetOrder, type CheatSheetSize } from "@/lib/courses";
import CheatSheetOrderModal, { chunksOf, orderChunks } from "./CheatSheetOrder";
import RegenerateModal from "@/components/RegenerateModal";
import StudyShell from "./StudyShell";

/** Each section's colours, cycled; a "mistakes" section always gets the warning one. */
const palette = [
  { bar: "from-blue-500 to-sky-400", icon: "bg-blue-500/15 text-blue-600 dark:text-blue-400", mark: "bg-blue-400/25", pill: "bg-blue-500/12 text-blue-700 dark:text-blue-300" },
  { bar: "from-violet-500 to-fuchsia-400", icon: "bg-violet-500/15 text-violet-600 dark:text-violet-400", mark: "bg-violet-400/25", pill: "bg-violet-500/12 text-violet-700 dark:text-violet-300" },
  { bar: "from-emerald-500 to-teal-400", icon: "bg-emerald-500/15 text-emerald-600 dark:text-emerald-400", mark: "bg-emerald-400/25", pill: "bg-emerald-500/12 text-emerald-700 dark:text-emerald-300" },
  { bar: "from-amber-500 to-yellow-400", icon: "bg-amber-500/15 text-amber-600 dark:text-amber-400", mark: "bg-amber-300/40", pill: "bg-amber-500/15 text-amber-700 dark:text-amber-300" },
  { bar: "from-cyan-500 to-teal-300", icon: "bg-cyan-500/15 text-cyan-600 dark:text-cyan-400", mark: "bg-cyan-400/25", pill: "bg-cyan-500/12 text-cyan-700 dark:text-cyan-300" },
  { bar: "from-indigo-500 to-blue-400", icon: "bg-indigo-500/15 text-indigo-600 dark:text-indigo-400", mark: "bg-indigo-400/25", pill: "bg-indigo-500/12 text-indigo-700 dark:text-indigo-300" },
];
const warning = { bar: "from-rose-500 to-red-400", icon: "bg-rose-500/15 text-rose-600 dark:text-rose-400", mark: "bg-rose-400/25", pill: "bg-rose-500/12 text-rose-700 dark:text-rose-300" };
type Tone = (typeof palette)[number];

type Line =
  | { kind: "term"; term: string; meaning: string }
  | { kind: "bullet"; text: string }
  | { kind: "step"; n: number; text: string }
  | { kind: "text"; text: string }
  | { kind: "code"; lang: string; code: string };

interface Section {
  title: string;
  lines: Line[];
}

/** Splits the sheet's Markdown into titled sections of definitions, bullets, steps and text. */
function parse(markdown: string): Section[] {
  const sections: Section[] = [];
  let current: Section | null = null;
  let fence: { lang: string; lines: string[] } | null = null;
  const section = () => (current ??= sections[sections.push({ title: "Essentials", lines: [] }) - 1]);
  for (const raw of markdown.replace(/\r/g, "").split("\n")) {
    const line = raw.trim();
    // ``` fenced examples keep their lines and indentation as written.
    const fenceMark = /^(?:[-*]\s+)?```\s*([\w+#.-]*)/.exec(line);
    if (fence) {
      if (line.startsWith("```")) {
        section().lines.push({ kind: "code", lang: fence.lang, code: dedent(fence.lines) });
        fence = null;
      } else fence.lines.push(raw);
      continue;
    }
    if (fenceMark) {
      fence = { lang: fenceMark[1], lines: [] };
      continue;
    }
    if (!line) continue;
    const heading = /^#{1,3}\s+(.*)$/.exec(line);
    if (heading) {
      current = { title: heading[1].replace(/\*\*/g, ""), lines: [] };
      sections.push(current);
      continue;
    }
    current ??= sections[sections.push({ title: "Essentials", lines: [] }) - 1];
    const bullet = /^[-*•]\s+(.*)$/.exec(line);
    const step = /^(\d+)[.)]\s+(.*)$/.exec(line);
    const body = bullet?.[1] ?? line;
    // "**Term**: meaning" or "Term: meaning", with a short term, reads as a definition.
    const term = /^\*\*(.{1,60}?)\*\*\s*[:–—-]\s+(.+)$/.exec(body) ?? (bullet ? /^([^:*`]{1,40}):\s+(.+)$/.exec(body) : null);
    if (step) current.lines.push({ kind: "step", n: Number(step[1]), text: step[2] });
    else if (term) current.lines.push({ kind: "term", term: term[1], meaning: term[2] });
    else if (bullet) current.lines.push({ kind: "bullet", text: body });
    else current.lines.push({ kind: "text", text: line });
  }
  if (fence) section().lines.push({ kind: "code", lang: fence.lang, code: dedent(fence.lines) });
  return sections.filter((s) => s.lines.length > 0).map((s) => ({ ...s, lines: explainFirst(s.lines) }));
}

/** An example followed by the definitions that explain it moves below them, so each label reads above its code. */
function explainFirst(lines: Line[]): Line[] {
  const out = [...lines];
  for (let i = 0; i < out.length; i++) {
    if (out[i].kind !== "code" || out[i - 1]?.kind === "term") continue;
    let end = i + 1;
    while (out[end]?.kind === "term") end++;
    if (end > i + 1) {
      out.splice(end - 1, 0, ...out.splice(i, 1));
      i = end - 1;
    }
  }
  return out;
}

/** Drops the indentation every line of a code block shares (e.g. from sitting under a bullet). */
function dedent(lines: string[]): string {
  const indents = lines.filter((l) => l.trim()).map((l) => /^\s*/.exec(l)![0].length);
  const cut = indents.length ? Math.min(...indents) : 0;
  return lines.map((l) => l.slice(cut)).join("\n").replace(/^\n+|\s+$/g, "");
}

function iconFor(title: string, lines: Line[]): LucideIcon {
  const t = title.toLowerCase();
  if (/mistake|pitfall|avoid|trap|careful|watch out/.test(t)) return AlertTriangle;
  if (/formula|equation|calculat|math|rule/.test(t)) return Sigma;
  if (/term|definition|vocab|glossary|concept/.test(t)) return BookA;
  if (/step|process|procedure|how to|sequence|order/.test(t) || lines.some((l) => l.kind === "step")) return ListOrdered;
  if (/tip|remember|key|takeaway|summary/.test(t)) return Lightbulb;
  return Sparkles;
}

/** **bold** as a highlighter mark, `code` as a monospace chip. */
function Inline({ text, tone }: { text: string; tone: Tone }) {
  return (
    <>
      {text.split(/(\*\*[^*]+\*\*|`[^`]+`)/g).map((part, i) =>
        part.startsWith("**") && part.endsWith("**") ? (
          <mark key={i} className={`rounded px-0.5 font-bold text-foreground print:text-black! ${tone.mark} [box-decoration-break:clone]`}>
            {part.slice(2, -2)}
          </mark>
        ) : part.startsWith("`") && part.endsWith("`") ? (
          <code
            key={i}
            // Short code stays on one line; longer code wraps inside the card (anywhere, as code has few spaces) rather than run off its edge.
            // break-spaces, not pre-wrap: a space at a line's end moves down instead of hanging past the card's edge with the chip.
            // Inline padding doesn't make a line taller, so a chip keeps it small enough not to reach the lines around it.
            className={`rounded-md bg-surface-2 border border-stroke px-1.5 py-px font-mono text-[0.85em] text-foreground [box-decoration-break:clone] ${
              part.length <= 30 ? "whitespace-nowrap" : "whitespace-break-spaces [overflow-wrap:anywhere]"
            } sheet:py-0 sheet:px-[0.2em] sheet:rounded-sm sheet:border-[0.5px] sheet:whitespace-break-spaces sheet:[overflow-wrap:anywhere]`}
          >
            {part.slice(1, -1)}
          </code>
        ) : (
          <Fragment key={i}>{part}</Fragment>
        )
      )}
    </>
  );
}

/**
 * The paper a size-limited sheet prints on: its page, margins, how much of it holds text (inches), how many pages and
 * columns. The type is sized to fill exactly that.
 */
const papers: Partial<Record<CheatSheetSize, { page: string; margin: number; width: number; height: number; pages: number; columns: number }>> = {
  letter_2: { page: "letter", margin: 0.35, width: 7.8, height: 10.3, pages: 2, columns: 3 },
  letter_1: { page: "letter", margin: 0.35, width: 7.8, height: 10.3, pages: 1, columns: 3 },
  card: { page: "5in 3in", margin: 0.15, width: 4.7, height: 2.7, pages: 2, columns: 2 },
};

/** Smallest and largest type (pt) the sheet is printed at; the largest that fits is used. */
const MIN_FONT = 5;
const MAX_FONT = 16;
/** The gap between columns, on paper (inches). */
const COLUMN_GAP = 0.12;

/**
 * The largest type at which the sheet fits its paper. For a moment, before anything is painted, the sheet is laid out
 * as its pages side by side: one page's height, with all the pages' columns across (two letter sides: six columns, the
 * first three page one's). That is exactly how the printer flows the columns from page to page, so the sheet fits when
 * nothing spills past the last column or out of the bottom. sheet-measuring on <html> turns the paper styles on meanwhile.
 */
function fitToPaper(el: HTMLElement, paper: NonNullable<(typeof papers)[CheatSheetSize]>) {
  const root = document.documentElement;
  const saved = el.getAttribute("style") ?? "";
  root.classList.add("sheet-measuring");
  try {
    Object.assign(el.style, {
      width: `${paper.pages * paper.width + (paper.pages - 1) * COLUMN_GAP}in`,
      height: `${paper.height}in`,
      columnCount: String(paper.pages * paper.columns),
      columnGap: `${COLUMN_GAP}in`,
      columnFill: "auto",
      overflow: "hidden",
    });
    const fitsAt = (pt: number) => {
      el.style.setProperty("--sheet-font", `${pt}pt`);
      // Spilling shows as extra columns to the right, or, when a piece can't be split, as running out of the bottom.
      return el.scrollWidth <= el.clientWidth + 1 && el.scrollHeight <= el.clientHeight + 1;
    };
    if (!fitsAt(MIN_FONT)) return { font: MIN_FONT, fits: false };
    if (fitsAt(MAX_FONT)) return { font: MAX_FONT, fits: true };
    let lo = MIN_FONT;
    let hi = MAX_FONT;
    while (hi - lo > 0.05) {
      const mid = (lo + hi) / 2;
      if (fitsAt(mid)) lo = mid;
      else hi = mid;
    }
    return { font: Math.floor(lo * 10) / 10, fits: true };
  } finally {
    el.setAttribute("style", saved);
    root.classList.remove("sheet-measuring");
  }
}

/** The set's cheat sheet: colour-coded section cards to skim, copy or print, sized to the paper the student may bring. */
export default function CheatSheet({ quiz, onExit }: { quiz: StudyQuiz; onExit: () => void }) {
  const [copied, setCopied] = useState(false);
  // The sheet as last loaded: rewriting it (e.g. at a new size) replaces it here once the AI is done.
  const [current, setCurrent] = useState(quiz);
  const [choosing, setChoosing] = useState(false);
  const [rewriting, setRewriting] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [ordering, setOrdering] = useState(false);
  // The sheet's Markdown with its sections in the chosen order: shown, printed and copied that way.
  const chunks = useMemo(() => chunksOf(current.cheatSheet), [current.cheatSheet]);
  const ordered = useMemo(
    () => orderChunks(chunks, current.cheatSheetOrder, current.cheatSheetSections),
    [chunks, current.cheatSheetOrder, current.cheatSheetSections]
  );
  const markdown = useMemo(() => ordered.map((c) => c.text).join("").trim(), [ordered]);
  const sections = useMemo(() => parse(markdown), [markdown]);
  const changeOrder = (order: CheatSheetOrder, titles: string[]) => {
    const before = current;
    setCurrent((q) => ({ ...q, cheatSheetOrder: order, cheatSheetSections: titles }));
    setCheatSheetOrder(current.id, order, titles).catch((e) => {
      setCurrent((q) => ({ ...q, cheatSheetOrder: before.cheatSheetOrder, cheatSheetSections: before.cheatSheetSections }));
      setError((e as Error).message);
    });
  };
  const termCount = sections.reduce((n, s) => n + s.lines.filter((l) => l.kind === "term").length, 0);
  const words = useMemo(() => current.cheatSheet.split(/\s+/).filter((w) => /[\p{L}\p{N}]/u.test(w)).length, [current.cheatSheet]);
  const size = cheatSheetSizes.find((s) => s.size === current.cheatSheetSize) ?? cheatSheetSizes[0];
  const paper = papers[current.cheatSheetSize];
  const dense = !!paper;
  const sheetRef = useRef<HTMLDivElement>(null);
  const [fit, setFit] = useState<{ font: number; fits: boolean } | null>(null);
  const refit = useCallback(() => {
    if (paper && sheetRef.current) setFit(fitToPaper(sheetRef.current, paper));
  }, [paper]);
  // Sized whenever the sheet or its paper changes, once the fonts are in, whenever its laid-out size settles (cards
  // can still be growing in after the first paint), and again just before printing.
  useLayoutEffect(refit, [refit, markdown]);
  useEffect(() => {
    document.fonts?.ready.then(refit);
    window.addEventListener("beforeprint", refit);
    // Measuring puts the sheet's own size back before anything is painted, so this only fires on real changes.
    const observer = new ResizeObserver(() => refit());
    if (sheetRef.current) observer.observe(sheetRef.current);
    return () => {
      window.removeEventListener("beforeprint", refit);
      observer.disconnect();
    };
  }, [refit]);
  // While printing, the page is named after the sheet, so a browser that still prints its header shows that, not the site.
  useEffect(() => {
    let title = document.title;
    const before = () => {
      title = document.title;
      document.title = current.name;
    };
    const after = () => (document.title = title);
    window.addEventListener("beforeprint", before);
    window.addEventListener("afterprint", after);
    return () => {
      window.removeEventListener("beforeprint", before);
      window.removeEventListener("afterprint", after);
    };
  }, [current.name]);

  usePoll(rewriting, 4, async () => {
    const now = await quizStatus(current.id);
    if (now?.generation_status === "queued" || now?.generation_status === "pending") return;
    const next = await loadQuiz(current.id);
    if (next.status === "queued" || next.status === "pending") return;
    setRewriting(false);
    if (next.status === "failed") setError("Rewriting the cheat sheet failed; the old one is still here. Try again in a moment.");
    setCurrent(next);
  });

  return (
    <StudyShell
      mode="Cheat sheet"
      title={current.name}
      onExit={onExit}
      right={
        <>
          <button onClick={() => setChoosing(true)} className="btn-secondary px-3 py-1.5 text-sm" disabled={rewriting} title="Size and rewrite" aria-label="Size and rewrite">
            {rewriting ? <Loader2 className="w-4 h-4 animate-spin" /> : <Maximize2 className="w-4 h-4" />}
            <span className="hidden sm:inline">{rewriting ? "Rewriting…" : "Size"}</span>
          </button>
          <button onClick={() => setOrdering(true)} className="btn-secondary px-3 py-1.5 text-sm" title="Section order" aria-label="Section order">
            <ArrowUpDown className="w-4 h-4" />
            <span className="hidden sm:inline">Order</span>
          </button>
          <button
            onClick={async () => {
              try {
                await navigator.clipboard.writeText(markdown);
                setCopied(true);
                setTimeout(() => setCopied(false), 1500);
              } catch {
                setError("Couldn't copy it. Your browser may be blocking the clipboard.");
              }
            }}
            className="icon-btn"
            title="Copy as text" aria-label="Copy as text"
          >
            {copied ? <Check className="w-4 h-4 text-emerald-500" /> : <Copy className="w-4 h-4" />}
          </button>
          <button onClick={() => window.print()} aria-label="Print" className="btn-secondary px-3 py-1.5 text-sm">
            <Printer className="w-4 h-4" /> <span className="hidden sm:inline">Print</span>
          </button>
        </>
      }
    >
      {/* Page margin boxes of its own (empty) turn off the browser's printed header and footer: no date, title, link or page numbers. */}
      <style>{`@page { ${paper ? `size: ${paper.page}; margin: ${paper.margin}in;` : "margin: 0.5in;"} @top-left { content: ""; } @bottom-right { content: ""; } }`}</style>
      <RegenerateModal
        isOpen={choosing}
        onClose={() => setChoosing(false)}
        quizIds={[current.id]}
        initialParts={["cheat_sheet"]}
        format={{ size: current.cheatSheetSize, handwritten: current.cheatSheetHandwritten }}
        onDone={async (parts) => {
          setChoosing(false);
          setError(null);
          setRewriting(true);
          // The new size shows straight away; the sheet itself follows when it's written.
          const next = await loadQuiz(current.id).catch(() => null);
          if (next) setCurrent({ ...next, cheatSheet: parts.includes("cheat_sheet") ? current.cheatSheet : next.cheatSheet });
        }}
      />
      <CheatSheetOrderModal
        isOpen={ordering}
        onClose={() => setOrdering(false)}
        order={current.cheatSheetOrder}
        titles={ordered.flatMap((c) => (c.title === null ? [] : [c.title]))}
        onChange={changeOrder}
      />
      {fit && !fit.fits && !rewriting && (
        <div className="print:hidden mb-5 flex items-center gap-3 rounded-2xl border border-amber-500/40 bg-amber-500/10 px-5 py-3 text-sm">
          <AlertTriangle className="w-4 h-4 text-amber-500 flex-shrink-0" />
          <span className="flex-1">
            Even at {MIN_FONT}pt this doesn&apos;t fit on {size.label.toLowerCase()}. Rewrite it with <b>Size</b> to shorten it, or pick a smaller
            size there.
          </span>
        </div>
      )}
      {(rewriting || error) && (
        <div
          className={`print:hidden mb-5 flex items-center gap-3 rounded-2xl border px-5 py-3 text-sm ${
            error ? "border-red-500/40 text-red-600 dark:text-red-400" : "border-brand/30 bg-brand-soft"
          }`}
        >
          {error ? <AlertTriangle className="w-4 h-4 flex-shrink-0" /> : <Loader2 className="w-4 h-4 animate-spin text-brand flex-shrink-0" />}
          <span className="flex-1">
            {error ?? `Rewriting it to fit ${size.label.toLowerCase()}${current.cheatSheetHandwritten ? ", written by hand" : ""}. It appears here when it's done; you can leave this page.`}
          </span>
        </div>
      )}

      {/* Title strip */}
      {/* On paper the sheet is only its content: no title strip. */}
      <motion.header
        initial={{ opacity: 0, y: 16 }}
        animate={{ opacity: 1, y: 0 }}
        className={`print:hidden relative overflow-hidden rounded-3xl bg-gradient-to-br from-amber-500 via-orange-500 to-rose-500 p-6 sm:p-8 text-white shadow-xl mb-6 print:shadow-none print:rounded-none print:p-0 print:mb-4 print:bg-none print:text-black ${
          dense ? "print:hidden" : ""
        }`}
      >
        <div className="absolute -right-10 -top-10 h-48 w-48 rounded-full bg-white/15 print:hidden" />
        <div className="absolute right-24 -bottom-16 h-32 w-32 rounded-full bg-white/10 print:hidden" />
        <div className="relative flex items-center gap-4">
          <span className="w-14 h-14 rounded-2xl bg-white/20 backdrop-blur flex items-center justify-center print:hidden">
            <ScrollText className="w-7 h-7" />
          </span>
          <div className="min-w-0">
            <p className="text-xs font-extrabold uppercase tracking-[0.2em] text-white/80 print:text-black/60">Cheat sheet</p>
            <h1 className="text-2xl sm:text-3xl font-extrabold truncate">{current.name}</h1>
            <p className="text-sm text-white/85 print:text-black/60">
              {sections.length} section{sections.length === 1 ? "" : "s"}
              {termCount > 0 && ` · ${termCount} definitions`}
              {` · ~${words} words`}
              <span className="print:hidden">
                {` · ${dense ? size.label : "Full length"}${dense && current.cheatSheetHandwritten ? ", by hand" : ""}`}
                {fit && (fit.fits ? ` · prints at ${fit.font}pt` : ` · too long to print on it`)}
              </span>
            </p>
          </div>
        </div>
      </motion.header>

      {/* Section cards, flowing in columns */}
      {/* Size-limited sheets print dense: more columns, small type, thin cards, to use the paper the student may bring. */}
      <div
        className={`columns-1 md:columns-2 xl:columns-3 gap-5 ${
          dense
            ? `${paper!.columns === 2 ? "sheet:columns-2" : "sheet:columns-3"} sheet:gap-[var(--sheet-gap)] sheet:w-[var(--sheet-width)] sheet:text-[length:var(--sheet-font)] sheet:leading-[1.3]`
            : "print:columns-2 print:gap-4"
        }`}
        ref={sheetRef}
        style={dense ? ({ "--sheet-width": `${paper!.width}in`, "--sheet-gap": `${COLUMN_GAP}in`, "--sheet-font": `${fit?.font ?? 7}pt` } as React.CSSProperties) : undefined}
      >
        {sections.map((section, i) => {
          const Icon = iconFor(section.title, section.lines);
          const tone = Icon === AlertTriangle ? warning : palette[i % palette.length];
          return (
            <motion.section
              key={i}
              initial={{ opacity: 0, y: 20 }}
              animate={{ opacity: 1, y: 0 }}
              transition={{ delay: 0.05 + i * 0.06, duration: 0.4 }}
              // On paper, a card may run on into the next column, so columns fill to the bottom instead of leaving gaps. A card
              // can only be split while it isn't clipped or moving, so its clipping and its slide-in are off there.
              className={`card relative overflow-hidden mb-5 break-inside-avoid print:shadow-none ${
                dense ? "sheet:overflow-visible sheet:[transform:none]! sheet:[opacity:1]! sheet:mb-[0.4em] sheet:rounded-md sheet:break-inside-auto sheet:[box-decoration-break:clone] sheet:shadow-none" : "print:mb-3"
              }`}
            >
              <div className={`h-1.5 bg-gradient-to-r ${tone.bar} ${dense ? "sheet:h-0.5" : ""}`} />
              <div className={`p-5 ${dense ? "sheet:px-[0.4em] sheet:py-[0.3em]" : "print:p-3"}`}>
                <h2 className={`flex items-center gap-2.5 mb-3 ${dense ? "sheet:mb-[0.2em] sheet:gap-1" : ""}`}>
                  <span className={`w-8 h-8 rounded-xl flex items-center justify-center flex-shrink-0 ${tone.icon} print:text-black! ${dense ? "sheet:hidden" : ""}`}>
                    <Icon className="w-4 h-4" />
                  </span>
                  <span className="font-extrabold leading-tight min-w-0 [overflow-wrap:anywhere]">
                    {/* Numbered in the order shown, so a section can be found by number, on screen and on paper. */}
                    <span className="mr-1.5 tabular-nums text-muted">{i + 1}.</span>
                    {section.title}
                  </span>
                </h2>
                {/* Text with no spaces (code, URLs, long identifiers) breaks wherever it must, so nothing runs past the card. */}
                <div className={`flex flex-col gap-2 min-w-0 text-[0.92rem] leading-snug [overflow-wrap:anywhere] ${dense ? "sheet:gap-[0.15em] sheet:text-[1em] sheet:leading-[1.3]" : ""}`}>
                  {section.lines.map((line, j) =>
                    line.kind === "term" ? (
                      // On paper a definition runs on from its term, on one line, to save room.
                      <div key={j} className={`flex flex-col gap-0.5 ${dense ? "sheet:block" : ""}`}>
                        <span
                          className={`self-start rounded-lg px-2 py-0.5 text-[0.8rem] font-bold ${tone.pill} print:text-black! ${
                            dense ? "sheet:text-[1em] sheet:px-[0.25em] sheet:py-0 sheet:mr-[0.3em] sheet:rounded" : ""
                          }`}
                        >
                          <Inline text={line.term} tone={tone} />
                        </span>
                        <span className={`pl-1 min-w-0 ${dense ? "sheet:pl-0" : ""}`}>
                          <Inline text={line.meaning} tone={tone} />
                        </span>
                      </div>
                    ) : line.kind === "step" ? (
                      <div key={j} className={`flex gap-2.5 ${dense ? "sheet:gap-[0.35em]" : ""}`}>
                        <span
                          className={`w-5 h-5 mt-0.5 rounded-full text-[0.7rem] font-extrabold flex items-center justify-center flex-shrink-0 ${tone.icon} print:text-black! ${
                            dense ? "sheet:w-[1.2em] sheet:h-[1.2em] sheet:mt-0 sheet:text-[0.8em]" : ""
                          }`}
                        >
                          {line.n}
                        </span>
                        <span className="min-w-0 flex-1">
                          <Inline text={line.text} tone={tone} />
                        </span>
                      </div>
                    ) : line.kind === "code" ? (
                      <div key={j} className="rounded-xl bg-surface-2 border border-stroke overflow-hidden">
                        {/* The language sits in its own strip, so it never covers the code. */}
                        {line.lang && (
                          <div className={`flex justify-end border-b border-stroke px-2 py-1 ${dense ? "sheet:hidden" : ""}`}>
                            <span className={`rounded px-1.5 text-[0.65rem] font-bold uppercase ${tone.pill} print:text-black!`}>{line.lang}</span>
                          </div>
                        )}
                        {/* Long lines wrap rather than scroll, so trailing comments (the results) stay visible. */}
                        <pre
                          className={`px-3 py-2.5 font-mono text-[0.8rem] leading-relaxed text-foreground whitespace-pre-wrap break-words ${
                            dense ? "sheet:px-[0.3em] sheet:py-[0.15em] sheet:text-[0.92em] sheet:leading-[1.15]" : ""
                          }`}
                        >
                          <code>{line.code}</code>
                        </pre>
                      </div>
                    ) : line.kind === "bullet" ? (
                      <div key={j} className={`flex gap-2.5 ${dense ? "sheet:gap-[0.35em]" : ""}`}>
                        <span
                          className={`w-1.5 h-1.5 mt-[0.45rem] rounded-full flex-shrink-0 bg-gradient-to-br ${tone.bar} ${
                            dense ? "sheet:w-[0.35em] sheet:h-[0.35em] sheet:mt-[0.45em]" : ""
                          }`}
                        />
                        <span className="min-w-0 flex-1">
                          <Inline text={line.text} tone={tone} />
                        </span>
                      </div>
                    ) : (
                      <p key={j} className="text-muted">
                        <Inline text={line.text} tone={tone} />
                      </p>
                    )
                  )}
                </div>
              </div>
            </motion.section>
          );
        })}
      </div>
    </StudyShell>
  );
}
