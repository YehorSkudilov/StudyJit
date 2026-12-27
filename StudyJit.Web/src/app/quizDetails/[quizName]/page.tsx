"use client";
import { apiFetch } from "@/lib/api";
import { useState, useEffect, useCallback, useRef } from "react";
import Link from "next/link";
import { useRouter, useSearchParams } from "next/navigation";
import { motion } from "framer-motion";
import { AlertTriangle, Check, ChevronLeft, ClipboardCheck, FileText, Folder, Loader2, Lock, Presentation, RefreshCw, Trash2, Wand2 } from "lucide-react";
import AlertPopup from "@/components/AlertPopup";
import LoadError, { loadMessage } from "@/components/ui/LoadError";
import ScoreRing from "@/components/ui/ScoreRing";
import GenerationProgress, { type GenerationProgressInfo } from "@/components/GenerationProgress";
import RegenerateModal from "@/components/RegenerateModal";
import { usePageTitle, usePoll } from "@/lib/hooks";
import { keep, lastShown } from "@/lib/kept";
import { studyQuiz, type StudyQuiz } from "@/lib/study";
import { modes, studyHref } from "@/lib/modes";
import {
  courseFiles,
  courseHref,
  courseQuizzes,
  courseTitle,
  deleteQuizzes,
  getCourse,
  listFolders,
  quizParts,
  quizStatus,
  regenerate,
  type Course,
  type CourseFile,
  type CourseFolder,
  type QuizSummary,
} from "@/lib/courses";

type GenerationStatus = "never_generated" | "queued" | "pending" | "success" | "failed" | null;

interface Detail {
  name: string;
  description: string;
  status: GenerationStatus;
  lastScore: number | null;
  queueNumber: number | null;
  courseId: number | null;
  folderId: number | null;
  kind: "set" | "exam";
  sourceIds: number[];
  progress: GenerationProgressInfo | null;
  /** While queued or generating, the parts being rewritten; empty for everything. */
  queuedParts: string[];
}

/** What the set is made from. */
interface Origin {
  course: Course | null;
  folder: CourseFolder | null;
  files: CourseFile[];
  sources: QuizSummary[];
}

interface SetData {
  detail: Detail;
  quiz: StudyQuiz;
  /** null while it's being loaded. */
  origin: Origin | null;
}

const isGenerating = (status: string | null | undefined) => status === "queued" || status === "pending";

/**
 * A study set (made from one of the course's folders) or an exam (made from chosen study sets): its study modes, what
 * it's made from, and regenerating it.
 */
