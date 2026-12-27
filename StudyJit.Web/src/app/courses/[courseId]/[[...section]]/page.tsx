"use client";

import { useCallback, useEffect, useMemo, useRef, useState } from "react";
import Link from "next/link";
import { useParams, useRouter } from "next/navigation";
import { AnimatePresence, motion } from "framer-motion";
import {
  BookOpen,
  Check,
  CheckCheck,
  Download,
  ListChecks,
  RefreshCw,
  ClipboardCheck,
  Folder,
  FolderOpen,
  FolderPlus,
  Inbox,
  Loader2,
  Minus,
  MoreHorizontal,
  Pencil,
  Plus,
  Sparkles,
  Trash2,
  UploadCloud,
  Wand2,
  X,
} from "lucide-react";
import QuizCard from "@/components/QuizCard";
import FileUploadPopup from "@/components/FileUploadPopup";
import RegenerateModal from "@/components/RegenerateModal";
import AlertPopup from "@/components/AlertPopup";
import Modal from "@/components/ui/Modal";
import EmptyState from "@/components/ui/EmptyState";
import LoadError, { loadMessage } from "@/components/ui/LoadError";
import { usePageTitle, usePoll } from "@/lib/hooks";
import { keep, lastShown } from "@/lib/kept";
import {
  applyFolders,
  colorOf,
  courseColors,
  courseFiles,
  courseHref,
  courseQuizzes,
  createExam,
  createFolder,
  deleteCourse,
  deleteFiles,
  deleteFolder,
  downloadFiles,
  formatBytes,
  getCourse,
  listFolders,
  moveFiles,
  organizeFiles,
  quizHref,
  renameFolder,
  updateCourse,
  uploadFile,
  uploadYouTube,
  type Course,
  type CourseFile,
  type CourseFolder,
  type CourseSection,
  type FolderPlan,
  type QuizSummary,
} from "@/lib/courses";

/** Sorts "Week 2" before "Week 10". */
const byName = <T extends { name: string }>(a: T, b: T) => a.name.localeCompare(b.name, undefined, { numeric: true, sensitivity: "base" });

interface CourseData {
  course: Course;
  quizzes: QuizSummary[];
  files: CourseFile[];
  folders: CourseFolder[];
}

const isGenerating = (q: QuizSummary) => q.generation_status === "queued" || q.generation_status === "pending";

/** /courses/{id}/{section}: one course. The navbar shows its sections (Study sets, Exams, Files) as tabs. */
export default function CoursePage() {
  const params = useParams<{ courseId: string; section?: string[] }>();
  const id = Number(params.courseId);
  const section = (params.section?.[0] ?? "") as CourseSection;
  const router = useRouter();

  // Each section is a page of its own to the router: it opens with what the last one showed.
  const [data, setData] = useState<CourseData | null>(() => lastShown<CourseData>(`course:${id}`) ?? null);
  const [error, setError] = useState("");
  const [editOpen, setEditOpen] = useState(false);
  const course = data?.course;
  usePageTitle(course && `${course.code || course.name}${section ? ` · ${section === "exams" ? "Exams" : "Files"}` : ""}`);

  // Only the newest load's answer is shown.
  const loads = useRef(0);
  const show = useCallback(
    (next: CourseData) => {
      setData(next);
      setError("");
      keep(`course:${id}`, next);
    },
    [id]
  );

  const load = useCallback(async () => {
    const mine = ++loads.current;
    try {
      const [course, quizzes, files, folders] = await Promise.all([getCourse(id), courseQuizzes(id), courseFiles(id), listFolders(id)]);
      if (mine === loads.current) show({ course, quizzes, files, folders: [...folders].sort(byName) });
    } catch (e) {
      if (mine === loads.current) setError(loadMessage(e));
    }
  }, [id, show]);

  useEffect(() => {
    load();
  }, [load]);

  // Sets regenerate on their own when files change: keep their status fresh while any are working, and load the rest
  // again once one is done.
  const generating = (data?.quizzes ?? []).some(isGenerating);
  usePoll(generating, 4, async () => {
    if (!data) return;
    const mine = loads.current;
    const quizzes = await courseQuizzes(id);
    if (mine !== loads.current) return;
    const working = new Set(quizzes.filter(isGenerating).map((q) => q.id));
    if (data.quizzes.some((q) => isGenerating(q) && !working.has(q.id))) await load();
    else show({ ...data, quizzes });
  });

  const openQuiz = (q: QuizSummary) => {
    sessionStorage.setItem("selectedQuizId", String(q.id));
    sessionStorage.setItem("currentCourseId", String(id));
    sessionStorage.setItem("currentCourseSection", q.kind === "exam" ? "exams" : "");
  };

  const sets = useMemo(() => (data?.quizzes ?? []).filter((q) => q.kind !== "exam"), [data?.quizzes]);
  const exams = useMemo(() => (data?.quizzes ?? []).filter((q) => q.kind === "exam"), [data?.quizzes]);

  if (error && !course)
    return (
      <div className="page mx-auto max-w-xl px-4 py-16 flex flex-col gap-4">
        <LoadError message={error} onRetry={load} />
        <button className="btn-ghost" onClick={() => router.push("/courses")}>
          Back to courses
        </button>
      </div>
    );

  if (!data || !course)
    return (
      <div className="page mx-auto max-w-7xl px-4 sm:px-6 py-8" aria-busy="true">
        <div className="skeleton h-28 rounded-3xl" />
        <div className="skeleton mt-8 h-8 w-40 rounded-lg" />
        <div className="mt-8 grid gap-4 sm:grid-cols-2 lg:grid-cols-4">
          {[0, 1, 2, 3].map((i) => (
            <div key={i} className="skeleton h-44 rounded-2xl" />
          ))}
        </div>
      </div>
    );
  const { files, folders } = data;

  return (
    <div className="page">
      <div className="mx-auto max-w-7xl px-4 sm:px-6 py-8">
        {/* Banner */}
        <motion.section
          initial={{ opacity: 0, y: 16 }}
          animate={{ opacity: 1, y: 0 }}
          className={`print:hidden relative overflow-hidden rounded-3xl bg-gradient-to-br ${colorOf(course).gradient} px-6 py-6 text-white shadow-xl`}
        >
          <div className="animate-drift absolute -right-16 -top-16 h-64 w-64 rounded-full bg-white/15 blur-sm" />
          <div className="absolute right-24 -bottom-20 h-48 w-48 rounded-full bg-white/10" />
          <div className="relative flex items-center gap-4">
            <div className="flex-1 min-w-0">
              <div className="flex flex-wrap items-center gap-2 mb-1.5">
                {course.code && <span className="chip bg-white/20 backdrop-blur text-white">{course.code}</span>}
                {course.term && <span className="chip bg-white/20 backdrop-blur text-white">{course.term}</span>}
                {generating && (
                  <span className="chip bg-white/20 backdrop-blur text-white">
                    <Loader2 className="w-3 h-3 animate-spin" /> Updating study sets
                  </span>
                )}
              </div>
              <h1 className="text-2xl sm:text-3xl font-extrabold tracking-tight truncate">{course.name}</h1>
            </div>
            <button onClick={() => setEditOpen(true)} className="w-11 h-11 rounded-xl bg-white/20 backdrop-blur flex items-center justify-center hover:bg-white/30 transition" title="Edit course" aria-label="Edit course">
              <Pencil className="w-4 h-4" />
            </button>
          </div>
        </motion.section>

        <AnimatePresence mode="wait">
          <motion.div key={section} initial={{ opacity: 0, y: 10 }} animate={{ opacity: 1, y: 0 }} exit={{ opacity: 0, y: -10 }} transition={{ duration: 0.2 }} className="mt-8">
            {section === "" && <SetsSection course={course} sets={sets} folders={folders} files={files} onOpen={openQuiz} onRegenerated={load} />}
            {section === "exams" && <ExamsSection course={course} sets={sets} exams={exams} onOpen={openQuiz} onCreated={load} />}
            {section === "files" && <FilesSection course={course} files={files} folders={folders} sets={sets} reload={load} />}
          </motion.div>
        </AnimatePresence>
      </div>

      <EditCourseModal isOpen={editOpen} course={course} onClose={() => setEditOpen(false)} onSaved={(saved) => show({ ...data, course: saved })} onDeleted={() => router.push("/courses")} />
    </div>
  );
}

