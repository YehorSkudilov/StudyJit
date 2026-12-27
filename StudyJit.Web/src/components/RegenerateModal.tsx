"use client";

import { useEffect, useState } from "react";
import { Check, Loader2, PenLine, RefreshCw } from "lucide-react";
import Modal from "@/components/ui/Modal";
import { cheatSheetSizes, quizParts, regenerateMany, setCheatSheetFormat, type CheatSheetSize, type QuizPart } from "@/lib/courses";

export interface CheatSheetFormat {
  size: CheatSheetSize;
  handwritten: boolean;
}

/**
 * How much room the cheat sheet has: a size, and whether it's copied out by hand. With keepOption, "keep" leaves each
 * quiz's own setting alone (for several at once).
 */
export function CheatSheetFormatPicker({
  value,
  onChange,
  keepOption,
}: {
  value: CheatSheetFormat | null;
  onChange: (value: CheatSheetFormat | null) => void;
  keepOption?: boolean;
}) {
  const choices: { size: CheatSheetSize | null; label: string; detail: string }[] = [
    ...(keepOption ? [{ size: null, label: "Keep as is", detail: "Each keeps its own size" }] : []),
    ...cheatSheetSizes,
  ];
  return (
    <div className="flex flex-col gap-3">
      <div className="grid grid-cols-2 gap-2">
        {choices.map((c) => {
          const on = (value?.size ?? null) === c.size;
          return (
            <button
              key={c.size ?? "keep"}
              aria-pressed={on}
              onClick={() => onChange(c.size ? { size: c.size, handwritten: value?.handwritten ?? false } : null)}
              className={`rounded-xl border px-3 py-2.5 text-left transition ${on ? "border-brand bg-brand-soft" : "border-stroke hover:bg-surface-2"}`}
            >
              <span className="block font-semibold text-sm">{c.label}</span>
              <span className="block text-xs text-muted">{c.detail}</span>
            </button>
          );
        })}
      </div>
      {value && value.size !== "full" && (
        <button
          role="switch"
          aria-checked={value.handwritten}
          onClick={() => onChange({ ...value, handwritten: !value.handwritten })}
          className={`flex items-center gap-3 rounded-xl border px-3 py-2.5 text-left transition ${
            value.handwritten ? "border-brand bg-brand-soft" : "border-stroke hover:bg-surface-2"
          }`}
        >
          <PenLine className="w-4 h-4 text-brand flex-shrink-0" />
          <span className="flex-1">
            <span className="block font-semibold text-sm">Written by hand</span>
            <span className="block text-xs text-muted">Much shorter, with no long code blocks, so it&apos;s quick to copy out</span>
          </span>
          <span className={`w-9 h-5 rounded-full p-0.5 transition ${value.handwritten ? "bg-brand" : "bg-surface-2 border border-stroke"}`}>
            <span className={`block w-4 h-4 rounded-full bg-white shadow transition ${value.handwritten ? "translate-x-4" : ""}`} />
          </span>
        </button>
      )}
    </div>
  );
}

/**
 * Regenerates study sets or exams: everything, or only the parts picked (e.g. just the cheat sheet, after changing its
 * size), leaving the rest as it is. format is the quiz's cheat sheet setting when there's one quiz; leave it out for
 * several.
 */
