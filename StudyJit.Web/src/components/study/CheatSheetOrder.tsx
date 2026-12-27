"use client";

import { ArrowDown, ArrowDownWideNarrow, ArrowUp, ArrowUpNarrowWide, ChevronsUp, GripVertical, ListOrdered } from "lucide-react";
import Modal from "@/components/ui/Modal";
import type { CheatSheetOrder } from "@/lib/courses";

/** One "## " section of the sheet's Markdown, kept as written; the text before the first heading has no title. */
export interface SheetChunk {
  title: string | null;
  text: string;
}

/** Splits the sheet's Markdown at its headings (not inside ``` code blocks). */
export function chunksOf(markdown: string): SheetChunk[] {
  const chunks: SheetChunk[] = [];
  let current: SheetChunk = { title: null, text: "" };
  let fenced = false;
  for (const line of markdown.replace(/\r/g, "").split("\n")) {
    if (/^\s*(?:[-*]\s+)?```/.test(line)) fenced = !fenced;
    const heading = !fenced && /^#{1,3}\s+(.*)$/.exec(line.trim());
    if (heading) {
      if (current.title !== null || current.text.trim()) chunks.push(current);
      current = { title: heading[1].replace(/\*\*/g, "").trim(), text: "" };
    }
    current.text += line + "\n";
  }
  if (current.title !== null || current.text.trim()) chunks.push(current);
  return chunks;
}

/** A section that wraps the sheet up (e.g. "Common mistakes") stays last when it's reversed. */
const staysLast = (title: string | null) => !!title && /mistake|pitfall|gotcha/i.test(title);

/** The sections in the chosen order; the untitled opening always stays first. */
export function orderChunks(chunks: SheetChunk[], order: CheatSheetOrder, custom: string[]): SheetChunk[] {
  const intro = chunks.filter((c) => c.title === null);
  const titled = chunks.filter((c) => c.title !== null);
  if (order === "reverse") {
    return [...intro, ...titled.filter((c) => !staysLast(c.title)).reverse(), ...titled.filter((c) => staysLast(c.title))];
  }
  if (order === "custom") {
    const rest = [...titled];
    const picked: SheetChunk[] = [];
    for (const title of custom) {
      const i = rest.findIndex((c) => c.title === title);
      if (i >= 0) picked.push(...rest.splice(i, 1));
    }
    // Sections the list doesn't name (e.g. new after a rewrite) follow in their written order.
    return [...intro, ...picked, ...rest];
  }
  return chunks;
}

const choices: { order: CheatSheetOrder; label: string; detail: string; icon: typeof ListOrdered }[] = [
  { order: "forward", label: "First to last", detail: "As the material teaches it, e.g. lecture 1 → 9", icon: ArrowDownWideNarrow },
  { order: "reverse", label: "Last to first", detail: "Newest first, e.g. lecture 9 → 1", icon: ArrowUpNarrowWide },
  { order: "custom", label: "My own order", detail: "Move sections wherever you like", icon: ListOrdered },
];

/**
 * Picks the order of the sheet's sections. titles are the sections as they show now; with a custom order each can be
 * moved up, down or to the top. Changes apply straight away.
 */
export default function CheatSheetOrderModal({
  isOpen,
  onClose,
  order,
  titles,
  onChange,
}: {
  isOpen: boolean;
  onClose: () => void;
  order: CheatSheetOrder;
  titles: string[];
  onChange: (order: CheatSheetOrder, sections: string[]) => void;
}) {
  const move = (from: number, to: number) => {
    if (to < 0 || to >= titles.length) return;
    const next = [...titles];
    next.splice(to, 0, ...next.splice(from, 1));
    onChange("custom", next);
  };

  return (
    <Modal isOpen={isOpen} onClose={onClose} title="Section order" icon={<ListOrdered className="w-5 h-5" />} width="max-w-lg">
      <div className="flex flex-col gap-2">
        {choices.map((c) => {
          const on = c.order === order;
          return (
            <button
              key={c.order}
              aria-pressed={on}
              // A custom order starts from the order showing now.
              onClick={() => onChange(c.order, c.order === "custom" ? titles : [])}
              className={`flex items-center gap-3 rounded-xl border px-3 py-2.5 text-left transition ${on ? "border-brand bg-brand-soft" : "border-stroke hover:bg-surface-2"}`}
            >
              <c.icon className="w-4 h-4 text-brand flex-shrink-0" />
              <span>
                <span className="block font-semibold text-sm">{c.label}</span>
                <span className="block text-xs text-muted">{c.detail}</span>
              </span>
            </button>
          );
        })}
      </div>
      <div>
        <p className="label">{order === "custom" ? "Move sections" : "Sections, in this order"}</p>
        <ol className="flex flex-col gap-1.5 max-h-80 overflow-y-auto pr-1">
          {titles.map((title, i) => (
            <li key={`${title}-${i}`} className="flex items-center gap-2 rounded-xl bg-surface-2 px-3 py-2 text-sm">
              {order === "custom" ? <GripVertical className="w-4 h-4 text-muted flex-shrink-0" /> : <span className="w-4 text-xs text-muted tabular-nums">{i + 1}</span>}
              <span className="flex-1 truncate font-medium">{title}</span>
              {order === "custom" && (
                <>
                  <button onClick={() => move(i, 0)} disabled={i === 0} className="icon-btn w-7 h-7 disabled:opacity-30" title="Move to the top" aria-label={`Move to the top: ${title}`}>
                    <ChevronsUp className="w-4 h-4" />
                  </button>
                  <button onClick={() => move(i, i - 1)} disabled={i === 0} className="icon-btn w-7 h-7 disabled:opacity-30" title="Move up" aria-label={`Move up: ${title}`}>
                    <ArrowUp className="w-4 h-4" />
                  </button>
                  <button onClick={() => move(i, i + 1)} disabled={i === titles.length - 1} className="icon-btn w-7 h-7 disabled:opacity-30" title="Move down" aria-label={`Move down: ${title}`}>
                    <ArrowDown className="w-4 h-4" />
                  </button>
                </>
              )}
            </li>
          ))}
        </ol>
        {order === "reverse" && titles.some(staysLast) && <p className="mt-2 text-xs text-muted">“Common mistakes” stays at the end.</p>}
      </div>
      <button onClick={onClose} className="btn-primary py-2.5">
        Done
      </button>
    </Modal>
  );
}