/* ------------------------------ Study sets ------------------------------ */

function SetsSection({
  course,
  sets,
  folders,
  files,
  onOpen,
  onRegenerated,
}: {
  course: Course;
  sets: QuizSummary[];
  folders: CourseFolder[];
  files: CourseFile[];
  onOpen: (q: QuizSummary) => void;
  onRegenerated: () => Promise<void>;
}) {
  const [selecting, setSelecting] = useState(false);
  const [picked, setPicked] = useState<Set<number>>(new Set());
  const folderName = (id: number | null) => folders.find((f) => f.id === id)?.name;
  const toggle = (id: number) =>
    setPicked((p) => {
      const next = new Set(p);
      if (next.has(id)) next.delete(id);
      else next.add(id);
      return next;
    });
  const stopSelecting = () => {
    setSelecting(false);
    setPicked(new Set());
  };
  const [choosing, setChoosing] = useState(false);
  // In folder order, so the weeks read in sequence; sets from before folders come last.
  const ordered = [...sets].sort((a, b) => {
    const fa = folders.findIndex((f) => f.id === a.folder_id);
    const fb = folders.findIndex((f) => f.id === b.folder_id);
    return (fa < 0 ? 1e6 : fa) - (fb < 0 ? 1e6 : fb) || byName(a, b);
  });
  const unsorted = files.filter((f) => f.folder_id == null || !folders.some((d) => d.id === f.folder_id)).length;

  return (
    <>
      <SectionHead
        title="Study sets"
        text="One for each folder of files, made and kept up to date automatically: quizzes, flashcards, games, a study guide and a cheat sheet."
      >
        {sets.length > 0 &&
          (selecting ? (
            <>
              <button
                onClick={() => setPicked(picked.size === sets.length ? new Set() : new Set(sets.map((s) => s.id)))}
                className="btn-secondary"
              >
                <CheckCheck className="w-4 h-4" /> {picked.size === sets.length ? "Select none" : "Select all"}
              </button>
              <button onClick={() => setChoosing(true)} className="btn-primary" disabled={picked.size === 0}>
                <RefreshCw className="w-4 h-4" />
                Regenerate{picked.size ? ` ${picked.size}` : ""}…
              </button>
              <button onClick={stopSelecting} className="btn-ghost">
                Cancel
              </button>
            </>
          ) : (
            <button onClick={() => setSelecting(true)} className="btn-secondary">
              <ListChecks className="w-4 h-4" /> Select
            </button>
          ))}
      </SectionHead>
      <AnimatePresence>
        {selecting && (
          <motion.p
            initial={{ opacity: 0, height: 0 }}
            animate={{ opacity: 1, height: "auto" }}
            exit={{ opacity: 0, height: 0 }}
            className="mb-4 text-sm text-muted"
          >
            Tap study sets to pick them, then regenerate everything or just some parts (like the cheat sheet). Exams that cover them follow
            afterwards.
          </motion.p>
        )}
      </AnimatePresence>
      {unsorted > 0 && (
        <Link
          href={courseHref(course.id, "files")}
          className="mb-6 flex items-center gap-3 rounded-2xl border border-brand/30 bg-brand-soft px-5 py-4 text-sm hover:brightness-95 transition"
        >
          <Inbox className="w-5 h-5 text-brand flex-shrink-0" />
          <span className="flex-1">
            <b>{unsorted} file{unsorted === 1 ? " isn't" : "s aren't"} in a folder yet,</b> so {unsorted === 1 ? "it isn't" : "they aren't"} in any study set.
          </span>
          <span className="font-semibold text-brand">Sort them →</span>
        </Link>
      )}
      {sets.length === 0 ? (
        <EmptyState
          icon={FolderOpen}
          title="Study sets appear here on their own"
          text="Put your files into folders (one per week, chapter or topic) in the Files tab. Each folder becomes a study set, generated automatically."
        />
      ) : (
        <div className="grid gap-4 grid-cols-1 sm:grid-cols-2 lg:grid-cols-4">
          {ordered.map((q, i) => (
            <motion.div
              key={q.id}
              initial={{ opacity: 0, y: 12 }}
              animate={{ opacity: 1, y: 0 }}
              transition={{ delay: Math.min(i, 12) * 0.03 }}
              className="relative"
            >
              <AnimatePresence>
                {selecting && (
                  <motion.span
                    initial={{ scale: 0 }}
                    animate={{ scale: 1 }}
                    exit={{ scale: 0 }}
                    className={`pointer-events-none absolute -top-2 -left-2 z-10 w-7 h-7 rounded-full border-2 flex items-center justify-center shadow-md ${
                      picked.has(q.id) ? "bg-brand border-brand text-white" : "bg-surface border-stroke"
                    }`}
                  >
                    {picked.has(q.id) && <Check className="w-4 h-4" />}
                  </motion.span>
                )}
              </AnimatePresence>
              <QuizCard
                quizName={q.name}
                description={
                  folderName(q.folder_id)
                    ? `${folders.find((f) => f.id === q.folder_id)!.file_count} file${folders.find((f) => f.id === q.folder_id)!.file_count === 1 ? "" : "s"} in ${folderName(q.folder_id)}`
                    : q.description
                }
                lastScore={q.last_score}
                status={q.generation_status}
                progress={q.progress}
                questionCount={q.question_count}
                selected={selecting && picked.has(q.id)}
                href={quizHref(q)}
                onOpen={() => onOpen(q)}
                onToggle={selecting ? () => toggle(q.id) : undefined}
              />
            </motion.div>
          ))}
        </div>
      )}
      <RegenerateModal
        isOpen={choosing}
        onClose={() => setChoosing(false)}
        quizIds={[...picked]}
        onDone={async () => {
          setChoosing(false);
          stopSelecting();
          await onRegenerated();
        }}
      />
    </>
  );
}