export default function RegenerateModal({
  isOpen,
  onClose,
  quizIds,
  format,
  initialParts,
  isExam,
  onDone,
}: {
  isOpen: boolean;
  onClose: () => void;
  quizIds: number[];
  format?: CheatSheetFormat;
  initialParts?: QuizPart[];
  isExam?: boolean;
  onDone: (parts: QuizPart[]) => void;
}) {
  const all = quizParts.map((p) => p.part);
  const [parts, setParts] = useState<Set<QuizPart>>(new Set(all));
  const [sheet, setSheet] = useState<CheatSheetFormat | null>(null);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState("");

  useEffect(() => {
    if (!isOpen) return;
    setParts(new Set(initialParts ?? all));
    setSheet(format ?? null);
    setError("");
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [isOpen]);

  const toggle = (part: QuizPart) =>
    setParts((p) => {
      const next = new Set(p);
      if (next.has(part)) next.delete(part);
      else next.add(part);
      return next;
    });

  const everything = parts.size === all.length;
  const several = quizIds.length > 1;
  const formatChanged = sheet != null && (sheet.size !== format?.size || sheet.handwritten !== format?.handwritten);

  const go = async () => {
    setBusy(true);
    setError("");
    try {
      if (formatChanged && sheet) await Promise.all(quizIds.map((id) => setCheatSheetFormat(id, sheet)));
      const picked = all.filter((p) => parts.has(p));
      await regenerateMany(quizIds, picked);
      onDone(picked);
    } catch (e) {
      setError((e as Error).message);
    } finally {
      setBusy(false);
    }
  };

  const presets: { label: string; parts: QuizPart[] }[] = [
    { label: "Everything", parts: all },
    { label: "Only the cheat sheet", parts: ["cheat_sheet"] },
    { label: "Only the questions", parts: ["questions", "true_false", "short_answers", "written_answers"] },
  ];
  const what = several ? `${quizIds.length} ${isExam ? "exams" : "study sets"}` : isExam ? "this exam" : "this study set";

  return (
    <Modal isOpen={isOpen} onClose={onClose} locked={busy} title={`Regenerate ${what}`} icon={<RefreshCw className="w-5 h-5" />} width="max-w-xl">
      <div className="flex flex-col gap-5">
        <div>
          <span className="label">What to rewrite</span>
          <div className="flex flex-wrap gap-2 mb-3">
            {presets.map((p) => {
              const on = p.parts.length === parts.size && p.parts.every((x) => parts.has(x));
              return (
                <button
                  key={p.label}
                  aria-pressed={on}
                  onClick={() => setParts(new Set(p.parts))}
                  className={`chip transition ${on ? "bg-btn text-white" : "bg-surface-2 text-muted hover:text-foreground"}`}
                >
                  {p.label}
                </button>
              );
            })}
          </div>
          <ul className="grid sm:grid-cols-2 gap-1.5">
            {quizParts.map((p) => {
              const on = parts.has(p.part);
              return (
                <li key={p.part}>
                  <button
                    role="checkbox"
                    aria-checked={on}
                    onClick={() => toggle(p.part)}
                    className={`w-full flex items-center gap-3 rounded-xl border px-3 py-2 text-left transition ${on ? "border-brand bg-brand-soft" : "border-stroke hover:bg-surface-2"}`}
                  >
                    <span className={`w-5 h-5 rounded-md border-2 flex items-center justify-center flex-shrink-0 ${on ? "bg-brand border-brand text-white" : "border-stroke"}`}>
                      {on && <Check className="w-3.5 h-3.5" />}
                    </span>
                    <span className="min-w-0">
                      <span className="block font-medium text-sm truncate">{p.label}</span>
                      <span className="block text-xs text-muted truncate">{p.feeds}</span>
                    </span>
                  </button>
                </li>
              );
            })}
          </ul>
          <p className="mt-2 text-xs text-muted">
            {everything
              ? "Rewrites everything from the files."
              : "Only these are rewritten; everything else stays as it is. Fewer parts finish much sooner."}
            {!isExam && (everything || parts.has("cheat_sheet") || parts.has("summary")) && " Exams that cover it follow afterwards."}
          </p>
        </div>

        {parts.has("cheat_sheet") && (
          <div>
            <span className="label">Cheat sheet size</span>
            <CheatSheetFormatPicker value={sheet} onChange={setSheet} keepOption={several || !format} />
          </div>
        )}

        {error && <p role="alert" className="text-sm text-red-500">{error}</p>}
        <button onClick={go} className="btn-primary py-3" disabled={busy || parts.size === 0}>
          {busy ? <Loader2 className="w-5 h-5 animate-spin" /> : <RefreshCw className="w-5 h-5" />}
          {everything ? "Regenerate everything" : `Rewrite ${parts.size} part${parts.size === 1 ? "" : "s"}`}
        </button>
      </div>
    </Modal>
  );
}