export default function QuizDetailsPage() {
  const router = useRouter();
  // The address says which (?id=); one from before it did goes by the last set opened.
  const asked = Number(useSearchParams().get("id"));
  const [quizId] = useState<number | null>(() => asked || Number(sessionStorage.getItem("selectedQuizId")) || null);
  const [data, setData] = useState<SetData | null>(() => lastShown<SetData>(`set:${quizId}`) ?? null);
  const [error, setError] = useState("");
  const [busy, setBusy] = useState(false);
  const [alert, setAlert] = useState<string | null>(null);
  const [confirmDelete, setConfirmDelete] = useState(false);
  const [choosing, setChoosing] = useState(false);

  const detail = data?.detail;
  const quiz = data?.quiz;
  const origin = data?.origin;
  const { course, folder } = origin ?? {};
  const files = origin?.files ?? [];
  const sources = origin?.sources ?? [];
  const generating = isGenerating(detail?.status);
  usePageTitle(detail?.name);

  // Only the newest load's answer is shown.
  const loads = useRef(0);
  const version = useRef<string | undefined>(undefined);
  const refresh = useCallback(async () => {
    if (!quizId) return;
    const mine = ++loads.current;
    const res = await apiFetch(`/api/items/quizzes/get/${quizId}`);
    if (!res.ok) throw new Error(res.status === 404 ? "This study set doesn't exist any more." : "Couldn't load this study set.");
    const found = await res.json();
    if (mine !== loads.current) return;
    const d: Detail = {
      name: found.name,
      description: found.description ?? "",
      status: found.generation_status ?? null,
      lastScore: found.last_score ?? null,
      queueNumber: found.queue_number ?? null,
      progress: found.progress ?? null,
      courseId: found.course_id ?? null,
      folderId: found.folder_id ?? null,
      kind: found.kind ?? "set",
      sourceIds: found.source_ids ?? [],
      queuedParts: found.queued_parts ?? [],
    };
    const quiz = studyQuiz(found);
    version.current = undefined;
    setError("");
    setData((before) => ({ detail: d, quiz, origin: before?.origin ?? null }));

    let origin: Origin = { course: null, folder: null, files: [], sources: [] };
    if (d.courseId) {
      sessionStorage.setItem("currentCourseId", String(d.courseId));
      sessionStorage.setItem("currentCourseSection", d.kind === "exam" ? "exams" : "");
      window.dispatchEvent(new Event("studyjit-course"));
      const exam = d.kind === "exam";
      const [course, allFiles, folders, quizzes] = await Promise.all([
        getCourse(d.courseId),
        exam ? [] : courseFiles(d.courseId),
        exam ? [] : listFolders(d.courseId),
        exam ? courseQuizzes(d.courseId) : [],
      ]);
      if (mine !== loads.current) return;
      origin = {
        course,
        folder: folders.find((f) => f.id === d.folderId) ?? null,
        files: allFiles.filter((f) => d.folderId != null && f.folder_id === d.folderId),
        sources: quizzes.filter((q) => d.sourceIds.includes(q.id)),
      };
    }
    const next = { detail: d, quiz, origin };
    setData(next);
    keep(`set:${quizId}`, next);
  }, [quizId]);

  const load = useCallback(() => {
    setError("");
    refresh().catch((e) => setError(loadMessage(e)));
  }, [refresh]);

  useEffect(() => {
    if (quizId) load();
    else router.replace("/courses");
  }, [quizId, router, load]);

  // While it's generating, check back on its status, and load it again when something new is written or it's done.
  usePoll(!!quizId && generating, 3, async () => {
    const mine = loads.current;
    const now = await quizStatus(quizId!);
    if (mine !== loads.current) return;
    const written = version.current !== undefined && now?.version !== version.current;
    if (!now || !isGenerating(now.generation_status) || written) return refresh();
    version.current = now.version;
    setData(
      (before) =>
        before && {
          ...before,
          detail: {
            ...before.detail,
            status: now.generation_status as GenerationStatus,
            progress: now.progress ?? null,
            queueNumber: now.queue_number ?? (now.generation_status === "queued" ? before.detail.queueNumber : null),
          },
        }
    );
  });

  const regenerateNow = async () => {
    if (!quizId) return;
    setBusy(true);
    try {
      await regenerate(quizId);
      await refresh();
    } catch (e) {
      setAlert((e as Error).message);
    } finally {
      setBusy(false);
    }
  };

  const back = course ? courseHref(course.id, detail?.kind === "exam" ? "exams" : "") : "/courses";
  const sourceCount = sources.length || detail?.sourceIds.length || 0;

  const hasQuestions = !!quiz?.questions.length;

  if (!detail || !quiz)
    return (
      <div className="page mx-auto max-w-6xl px-4 sm:px-6 py-8">
        {error ? (
          <div className="mx-auto max-w-xl py-8 flex flex-col gap-4">
            <LoadError message={error} onRetry={load} />
            <button className="btn-ghost" onClick={() => router.push("/courses")}>
              Back to courses
            </button>
          </div>
        ) : (
          <div aria-busy="true">
            <div className="skeleton h-8 w-40 rounded-lg mb-4" />
            <div className="skeleton h-44 rounded-2xl" />
            <div className="skeleton mt-10 h-7 w-24 rounded-lg" />
            <div className="mt-4 grid sm:grid-cols-2 lg:grid-cols-3 xl:grid-cols-5 gap-4">
              {Array.from({ length: 10 }, (_, i) => (
                <div key={i} className="skeleton h-44 rounded-2xl" />
              ))}
            </div>
          </div>
        )}
      </div>
    );

  return (
    <div className="page">
      {alert && <AlertPopup message={alert} onClose={() => setAlert(null)} />}

      <div className="mx-auto max-w-6xl px-4 sm:px-6 py-8">
        <button onClick={() => router.push(back)} className="btn-ghost -ml-3 mb-4 px-3 py-1.5 text-sm">
          <ChevronLeft className="w-4 h-4" /> {course ? `${courseTitle(course)} · ${detail.kind === "exam" ? "Exams" : "Study sets"}` : "Courses"}
        </button>

        {/* Hero */}
        <motion.section initial={{ opacity: 0, y: 16 }} animate={{ opacity: 1, y: 0 }} className="relative overflow-hidden card p-6 sm:p-8">
          <div className="pointer-events-none absolute -top-24 -right-24 h-64 w-64 rounded-full bg-gradient-to-br from-brand/20 to-brand-2/20 blur-3xl" />
          <div className="relative flex flex-col sm:flex-row sm:items-center gap-6">
            <div className="flex-1 min-w-0">
              <div className="flex flex-wrap items-center gap-2 mb-2">
                <span className="chip bg-brand-soft text-brand">
                  {detail.kind === "exam" ? <ClipboardCheck className="w-3 h-3" /> : <Folder className="w-3 h-3" />}
                  {detail.kind === "exam" ? "Exam" : "Study set"}
                </span>
                <StatusChip status={detail.status} queueNumber={detail.queueNumber} count={quiz.questions.length} />
                {quiz.terms.length > 0 && <span className="chip bg-surface-2 text-muted">{quiz.terms.length} key terms</span>}
              </div>
              <h1 className="text-3xl sm:text-4xl font-extrabold tracking-tight break-words line-clamp-3">{detail.name}</h1>
              <p className="mt-2 text-muted">
                {detail.kind === "exam"
                  ? `Combines ${sourceCount} study set${sourceCount === 1 ? "" : "s"}, rebuilt whenever they change.`
                  : folder
                  ? `Made from the ${folder.file_count} file${folder.file_count === 1 ? "" : "s"} in “${folder.name}”, updated whenever they change.`
                  : detail.description || ""}
              </p>
            </div>
            {detail.lastScore != null && (
              <div className="flex flex-col items-center">
                <ScoreRing percent={Number(detail.lastScore)} size={110} stroke={10} />
                <span className="mt-1 text-xs font-semibold text-muted">Last score</span>
              </div>
            )}
          </div>
          {generating && (
            <div className="relative mt-6">
              <p className="text-sm font-semibold mb-3">
                {!hasQuestions
                  ? "The AI is building this set…"
                  : detail.queuedParts.length > 0
                  ? `Rewriting ${quizParts
                      .filter((p) => detail.queuedParts.includes(p.part))
                      .map((p) => p.label.toLowerCase())
                      .join(", ")}…`
                  : "Updating with the latest files…"}
              </p>
              <GenerationProgress progress={detail.progress} status={detail.status} queueNumber={detail.queueNumber} />
            </div>
          )}
        </motion.section>

        {/* Modes */}
        <h2 className="mt-10 mb-4 text-xl font-bold">Study</h2>
        {!hasQuestions && !generating && detail.status === "failed" && (
          <div className="card p-5 mb-4 flex items-center gap-3 border-red-500/40">
            <AlertTriangle className="w-5 h-5 text-red-500" />
            <p className="flex-1 text-sm">Generating failed. Check the files are readable documents and try again.</p>
            <button onClick={regenerateNow} className="btn-primary" disabled={busy}>
              Try again
            </button>
          </div>
        )}
        <div className="grid sm:grid-cols-2 lg:grid-cols-3 xl:grid-cols-5 gap-4">
          {modes.map((m, i) => {
            const blocked = m.fromFiles || hasQuestions ? m.unavailable(quiz) : generating ? "Generating…" : "Not generated yet";
            return (
              <motion.button
                key={m.mode}
                initial={{ opacity: 0, y: 16 }}
                animate={{ opacity: 1, y: 0 }}
                transition={{ delay: i * 0.035 }}
                disabled={!!blocked}
                onClick={() => quizId && router.push(studyHref(quizId, m.mode))}
                className={`group card text-left p-5 flex flex-col gap-3 transition ${blocked ? "opacity-55 cursor-not-allowed" : "card-hover"}`}
              >
                <span
                  className={`w-12 h-12 rounded-2xl bg-gradient-to-br ${m.gradient} text-white flex items-center justify-center shadow-md transition ${
                    blocked ? "grayscale" : "group-hover:scale-110 group-hover:-rotate-3"
                  }`}
                >
                  <m.icon className="w-6 h-6" />
                </span>
                <div>
                  <p className="font-bold">{m.title}</p>
                  <p className="text-sm text-muted mt-0.5">{m.blurb}</p>
                </div>
                {blocked && (
                  <span className="mt-auto chip bg-surface-2 text-muted">
                    <Lock className="w-3 h-3" /> {blocked}
                  </span>
                )}
              </motion.button>
            );
          })}
        </div>

        {/* Source and settings */}
        <div className="mt-10 grid grid-cols-[minmax(0,1fr)] lg:grid-cols-[minmax(0,1fr)_20rem] gap-6 items-start">
          <div className="card p-6">
            <div className="flex items-center justify-between mb-4">
              <h2 className="font-bold text-lg">{detail.kind === "exam" ? "Study sets it covers" : "Files"}</h2>
              {course && (
                <Link href={courseHref(course.id, detail.kind === "exam" ? "" : "files")} className="text-sm font-semibold text-brand hover:underline">
                  {detail.kind === "exam" ? "All study sets" : "Manage files"}
                </Link>
              )}
            </div>
            {!origin ? (
              <div className="flex flex-col gap-2" aria-busy="true">
                {[0, 1, 2].map((i) => (
                  <div key={i} className="skeleton h-12 rounded-xl" />
                ))}
              </div>
            ) : detail.kind === "exam" ? (
              <ul className="flex flex-col gap-2">
                {sources.map((s) => (
                  <li key={s.id} className="flex items-center gap-3 rounded-xl bg-surface-2 px-4 py-3">
                    <Folder className="w-4 h-4 text-brand flex-shrink-0" />
                    <span className="flex-1 font-medium truncate">{s.name}</span>
                    <span className="text-xs text-muted flex-shrink-0">{s.question_count} questions</span>
                  </li>
                ))}
                {sources.length === 0 && <li className="text-sm text-muted">The study sets it was made from are gone; it keeps the questions it has.</li>}
              </ul>
            ) : files.length > 0 ? (
              <ul className="flex flex-col gap-2">
                {files.map((f) => {
                  const deck = quiz.slides.find((d) => d.id === f.id);
                  return (
                    <li key={f.id} className="flex items-center gap-3 rounded-xl bg-surface-2 px-4 py-3">
                      {deck ? <Presentation className="w-4 h-4 text-orange-500 flex-shrink-0" /> : <FileText className="w-4 h-4 text-brand flex-shrink-0" />}
                      <span className="flex-1 font-medium truncate">{f.name}</span>
                      {deck && quizId && (
                        <Link href={`${studyHref(quizId, "slides")}?deck=${deck.id}`} className="chip flex-shrink-0 bg-orange-500/15 text-orange-600 dark:text-orange-400 hover:bg-orange-500/25">
                          <Presentation className="w-3 h-3" /> {deck.format === "pdf" ? "View slides" : "Slides"}
                        </Link>
                      )}
                    </li>
                  );
                })}
              </ul>
            ) : (
              <p className="text-sm text-muted">{folder ? "This folder is empty." : "This set was made before folders; it keeps the files it was made from."}</p>
            )}
          </div>

          <div className="card p-6 lg:sticky lg:top-24">
            <h2 className="font-bold text-lg">Kept up to date</h2>
            <p className="text-sm text-muted mt-1">
              {detail.kind === "exam"
                ? "It's rebuilt whenever a study set it covers changes. The AI decides how many questions it needs to cover them fully."
                : "It's rebuilt whenever the folder's files change. The AI writes as many questions as the material needs, and each session draws a different mix."}
            </p>
            <button onClick={() => setChoosing(true)} disabled={generating || busy} className="btn-secondary w-full mt-5">
              {busy ? <Loader2 className="w-4 h-4 animate-spin" /> : <RefreshCw className="w-4 h-4" />} Regenerate…
            </button>
            <p className="text-xs text-muted mt-2">Rewrite everything, or just some parts like the cheat sheet, and set how big the cheat sheet may be.</p>
            {detail.kind === "exam" && (
              <button onClick={() => setConfirmDelete(true)} disabled={busy} className="btn-ghost w-full mt-2 text-red-500 hover:text-red-500 hover:bg-red-500/10">
                <Trash2 className="w-4 h-4" /> Delete exam
              </button>
            )}
          </div>
        </div>
      </div>

      {quizId && (
        <RegenerateModal
          isOpen={choosing}
          onClose={() => setChoosing(false)}
          quizIds={[quizId]}
          isExam={detail.kind === "exam"}
          format={{ size: quiz.cheatSheetSize, handwritten: quiz.cheatSheetHandwritten }}
          onDone={() => {
            setChoosing(false);
            refresh().catch(() => {});
          }}
        />
      )}

      {confirmDelete && (
        <AlertPopup
          message={`Delete the exam “${detail.name}”?`}
          onClose={() => setConfirmDelete(false)}
          actions={[
            { label: "Cancel", color: "gray", onClick: () => setConfirmDelete(false) },
            {
              label: "Delete",
              color: "red",
              onClick: async () => {
                setConfirmDelete(false);
                if (!quizId) return;
                setBusy(true);
                try {
                  await deleteQuizzes([quizId]);
                  router.push(back);
                } catch (e) {
                  setAlert((e as Error).message);
                  setBusy(false);
                }
              },
            },
          ]}
        />
      )}
    </div>
  );
}

function StatusChip({ status, queueNumber, count }: { status: GenerationStatus; queueNumber: number | null; count: number }) {
  if (status === "queued" || status === "pending")
    return (
      <span className="chip bg-amber-500/15 text-amber-600 dark:text-amber-400">
        <Loader2 className="w-3 h-3 animate-spin" />
        {status === "queued" ? `Queued${queueNumber ? ` #${queueNumber}` : ""}` : "Generating"}
      </span>
    );
  if (status === "failed")
    return (
      <span className="chip bg-red-500/15 text-red-600 dark:text-red-400">
        <AlertTriangle className="w-3 h-3" /> Generation failed
      </span>
    );
  if (count > 0)
    return (
      <span className="chip bg-emerald-500/15 text-emerald-600 dark:text-emerald-400">
        <Check className="w-3 h-3" /> {count} questions
      </span>
    );
  return (
    <span className="chip bg-surface-2 text-muted">
      <Wand2 className="w-3 h-3" /> Not generated yet
    </span>
  );
}