/* ------------------------------ Exams ------------------------------ */

function ExamsSection({
  course,
  sets,
  exams,
  onOpen,
  onCreated,
}: {
  course: Course;
  sets: QuizSummary[];
  exams: QuizSummary[];
  onOpen: (q: QuizSummary) => void;
  onCreated: () => void;
}) {
  const [creating, setCreating] = useState(false);
  return (
    <>
      <SectionHead title="Exams" text="Practice exams that combine the study sets you choose, like everything a midterm covers.">
        <button onClick={() => setCreating(true)} className="btn-primary" disabled={sets.length === 0}>
          <Plus className="w-4 h-4" /> New exam
        </button>
      </SectionHead>
      {exams.length === 0 ? (
        <EmptyState
          icon={ClipboardCheck}
          title={sets.length ? "No exams yet" : "Make study sets first"}
          text={
            sets.length
              ? "Pick the study sets your midterm or final covers and the AI writes a full practice exam from them."
              : "Exams are built from study sets. Put your files into folders in the Files tab and the sets will follow."
          }
          action={sets.length ? "New exam" : undefined}
          onAction={sets.length ? () => setCreating(true) : undefined}
        />
      ) : (
        <div className="grid gap-4 grid-cols-1 sm:grid-cols-2 lg:grid-cols-3">
          {exams.map((q, i) => (
            <motion.div key={q.id} initial={{ opacity: 0, y: 12 }} animate={{ opacity: 1, y: 0 }} transition={{ delay: Math.min(i, 12) * 0.04 }}>
              <QuizCard
                quizName={q.name}
                description={q.description}
                lastScore={q.last_score}
                status={q.generation_status}
                progress={q.progress}
                questionCount={q.question_count}
                href={quizHref(q)}
                onOpen={() => onOpen(q)}
              />
            </motion.div>
          ))}
        </div>
      )}
      <NewExamModal
        isOpen={creating}
        course={course}
        sets={sets}
        onClose={() => setCreating(false)}
        onCreated={() => {
          setCreating(false);
          onCreated();
        }}
      />
    </>
  );
}

function NewExamModal({
  isOpen,
  course,
  sets,
  onClose,
  onCreated,
}: {
  isOpen: boolean;
  course: Course;
  sets: QuizSummary[];
  onClose: () => void;
  onCreated: () => void;
}) {
  const [name, setName] = useState("Midterm");
  const [picked, setPicked] = useState<Set<number>>(new Set());
  const [focus, setFocus] = useState("");
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState("");

  useEffect(() => {
    if (isOpen) {
      setPicked(new Set(sets.map((s) => s.id)));
      setError("");
    }
    // Only as it opens: the sets are loaded again while any are generating, and the picks are the user's.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [isOpen]);

  const toggle = (id: number) =>
    setPicked((p) => {
      const next = new Set(p);
      if (next.has(id)) next.delete(id);
      else next.add(id);
      return next;
    });

  const create = async () => {
    setBusy(true);
    setError("");
    try {
      await createExam(course.id, { name: name.trim(), set_ids: [...picked], focus });
      onCreated();
    } catch (e) {
      setError((e as Error).message);
    } finally {
      setBusy(false);
    }
  };

  return (
    <Modal isOpen={isOpen} onClose={onClose} locked={busy} title="New exam" icon={<ClipboardCheck className="w-5 h-5" />} width="max-w-xl">
      <div className="flex flex-col gap-5">
        <div>
          <label className="label" htmlFor="exam-name">
            Name
          </label>
          <input id="exam-name" className="input" value={name} onChange={(e) => setName(e.target.value)} />
          <div className="mt-2 flex flex-wrap gap-2">
            {["Midterm", "Final", "Quiz 1", "Unit test"].map((n) => (
              <button
                key={n}
                onClick={() => setName(n)}
                aria-pressed={name === n}
                className={`chip transition ${name === n ? "bg-btn text-white" : "bg-surface-2 text-muted hover:text-foreground"}`}
              >
                {n}
              </button>
            ))}
          </div>
        </div>

        <div>
          <div className="flex items-center justify-between mb-2">
            <span className="label mb-0">Covers</span>
            <button
              className="text-sm font-semibold text-brand hover:underline"
              onClick={() => setPicked(picked.size === sets.length ? new Set() : new Set(sets.map((s) => s.id)))}
            >
              {picked.size === sets.length ? "Select none" : "Select all"}
            </button>
          </div>
          <ul className="flex flex-col gap-1.5 max-h-64 overflow-y-auto pr-1">
            {sets.map((s) => {
              const on = picked.has(s.id);
              return (
                <li key={s.id}>
                  <button
                    role="checkbox"
                    aria-checked={on}
                    onClick={() => toggle(s.id)}
                    className={`w-full flex items-center gap-3 rounded-xl border px-3 py-2.5 text-left transition ${on ? "border-brand bg-brand-soft" : "border-stroke hover:bg-surface-2"}`}
                  >
                    <span className={`w-5 h-5 rounded-md border-2 flex items-center justify-center flex-shrink-0 ${on ? "bg-brand border-brand text-white" : "border-stroke"}`}>
                      {on && <Check className="w-3.5 h-3.5" />}
                    </span>
                    <span className="flex-1 font-medium truncate">{s.name}</span>
                    {s.generation_status !== "success" && <span className="text-xs text-muted">generating</span>}
                  </button>
                </li>
              );
            })}
          </ul>
        </div>

        <div>
          <label className="label" htmlFor="exam-focus">
            Focus (optional)
          </label>
          <input id="exam-focus" className="input" placeholder="e.g. Harder questions, include calculations" value={focus} onChange={(e) => setFocus(e.target.value)} />
        </div>

        {error && <p role="alert" className="text-sm text-red-500">{error}</p>}
        <button onClick={create} className="btn-primary py-3" disabled={busy || !name.trim() || picked.size === 0}>
          {busy ? <Loader2 className="w-5 h-5 animate-spin" /> : <Wand2 className="w-5 h-5" />}
          Create exam from {picked.size} study set{picked.size === 1 ? "" : "s"}
        </button>
      </div>
    </Modal>
  );
}

/* ------------------------------ Files ------------------------------ */

const ALL = -1;
const UNSORTED = 0;

function FilesSection({
  course,
  files,
  folders,
  sets,
  reload,
}: {
  course: Course;
  files: CourseFile[];
  folders: CourseFolder[];
  sets: QuizSummary[];
  reload: () => Promise<void>;
}) {
  const [view, setView] = useState<number>(ALL);
  const [uploading, setUploading] = useState(false);
  const [newFolder, setNewFolder] = useState(false);
  const [organizing, setOrganizing] = useState(false);
  const [renaming, setRenaming] = useState<CourseFolder | null>(null);
  const [confirm, setConfirm] = useState<{ message: string; run: () => Promise<unknown> } | null>(null);
  const [alert, setAlert] = useState<string | null>(null);
  const [selected, setSelected] = useState<Set<number>>(new Set());
  const [downloading, setDownloading] = useState(false);

  const inFolder = (f: CourseFile) => f.folder_id != null && folders.some((d) => d.id === f.folder_id);
  const unsorted = files.filter((f) => !inFolder(f));
  const shown = (view === ALL ? files : view === UNSORTED ? unsorted : files.filter((f) => f.folder_id === view)).slice().sort(byName);
  const current = folders.find((f) => f.id === view);
  const setFor = (folderId: number) => sets.find((s) => s.folder_id === folderId);

  // A view that no longer exists (folder deleted) falls back to all files.
  useEffect(() => {
    if (view > 0 && !folders.some((f) => f.id === view)) setView(ALL);
  }, [folders, view]);

  // The selection belongs to the view it was made in, and drops files that are gone.
  useEffect(() => setSelected(new Set()), [view]);
  useEffect(() => {
    setSelected((prev) => {
      const next = new Set([...prev].filter((id) => files.some((f) => f.id === id)));
      return next.size === prev.size ? prev : next;
    });
  }, [files]);

  const picked = shown.filter((f) => selected.has(f.id));
  const allPicked = shown.length > 0 && picked.length === shown.length;
  const toggle = (id: number) =>
    setSelected((prev) => {
      const next = new Set(prev);
      if (next.has(id)) next.delete(id);
      else next.add(id);
      return next;
    });
  const toggleAll = () => setSelected(allPicked ? new Set() : new Set(shown.map((f) => f.id)));
  const zipName = [course.code || course.name, current?.name ?? (view === UNSORTED ? "Not in a folder" : null)].filter(Boolean).join(" - ");

  const download = async (list: CourseFile[]) => {
    setDownloading(true);
    try {
      await downloadFiles(list, zipName);
    } catch (e) {
      setAlert((e as Error).message);
    } finally {
      setDownloading(false);
    }
  };

  const act = async (run: () => Promise<unknown>) => {
    try {
      await run();
    } catch (e) {
      setAlert((e as Error).message);
    }
    await reload();
  };

  return (
    <>
      <SectionHead title="Files" text="Each folder becomes a study set. Adding, moving or removing files updates the folder's study set automatically.">
        <button onClick={() => setUploading(true)} className="btn-primary">
          <UploadCloud className="w-4 h-4" /> Upload{current ? ` to ${current.name}` : ""}
        </button>
        <button onClick={() => setNewFolder(true)} className="btn-secondary">
          <FolderPlus className="w-4 h-4" /> New folder
        </button>
        <button onClick={() => setOrganizing(true)} className="btn-secondary" disabled={files.length === 0}>
          <Sparkles className="w-4 h-4" /> Organize with AI
        </button>
      </SectionHead>

      {files.length === 0 && folders.length === 0 ? (
        <EmptyState
          icon={UploadCloud}
          title="No files in this course"
          text="Upload lecture slides, notes, readings or YouTube lectures, then sort them into folders (one per week or topic). Each folder becomes a study set."
          action="Upload files"
          onAction={() => setUploading(true)}
        />
      ) : (
        <div className="grid grid-cols-[minmax(0,1fr)] md:grid-cols-[16rem_minmax(0,1fr)] gap-6 items-start">
          {/* Folders */}
          <nav aria-label="Folders" className="card p-2 flex flex-col gap-0.5 max-md:max-h-72 md:max-h-[calc(100dvh-8rem)] overflow-y-auto md:sticky md:top-24">
            <FolderButton icon={<FolderOpen className="w-4 h-4" />} name="All files" count={files.length} active={view === ALL} onClick={() => setView(ALL)} />
            {folders.map((f) => {
              const set = setFor(f.id);
              return (
                <FolderButton
                  key={f.id}
                  icon={<Folder className="w-4 h-4" />}
                  name={f.name}
                  count={f.file_count}
                  active={view === f.id}
                  onClick={() => setView(f.id)}
                  status={set ? (set.generation_status === "success" ? "ready" : set.generation_status === "failed" ? "failed" : "working") : undefined}
                />
              );
            })}
            {unsorted.length > 0 && (
              <FolderButton icon={<Inbox className="w-4 h-4" />} name="Not in a folder" count={unsorted.length} active={view === UNSORTED} onClick={() => setView(UNSORTED)} muted />
            )}
          </nav>

          {/* Files */}
          <div className="flex flex-col gap-4 min-w-0">
            {current && (
              <div className="flex flex-wrap items-center gap-2">
                <h3 className="text-lg font-bold flex-1 min-w-0 truncate">{current.name}</h3>
                <button className="btn-ghost px-3 py-1.5 text-sm" onClick={() => setRenaming(current)}>
                  <Pencil className="w-4 h-4" /> Rename
                </button>
                <button
                  className="btn-ghost px-3 py-1.5 text-sm hover:text-red-500 hover:bg-red-500/10"
                  onClick={() =>
                    setConfirm({
                      message: `Delete the folder “${current.name}” and its study set? Its files stay in the course.`,
                      run: () => deleteFolder(course.id, current.id),
                    })
                  }
                >
                  <Trash2 className="w-4 h-4" /> Delete folder
                </button>
              </div>
            )}
            {view === UNSORTED && unsorted.length > 0 && (
              <p className="rounded-xl bg-amber-400/10 px-4 py-3 text-sm text-amber-700 dark:text-amber-300">
                Files outside folders aren&apos;t in any study set. Move them into a folder, or let the AI sort them.
              </p>
            )}
            {shown.length === 0 ? (
              <div className="card border-dashed p-10 text-center text-muted">
                {current ? (
                  <>
                    This folder is empty.{" "}
                    <button className="font-semibold text-brand hover:underline" onClick={() => setUploading(true)}>
                      Upload files into it
                    </button>{" "}
                    or move some here.
                  </>
                ) : (
                  "No files here."
                )}
              </div>
            ) : (
              <div className="card divide-y divide-stroke">
                {/* Selection toolbar: select all, then act on the picked files (or download the whole view). */}
                <div className="flex flex-wrap items-center gap-2 px-4 sm:px-5 py-2.5 bg-surface-2/40 rounded-t-2xl">
                  <Checkbox checked={allPicked} partial={picked.length > 0 && !allPicked} onClick={toggleAll} label={allPicked ? "Deselect all" : "Select all"} />
                  <button onClick={toggleAll} className="text-sm font-semibold mr-auto">
                    {picked.length > 0 ? `${picked.length} of ${shown.length} selected` : `Select all (${shown.length})`}
                  </button>
                  {picked.length > 0 ? (
                    <>
                      <button className="btn-ghost px-3 py-1.5 text-sm" disabled={downloading} onClick={() => download(picked)}>
                        {downloading ? <Loader2 className="w-4 h-4 animate-spin" /> : <Download className="w-4 h-4" />} Download
                      </button>
                      <MoveMenu
                        folders={folders}
                        current={picked.every((f) => f.folder_id === picked[0].folder_id) ? picked[0].folder_id : undefined}
                        canUnfile={picked.some((f) => f.folder_id != null)}
                        onMove={(folderId) =>
                          act(async () => {
                            await moveFiles(course.id, picked.map((f) => f.id), folderId);
                            setSelected(new Set());
                          })
                        }
                      />
                      <button
                        className="btn-ghost px-3 py-1.5 text-sm hover:text-red-500 hover:bg-red-500/10"
                        onClick={() =>
                          setConfirm({
                            message: picked.length === 1 ? `Delete “${picked[0].name}”?` : `Delete these ${picked.length} files? This can't be undone.`,
                            run: async () => {
                              await deleteFiles(picked.map((f) => f.id));
                              setSelected(new Set());
                            },
                          })
                        }
                      >
                        <Trash2 className="w-4 h-4" /> Delete
                      </button>
                      <button className="icon-btn" title="Clear selection" aria-label="Clear selection" onClick={() => setSelected(new Set())}>
                        <X className="w-4 h-4" />
                      </button>
                    </>
                  ) : (
                    <button className="btn-ghost px-3 py-1.5 text-sm" disabled={downloading} onClick={() => download(shown)}>
                      {downloading ? <Loader2 className="w-4 h-4 animate-spin" /> : <Download className="w-4 h-4" />} Download all
                    </button>
                  )}
                </div>
                <AnimatePresence initial={false}>
                  {shown.map((f, i) => (
                    <FileRow
                      key={f.id}
                      file={f}
                      index={i}
                      folders={folders}
                      showFolder={view === ALL}
                      selected={selected.has(f.id)}
                      onToggle={() => toggle(f.id)}
                      onDownload={() => download([f])}
                      onMove={(folderId) => act(() => moveFiles(course.id, [f.id], folderId))}
                      onDelete={() => setConfirm({ message: `Delete “${f.name}”?`, run: () => deleteFiles([f.id]) })}
                    />
                  ))}
                </AnimatePresence>
              </div>
            )}
          </div>
        </div>
      )}

      {uploading && (
        <FileUploadPopup
          isOpen
          onClose={() => {
            setUploading(false);
            reload();
          }}
          onFileUpload={(file, onProgress) => uploadFile(file, { courseId: course.id, folderId: current ? String(current.id) : null }, onProgress)}
          onYouTubeUpload={(url, onProgress) => uploadYouTube(url, { courseId: course.id, folderId: current ? String(current.id) : null }, onProgress)}
        />
      )}

      <NameModal
        isOpen={newFolder}
        title="New folder"
        placeholder="e.g. Week 1"
        action="Create folder"
        onClose={() => setNewFolder(false)}
        onSubmit={async (name) => {
          const folder = await createFolder(course.id, name);
          await reload();
          setView(folder.id);
        }}
      />
      <NameModal
        isOpen={!!renaming}
        title="Rename folder"
        initial={renaming?.name}
        action="Rename"
        onClose={() => setRenaming(null)}
        onSubmit={async (name) => {
          await renameFolder(course.id, renaming!.id, name);
          await reload();
        }}
      />
      <OrganizeModal
        isOpen={organizing}
        course={course}
        files={files}
        onClose={() => setOrganizing(false)}
        onApplied={async () => {
          setOrganizing(false);
          await reload();
        }}
      />

      {confirm && (
        <AlertPopup
          message={confirm.message}
          onClose={() => setConfirm(null)}
          actions={[
            { label: "Cancel", color: "gray", onClick: () => setConfirm(null) },
            {
              label: "Delete",
              color: "red",
              onClick: () => {
                const run = confirm.run;
                setConfirm(null);
                act(run);
              },
            },
          ]}
        />
      )}
      {alert && <AlertPopup message={alert} onClose={() => setAlert(null)} />}
    </>
  );
}

function FolderButton({
  icon,
  name,
  count,
  active,
  onClick,
  status,
  muted,
}: {
  icon: React.ReactNode;
  name: string;
  count: number;
  active: boolean;
  onClick: () => void;
  status?: "ready" | "working" | "failed";
  muted?: boolean;
}) {
  return (
    <button
      onClick={onClick}
      aria-current={active || undefined}
      className={`relative flex flex-shrink-0 items-center gap-2.5 rounded-xl px-3 py-2 text-sm font-semibold text-left transition ${
        active ? "text-brand" : muted ? "text-muted hover:bg-surface-2" : "hover:bg-surface-2"
      }`}
    >
      {active && <motion.span layoutId="folder-active" className="absolute inset-0 rounded-xl bg-brand-soft" transition={{ type: "spring", stiffness: 400, damping: 34 }} />}
      <span className="relative">{icon}</span>
      <span className="relative flex-1 truncate">{name}</span>
      {status === "working" && <Loader2 aria-label="Generating" className="relative w-3.5 h-3.5 animate-spin text-amber-500" />}
      {status === "ready" && <BookOpen aria-label="Study set ready" className="relative w-3.5 h-3.5 text-emerald-500" />}
      {status === "failed" && <span role="img" aria-label="Generating failed" className="relative w-2 h-2 rounded-full bg-red-500" />}
      <span className="relative text-xs text-muted tabular-nums">{count}</span>
    </button>
  );
}

function Checkbox({ checked, partial, onClick, label }: { checked: boolean; partial?: boolean; onClick: () => void; label: string }) {
  return (
    <button
      role="checkbox"
      aria-checked={partial ? "mixed" : checked}
      aria-label={label}
      title={label}
      onClick={onClick}
      className={`w-5 h-5 rounded-md border-2 flex items-center justify-center flex-shrink-0 transition ${
        checked || partial ? "bg-brand border-brand text-white" : "border-stroke hover:border-brand"
      }`}
    >
      {checked ? <Check className="w-3.5 h-3.5" strokeWidth={3} /> : partial ? <Minus className="w-3.5 h-3.5" strokeWidth={3} /> : null}
    </button>
  );
}

/** "Move to" for the selected files: a folder, or out of folders. current is their shared folder, if they share one. */
function MoveMenu({
  folders,
  current,
  canUnfile,
  onMove,
}: {
  folders: CourseFolder[];
  current: number | null | undefined;
  canUnfile: boolean;
  onMove: (folderId: number | null) => void;
}) {
  const [open, setOpen] = useState(false);
  const pick = (folderId: number | null) => {
    setOpen(false);
    onMove(folderId);
  };
  return (
    <div className="relative">
      <button className="btn-ghost px-3 py-1.5 text-sm" aria-expanded={open} onClick={() => setOpen(!open)} disabled={folders.length === 0 && !canUnfile}>
        <Folder className="w-4 h-4" /> Move to
      </button>
      <AnimatePresence>
        {open && (
          <>
            <div className="fixed inset-0 z-10" onClick={() => setOpen(false)} />
            <motion.div
              initial={{ opacity: 0, scale: 0.95, y: -4 }}
              animate={{ opacity: 1, scale: 1, y: 0 }}
              exit={{ opacity: 0, scale: 0.95 }}
              style={{ transformOrigin: "top right" }}
              className="absolute left-0 sm:left-auto sm:right-0 top-10 z-20 w-56 card p-1.5 max-h-72 overflow-y-auto"
            >
              {folders.slice().sort(byName).map((f) => (
                <button
                  key={f.id}
                  disabled={f.id === current}
                  onClick={() => pick(f.id)}
                  className="w-full flex items-center gap-2 px-3 py-1.5 rounded-lg text-sm text-left hover:bg-surface-2 disabled:opacity-40"
                >
                  <Folder className="w-4 h-4 text-muted" /> <span className="truncate">{f.name}</span>
                </button>
              ))}
              {canUnfile && (
                <button onClick={() => pick(null)} className="w-full flex items-center gap-2 px-3 py-1.5 rounded-lg text-sm text-left text-muted hover:bg-surface-2">
                  <Inbox className="w-4 h-4" /> Out of folders
                </button>
              )}
            </motion.div>
          </>
        )}
      </AnimatePresence>
    </div>
  );
}

function FileRow({
  file,
  index,
  folders,
  showFolder,
  selected,
  onToggle,
  onDownload,
  onMove,
  onDelete,
}: {
  file: CourseFile;
  index: number;
  folders: CourseFolder[];
  showFolder: boolean;
  selected: boolean;
  onToggle: () => void;
  onDownload: () => void;
  onMove: (folderId: number | null) => void;
  onDelete: () => void;
}) {
  const [menu, setMenu] = useState(false);
  const folder = folders.find((f) => f.id === file.folder_id);
  return (
    <motion.div
      initial={{ opacity: 0, x: -10 }}
      animate={{ opacity: 1, x: 0 }}
      exit={{ opacity: 0, height: 0 }}
      transition={{ delay: Math.min(index, 15) * 0.02 }}
      className={`group relative flex items-center gap-3 sm:gap-4 px-4 sm:px-5 py-3 transition last:rounded-b-2xl ${selected ? "bg-brand-soft" : "hover:bg-surface-2/60"}`}
    >
      <Checkbox checked={selected} onClick={onToggle} label={selected ? `Deselect ${file.name}` : `Select ${file.name}`} />
      <span className="w-10 h-10 rounded-xl bg-sky-500/15 text-sky-600 dark:text-sky-400 flex items-center justify-center text-[10px] font-extrabold flex-shrink-0">
        {file.name.includes(".") ? file.name.split(".").pop()!.toUpperCase().slice(0, 4) : "FILE"}
      </span>
      <div className="flex-1 min-w-0">
        <p className="font-semibold truncate">{file.name}</p>
        <p className="text-xs text-muted">
          {formatBytes(file.size)}
          {showFolder && (folder ? ` · ${folder.name}` : " · not in a folder")}
        </p>
      </div>
      <button onClick={() => setMenu(!menu)} className="icon-btn flex-shrink-0" title="Download, move or delete" aria-label={`Download, move or delete ${file.name}`} aria-expanded={menu}>
        <MoreHorizontal className="w-4 h-4" />
      </button>
      <AnimatePresence>
        {menu && (
          <>
            <div className="fixed inset-0 z-10" onClick={() => setMenu(false)} />
            <motion.div
              initial={{ opacity: 0, scale: 0.95, y: -4 }}
              animate={{ opacity: 1, scale: 1, y: 0 }}
              exit={{ opacity: 0, scale: 0.95 }}
              style={{ transformOrigin: "top right" }}
              className="absolute right-4 top-12 z-20 w-56 card p-1.5 max-h-72 overflow-y-auto"
            >
              <button
                onClick={() => {
                  setMenu(false);
                  onDownload();
                }}
                className="w-full flex items-center gap-2 px-3 py-1.5 rounded-lg text-sm text-left hover:bg-surface-2"
              >
                <Download className="w-4 h-4 text-muted" /> Download
              </button>
              <hr className="border-stroke my-1.5" />
              <p className="px-3 pt-1 pb-1.5 text-xs font-bold uppercase tracking-wider text-muted">Move to</p>
              {folders.map((f) => (
                <button
                  key={f.id}
                  disabled={f.id === file.folder_id}
                  onClick={() => {
                    setMenu(false);
                    onMove(f.id);
                  }}
                  className="w-full flex items-center gap-2 px-3 py-1.5 rounded-lg text-sm text-left hover:bg-surface-2 disabled:opacity-40"
                >
                  <Folder className="w-4 h-4 text-muted" /> <span className="truncate">{f.name}</span>
                </button>
              ))}
              {file.folder_id != null && (
                <button
                  onClick={() => {
                    setMenu(false);
                    onMove(null);
                  }}
                  className="w-full flex items-center gap-2 px-3 py-1.5 rounded-lg text-sm text-left text-muted hover:bg-surface-2"
                >
                  <Inbox className="w-4 h-4" /> Out of folders
                </button>
              )}
              <hr className="border-stroke my-1.5" />
              <button
                onClick={() => {
                  setMenu(false);
                  onDelete();
                }}
                className="w-full flex items-center gap-2 px-3 py-1.5 rounded-lg text-sm text-left text-red-500 hover:bg-red-500/10"
              >
                <Trash2 className="w-4 h-4" /> Delete file
              </button>
            </motion.div>
          </>
        )}
      </AnimatePresence>
    </motion.div>
  );
}

/** The AI proposes folders for the course's files; you can rename them or drop any before they're made. */
function OrganizeModal({
  isOpen,
  course,
  files,
  onClose,
  onApplied,
}: {
  isOpen: boolean;
  course: Course;
  files: CourseFile[];
  onClose: () => void;
  onApplied: () => Promise<void>;
}) {
  const [plan, setPlan] = useState<FolderPlan[] | null>(null);
  const [busy, setBusy] = useState<"thinking" | "applying" | null>(null);
  const [error, setError] = useState("");
  const names = useMemo(() => new Map(files.map((f) => [f.id, f.name])), [files]);

  useEffect(() => {
    if (!isOpen) return;
    let live = true;
    setPlan(null);
    setError("");
    setBusy("thinking");
    organizeFiles(course.id)
      .then(
        (p) => live && setPlan(p),
        (e) => live && setError((e as Error).message)
      )
      .finally(() => live && setBusy(null));
    return () => {
      live = false;
    };
  }, [isOpen, course.id]);

  const apply = async () => {
    if (!plan) return;
    setBusy("applying");
    try {
      await applyFolders(course.id, plan);
      await onApplied();
    } catch (e) {
      setError((e as Error).message);
    } finally {
      setBusy(null);
    }
  };

  return (
    <Modal isOpen={isOpen} onClose={onClose} locked={busy === "applying"} title="Organize with AI" icon={<Sparkles className="w-5 h-5" />} width="max-w-2xl">
      {busy === "thinking" ? (
        <div className="flex flex-col items-center gap-3 py-10 text-muted">
          <Loader2 className="w-8 h-8 animate-spin text-brand" />
          Sorting {files.length} files into folders…
        </div>
      ) : plan ? (
        <div className="flex flex-col gap-4">
          <p className="text-sm text-muted">
            Here&apos;s how the AI would sort them. Rename or remove folders, then apply: each folder becomes a study set.
          </p>
          <div className="flex flex-col gap-3 max-h-[50vh] overflow-y-auto pr-1">
            {plan.map((folder, i) => (
              <motion.div key={i} initial={{ opacity: 0, y: 8 }} animate={{ opacity: 1, y: 0 }} transition={{ delay: i * 0.04 }} className="rounded-2xl border border-stroke p-3">
                <div className="flex items-center gap-2">
                  <Folder className="w-4 h-4 text-amber-500 flex-shrink-0" />
                  <input
                    aria-label="Folder name"
                    className="input py-1.5 px-2.5 text-sm font-semibold"
                    value={folder.name}
                    onChange={(e) => setPlan(plan.map((p, j) => (j === i ? { ...p, name: e.target.value } : p)))}
                  />
                  <button onClick={() => setPlan(plan.filter((_, j) => j !== i))} className="icon-btn w-8 h-8 hover:text-red-500" title="Don't make this folder" aria-label={`Don't make ${folder.name}`}>
                    <Trash2 className="w-4 h-4" />
                  </button>
                </div>
                <ul className="mt-2 ml-6 flex flex-col gap-0.5">
                  {folder.file_ids.map((id) => (
                    <li key={id} className="text-sm text-muted truncate">
                      {names.get(id)}
                    </li>
                  ))}
                </ul>
              </motion.div>
            ))}
          </div>
          {error && <p role="alert" className="text-sm text-red-500">{error}</p>}
          <button onClick={apply} className="btn-primary py-3" disabled={!!busy || plan.length === 0}>
            {busy === "applying" ? <Loader2 className="w-5 h-5 animate-spin" /> : <Check className="w-5 h-5" />}
            Make {plan.length} folder{plan.length === 1 ? "" : "s"}
          </button>
        </div>
      ) : (
        <p role="alert" className="text-sm text-red-500 py-4">{error || "Something went wrong."}</p>
      )}
    </Modal>
  );
}

function NameModal({
  isOpen,
  title,
  initial = "",
  placeholder,
  action,
  onClose,
  onSubmit,
}: {
  isOpen: boolean;
  title: string;
  initial?: string;
  placeholder?: string;
  action: string;
  onClose: () => void;
  onSubmit: (name: string) => Promise<void>;
}) {
  const [name, setName] = useState(initial);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState("");
  useEffect(() => {
    if (isOpen) {
      setName(initial);
      setError("");
    }
  }, [isOpen, initial]);

  return (
    <Modal isOpen={isOpen} onClose={onClose} locked={busy} title={title} icon={<FolderPlus className="w-5 h-5" />} width="max-w-sm">
      <form
        className="flex flex-col gap-4"
        onSubmit={async (e) => {
          e.preventDefault();
          if (busy) return;
          setBusy(true);
          setError("");
          try {
            await onSubmit(name.trim());
            onClose();
          } catch (err) {
            setError((err as Error).message);
          } finally {
            setBusy(false);
          }
        }}
      >
        <input className="input" aria-label="Folder name" placeholder={placeholder} value={name} onChange={(e) => setName(e.target.value)} autoFocus />
        {error && <p role="alert" className="text-sm text-red-500">{error}</p>}
        <button type="submit" className="btn-primary" disabled={busy || !name.trim()}>
          {busy && <Loader2 className="w-4 h-4 animate-spin" />} {action}
        </button>
      </form>
    </Modal>
  );
}

function SectionHead({ title, text, children }: { title: string; text: string; children?: React.ReactNode }) {
  return (
    <div className="flex flex-col lg:flex-row lg:items-end justify-between gap-4 mb-6">
      <div>
        <h2 className="text-2xl font-extrabold tracking-tight">{title}</h2>
        <p className="text-muted mt-1 max-w-2xl">{text}</p>
      </div>
      {children && <div className="flex flex-wrap gap-2">{children}</div>}
    </div>
  );
}

/* ------------------------------ Edit course ------------------------------ */

function EditCourseModal({
  isOpen,
  course,
  onClose,
  onSaved,
  onDeleted,
}: {
  isOpen: boolean;
  course: Course;
  onClose: () => void;
  onSaved: (c: Course) => void;
  onDeleted: () => void;
}) {
  const [draft, setDraft] = useState({ code: course.code, name: course.name, term: course.term, color: course.color });
  const [busy, setBusy] = useState(false);
  const [confirmDelete, setConfirmDelete] = useState(false);
  const [error, setError] = useState("");

  useEffect(() => {
    if (!isOpen) return;
    setDraft({ code: course.code, name: course.name, term: course.term, color: course.color });
    setError("");
    // Only as it opens: the course is loaded again while sets are generating, and what's typed is the user's.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [isOpen]);

  const save = async (e: React.FormEvent) => {
    e.preventDefault();
    setBusy(true);
    setError("");
    try {
      onSaved(await updateCourse(course.id, draft));
      onClose();
    } catch (err) {
      setError((err as Error).message);
    } finally {
      setBusy(false);
    }
  };

  return (
    <Modal isOpen={isOpen} onClose={onClose} locked={busy} title="Edit course" icon={<Pencil className="w-5 h-5" />}>
      <form onSubmit={save} className="flex flex-col gap-4">
        <div className="grid grid-cols-[7rem_minmax(0,1fr)] gap-3">
          <div>
            <label className="label" htmlFor="edit-code">
              Code
            </label>
            <input id="edit-code" className="input" value={draft.code} onChange={(e) => setDraft({ ...draft, code: e.target.value })} />
          </div>
          <div>
            <label className="label" htmlFor="edit-name">
              Name
            </label>
            <input id="edit-name" className="input" value={draft.name} onChange={(e) => setDraft({ ...draft, name: e.target.value })} />
          </div>
        </div>
        <div>
          <label className="label" htmlFor="edit-term">
            Term
          </label>
          <input id="edit-term" className="input" value={draft.term} onChange={(e) => setDraft({ ...draft, term: e.target.value })} />
        </div>
        <div>
          <span className="label">Colour</span>
          <div className="flex flex-wrap gap-2">
            {Object.entries(courseColors).map(([key, c]) => (
              <button
                type="button"
                key={key}
                onClick={() => setDraft({ ...draft, color: key })}
                className={`w-8 h-8 rounded-full bg-gradient-to-br ${c.gradient} transition ${
                  draft.color === key ? "ring-2 ring-offset-2 ring-offset-surface ring-brand scale-110" : "hover:scale-110"
                }`}
                aria-label={key}
                aria-pressed={draft.color === key}
              />
            ))}
          </div>
        </div>
        {error && <p role="alert" className="text-sm text-red-500">{error}</p>}
        <button type="submit" className="btn-primary" disabled={busy || !draft.name.trim()}>
          {busy && <Loader2 className="w-4 h-4 animate-spin" />} Save
        </button>
        <button type="button" onClick={() => setConfirmDelete(true)} disabled={busy} className="btn-ghost text-red-500 hover:text-red-500 hover:bg-red-500/10">
          <Trash2 className="w-4 h-4" /> Delete course
        </button>
      </form>
      {confirmDelete && (
        <AlertPopup
          message={`Delete ${course.code || course.name}, with all its study sets, exams and files? This can't be undone.`}
          onClose={() => setConfirmDelete(false)}
          actions={[
            { label: "Cancel", color: "gray", onClick: () => setConfirmDelete(false) },
            {
              label: "Delete",
              color: "red",
              onClick: async () => {
                setConfirmDelete(false);
                setBusy(true);
                setError("");
                try {
                  await deleteCourse(course.id);
                  onDeleted();
                } catch (e) {
                  setError((e as Error).message);
                  setBusy(false);
                }
              },
            },
          ]}
        />
      )}
    </Modal>
  );
}
