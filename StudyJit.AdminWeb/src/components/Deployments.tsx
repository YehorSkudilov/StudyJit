"use client";

import { useCallback, useEffect, useState, type FormEvent } from "react";
import type { Commit, Job, Run, Unpublished, Workflow, WorkflowInput } from "@/lib/api";
import * as f from "@/lib/format";
import { Head, Info, Status, Tiles, useAct, useAdmin, useEvery, useLoad } from "./ui";
import s from "./admin.module.css";

// The repository's GitHub Actions, through the API (which holds the GitHub token): what's waiting to be published
// (the commits after the last version bump commit), running Publish and the other workflows, and every run's progress.
// Running anything makes the repository public first; the API makes it private again once the last run has finished.

const active = (run: Run) => run.status !== "completed";

export function Deployments() {
  const { api } = useAdmin();
  const overview = useLoad(() => api.deployments(), "deployments");
  const runs = useLoad(() => api.runs(), "runs");
  // Set for a minute after starting something, until its run shows up.
  const [justStarted, setJustStarted] = useState(false);

  const anyActive = runs.data?.runs.some(active) ?? false;
  // Every 4 s while something runs, else every 20 s.
  useEvery(anyActive || justStarted ? 4 : 20, runs.reload);
  useEvery(60, overview.reload);

  // When a run finishes, a version may have been bumped: what's unpublished changes.
  const activeIds = runs.data?.runs.filter(active).map((r) => r.id).join(",") ?? "";
  const [lastActive, setLastActive] = useState(activeIds);
  if (activeIds !== lastActive) {
    setLastActive(activeIds);
    if (lastActive.split(",").some((id) => id && !activeIds.split(",").includes(id))) overview.reload();
  }

  const reloadRuns = runs.reload;
  const started = useCallback(() => {
    setJustStarted(true);
    setTimeout(() => setJustStarted(false), 60_000);
    reloadRuns();
  }, [reloadRuns]);

  const o = overview.data;
  const repo = runs.data?.repository ?? o?.repository;
  const keeper = runs.data?.keeper ?? o?.keeper;
  const running = runs.data?.runs.filter(active) ?? [];
  const recent = runs.data?.runs.filter((r) => !active(r)) ?? [];
  const publish = o?.workflows.find((w) => w.isPublish);
  const others = o?.workflows.filter((w) => !w.isPublish) ?? [];

  return (
    <div className={s.stack}>
      <Head
        title="Deployments"
        caption={repo ? `${repo.fullName} · ${repo.defaultBranch}` : undefined}
        onRefresh={() => {
          overview.reload();
          runs.reload();
        }}
      >
        {repo && <Visibility isPrivate={repo.isPrivate} />}
      </Head>
      <Status busy={overview.busy && !o} error={overview.error ?? (o ? null : runs.error)} />

      {keeper && (
        <p className={s.caption}>
          {keeper.state === "error" ? <span className={s.error}>{keeper.message}</span> : keeper.message}
          {keeper.lastChange && keeper.lastChangeUtc && (
            <span className={s.small}>
              {" "}
              · {keeper.lastChange} {f.ago(keeper.lastChangeUtc)}
            </span>
          )}
        </p>
      )}

      {o && (
        <Tiles
          tiles={[
            {
              label: "Unpublished commits",
              value: o.unpublished.versionFound ? f.number(o.unpublished.commits) : `${f.number(o.unpublished.commits)}+`,
              note: o.unpublished.merges ? `+ ${o.unpublished.merges} merges` : undefined,
            },
            {
              label: "Files changed",
              value: f.number(o.unpublished.filesChanged),
              note: o.unpublished.filesChanged ? `+${f.number(o.unpublished.additions)} −${f.number(o.unpublished.deletions)}` : undefined,
            },
            {
              label: "Published version",
              value: o.unpublished.version ?? "—",
              note: o.unpublished.versionCommit ? f.ago(o.unpublished.versionCommit.dateUtc) : "no version bump found",
            },
            { label: "Running now", value: f.number(running.length), note: running.length ? "updates every 4 s" : "nothing running" },
            { label: "Repository", value: repo ? (repo.isPrivate ? "Private" : "Public") : "—", note: o.autoPrivate ? "private when idle" : "left as it is" },
          ]}
        />
      )}

      {running.length > 0 && (
        <>
          <h2 className={s.section}>Running now</h2>
          {running.map((run) => (
            <RunningCard key={run.id} run={run} reload={runs.reload} />
          ))}
        </>
      )}

      {o && <UnpublishedCard unpublished={o.unpublished} />}

      {publish && (
        <>
          <h2 className={s.section}>Publish</h2>
          <WorkflowCard key={formKey(publish)} workflow={publish} open onStarted={started} />
        </>
      )}

      {others.length > 0 && (
        <>
          <h2 className={s.section}>Other workflows</h2>
          {others.map((w) => (
            <WorkflowCard key={formKey(w)} workflow={w} onStarted={started} />
          ))}
        </>
      )}

      {recent.length > 0 && (
        <>
          <h2 className={s.section}>Recent runs</h2>
          <div className={s.cardFlush}>
            {recent.map((run) => (
              <RecentRun key={run.id} run={run} onStarted={started} />
            ))}
          </div>
        </>
      )}
    </div>
  );
}

function Visibility({ isPrivate }: { isPrivate: boolean }) {
  return (
    <span
      className={isPrivate ? s.badgeSuccess : s.badgeWarning}
      style={{ alignSelf: "center", display: "inline-flex", alignItems: "center", gap: 4 }}
      title={isPrivate ? "Only collaborators see the code" : "Anyone can see the code"}
    >
      <svg width="13" height="13" viewBox="0 0 24 24" fill="currentColor" aria-hidden="true">
        <path d={isPrivate ? lockIcon : globeIcon} />
      </svg>
      {isPrivate ? "Private" : "Public"}
    </span>
  );
}

// Material's "lock" and "public" icons, as on BudgetBuddy's admin.
const lockIcon =
  "M18 8h-1V6c0-2.76-2.24-5-5-5S7 3.24 7 6v2H6c-1.1 0-2 .9-2 2v10c0 1.1.9 2 2 2h12c1.1 0 2-.9 2-2V10c0-1.1-.9-2-2-2zm-6 9c-1.1 0-2-.9-2-2s.9-2 2-2 2 .9 2 2-.9 2-2 2zm3.1-9H8.9V6c0-1.71 1.39-3.1 3.1-3.1 1.71 0 3.1 1.39 3.1 3.1v2z";
const globeIcon =
  "M12 2C6.48 2 2 6.48 2 12s4.48 10 10 10 10-4.48 10-10S17.52 2 12 2zm-1 17.93c-3.95-.49-7-3.85-7-7.93 0-.62.08-1.21.21-1.79L9 15v1c0 1.1.9 2 2 2v1.93zm6.9-2.54c-.26-.81-1-1.39-1.9-1.39h-1v-3c0-.55-.45-1-1-1H8v-2h2c.55 0 1-.45 1-1V7h2c1.1 0 2-.9 2-2v-.41c2.93 1.19 5 4.06 5 7.41 0 2.08-.8 3.97-2.1 5.39z";

function UnpublishedCard({ unpublished: u }: { unpublished: Unpublished }) {
  const [all, setAll] = useState(false);
  const shown = all ? u.recent : u.recent.slice(0, 8);
  return (
    <>
      <h2 className={s.section}>Waiting to be published</h2>
      <div className={s.cardFlush}>
        <div className={s.row}>
          <span className={s.rowMain}>
            <span className={s.rowTitle}>
              {u.commits === 0 && u.versionFound
                ? `Everything is published${u.version ? ` in ${u.version}` : ""}`
                : `${u.versionFound ? u.commits : `${u.commits}+`} commit${u.commits === 1 ? "" : "s"} since ${u.version ?? "the last release"}`}
            </span>
            <span className={s.small}>
              {u.versionFound
                ? `Counted from the last version bump commit${u.versionCommit ? `, ${f.dateTime(u.versionCommit.dateUtc)}` : ""}.`
                : `No version bump commit in the last ${u.scanned ?? u.commits} commits.`}
              {u.authors.length > 0 && ` By ${u.authors.join(", ")}.`}
            </span>
          </span>
          {u.compareUrl && (
            <a className={s.buttonQuiet} style={smallButton} href={u.compareUrl} target="_blank" rel="noreferrer">
              Compare on GitHub
            </a>
          )}
        </div>
        {shown.map((c) => (
          <CommitRow key={c.sha} commit={c} />
        ))}
        {u.recent.length > shown.length && (
          <button className={s.row} onClick={() => setAll(true)}>
            <span className={s.small}>Show all {u.recent.length}</span>
          </button>
        )}
        {u.versionCommit && <CommitRow commit={u.versionCommit} released />}
      </div>
    </>
  );
}

function CommitRow({ commit: c, released }: { commit: Commit; released?: boolean }) {
  return (
    <a className={s.row} href={c.url} target="_blank" rel="noreferrer" style={c.isMerge ? { opacity: 0.6 } : undefined}>
      {/* eslint-disable-next-line @next/next/no-img-element -- a static export: no image optimisation */}
      {c.authorAvatar ? <img className={s.avatarImage} src={c.authorAvatar} alt="" /> : <span className={s.avatar}>{f.initials(undefined, c.author ?? "?")}</span>}
      <span className={s.rowMain}>
        <span className={s.rowTitle}>{c.message || "(no message)"}</span>
        <span className={s.small}>
          {c.author ?? "unknown"} · {f.ago(c.dateUtc)} · {c.sha.slice(0, 7)}
          {c.isMerge && " · merge"}
        </span>
      </span>
      {released && <span className={s.badgeSuccess}>Published</span>}
    </a>
  );
}

/** A workflow's run form: its inputs as GitHub's Run workflow form has them. */
function WorkflowCard({ workflow: w, open, onStarted }: { workflow: Workflow; open?: boolean; onStarted: () => void }) {
  const { api } = useAdmin();
  const { act, working } = useAct();
  const [expanded, setExpanded] = useState(!!open);
  const [values, setValues] = useState<Record<string, string>>(() => defaults(w.inputs));
  const canRun = w.canRun && api.isSuperAdmin;

  async function submit(e: FormEvent) {
    e.preventDefault();
    const ran = await act(() => api.runWorkflow(w.id, values), {
      confirm: `Run ${w.name}? The repository is made public while it runs and private again when it's done.`,
      confirmLabel: "Run",
      done: `${w.name} started`,
    });
    if (ran) onStarted();
  }

  return (
    <div className={s.cardFlush}>
      <button className={s.row} onClick={() => setExpanded((x) => !x)}>
        <span className={s.rowMain}>
          <span className={s.rowTitle}>{w.name}</span>
          <span className={s.small}>
            {w.path.replace(".github/workflows/", "")}
            {w.lastRun && ` · last run ${f.ago(w.lastRun.createdUtc)}, ${outcome(w.lastRun).text.toLowerCase()}`}
            {w.typicalSeconds ? ` · usually ${f.seconds(w.typicalSeconds)}` : ""}
          </span>
        </span>
        {w.state !== "active" && <span className={s.badge}>Disabled</span>}
        {!w.canRun && w.state === "active" && <span className={s.badge}>Not run by hand</span>}
        <span className={s.small}>{expanded ? "▾" : "›"}</span>
      </button>
      {expanded && (
        <form className={s.form} onSubmit={submit}>
          {w.inputs.length === 0 && w.canRun && <p className={s.small}>No options: it runs as it is.</p>}
          {w.inputs.map((input) => (
            <InputField key={input.name} input={input} value={values[input.name] ?? ""} onChange={(v) => setValues((x) => ({ ...x, [input.name]: v }))} disabled={!canRun} />
          ))}
          <div className={s.chips}>
            <button className={s.button} disabled={!canRun || working}>
              {working ? "Starting…" : `Run ${w.name}`}
            </button>
            <a className={s.buttonQuiet} href={w.url} target="_blank" rel="noreferrer">
              Runs on GitHub
            </a>
          </div>
          {!api.isSuperAdmin && w.canRun && <p className={s.small}>Only a SuperAdmin can run workflows.</p>}
        </form>
      )}
    </div>
  );
}

function InputField({ input: i, value, onChange, disabled }: { input: WorkflowInput; value: string; onChange: (value: string) => void; disabled: boolean }) {
  if (i.type === "section")
    return (
      <div className={s.formSection}>
        <div>{i.description}</div>
        {i.options[0] && <div className={s.small}>{i.options[0]}</div>}
      </div>
    );
  if (i.type === "boolean")
    return (
      <label className={s.check}>
        <input type="checkbox" checked={value === "true"} onChange={(e) => onChange(e.target.checked ? "true" : "false")} disabled={disabled} />
        {i.description || i.name}
      </label>
    );
  return (
    <label className={s.field}>
      <span className={s.small}>
        {i.description || i.name}
        {i.required && " *"}
      </span>
      {i.type === "choice" ? (
        <select className={s.input} value={value} onChange={(e) => onChange(e.target.value)} disabled={disabled}>
          {i.options.map((o) => (
            <option key={o}>{o}</option>
          ))}
        </select>
      ) : (
        <input
          className={s.input}
          type={i.type === "number" ? "number" : "text"}
          value={value}
          onChange={(e) => onChange(e.target.value)}
          required={i.required}
          disabled={disabled}
        />
      )}
    </label>
  );
}

function defaults(inputs: WorkflowInput[]) {
  const values: Record<string, string> = {};
  for (const i of inputs) {
    if (i.type === "section") continue;
    values[i.name] = i.type === "boolean" ? String(i.default === "true") : (i.default ?? (i.type === "choice" ? (i.options[0] ?? "") : ""));
  }
  return values;
}

/** A run that hasn't finished: how far along it is, its jobs and their steps. */
function RunningCard({ run, reload }: { run: Run; reload: () => void }) {
  const { api } = useAdmin();
  const { act, working } = useAct(reload);
  const now = useNow();
  const started = run.startedUtc ?? run.createdUtc;
  const elapsed = Math.max(0, (now - Date.parse(started)) / 1000);
  const p = run.progress;
  // By time when the workflow usually takes about the same, else by jobs and steps done.
  const byTime = run.typicalSeconds ? Math.min(0.97, elapsed / run.typicalSeconds) : null;
  const fraction = run.status === "in_progress" ? Math.max(byTime ?? 0, p?.fraction ?? 0) : 0;
  const left = run.typicalSeconds ? run.typicalSeconds - elapsed : null;

  return (
    <div className={s.card}>
      <div className={s.runHead}>
        <span className={s.rowMain}>
          <span className={s.rowTitle}>
            {run.name} <span className={s.small}>#{run.runNumber}{run.attempt > 1 ? ` · attempt ${run.attempt}` : ""}</span>
          </span>
          <span className={s.small}>
            {run.title} · {words(run.event)}
            {run.actor && ` by ${run.actor}`} · started {f.ago(started)}
          </span>
        </span>
        <RunBadge run={run} />
        <a className={s.buttonQuiet} style={smallButton} href={run.url} target="_blank" rel="noreferrer">
          GitHub
        </a>
        {api.isSuperAdmin && (
          <button
            className={s.buttonQuiet}
            style={smallButton}
            disabled={working}
            onClick={() => act(() => api.cancelRun(run.id), {
                confirm: `Cancel ${run.name} #${run.runNumber}? Jobs still going stop where they are.`,
                confirmLabel: "Cancel run",
                danger: true,
                done: "Cancelling",
              })}
          >
            Cancel
          </button>
        )}
      </div>
      <div className={s.progress} role="progressbar" aria-valuenow={Math.round(fraction * 100)} aria-valuemin={0} aria-valuemax={100}>
        <div className={run.status === "in_progress" ? s.progressBar : s.progressWaiting} style={{ width: `${Math.max(3, fraction * 100)}%` }} />
      </div>
      <div className={s.legend}>
        <span>{Math.round(fraction * 100)}%</span>
        <span>{f.clock(elapsed)} elapsed</span>
        {left != null && <span>{left > 0 ? `about ${f.seconds(left)} left` : "taking longer than usual"}</span>}
        {p && p.jobsTotal > 0 && (
          <span>
            jobs {p.jobsDone}/{p.jobsTotal} · steps {p.stepsDone}/{p.stepsTotal}
          </span>
        )}
        {p?.current && <span className={s.small}>now: {p.current}</span>}
      </div>
      {run.jobs && <Jobs jobs={run.jobs} now={now} />}
    </div>
  );
}

function Jobs({ jobs, now }: { jobs: Job[]; now: number }) {
  return (
    <div className={s.jobs}>
      {jobs.map((job) => {
        const done = job.steps.filter((x) => x.status === "completed").length;
        const step = job.steps.find((x) => x.status === "in_progress");
        const took = job.startedUtc ? ((job.completedUtc ? Date.parse(job.completedUtc) : now) - Date.parse(job.startedUtc)) / 1000 : null;
        return (
          <a key={job.id} className={s.job} href={job.url} target="_blank" rel="noreferrer">
            <span className={job.status === "in_progress" ? s.jobIconRunning : s.jobIcon}>{icon(job.status, job.conclusion)}</span>
            <span className={s.rowMain}>
              <span className={s.rowTitle}>{job.name}</span>
              <span className={s.small}>
                {job.status === "in_progress" && step ? `${step.name} · ` : ""}
                {job.steps.length > 0 && `step ${Math.min(done + (step ? 1 : 0), job.steps.length)} of ${job.steps.length}`}
                {took != null && took >= 0 && ` · ${f.clock(took)}`}
                {job.status !== "in_progress" && job.status !== "completed" && "waiting"}
              </span>
            </span>
            {job.status === "in_progress" && job.steps.length > 0 && (
              <span className={s.miniProgress}>
                <span style={{ width: `${(done / job.steps.length) * 100}%` }} />
              </span>
            )}
          </a>
        );
      })}
    </div>
  );
}

function RecentRun({ run, onStarted }: { run: Run; onStarted: () => void }) {
  const { api } = useAdmin();
  const { act, working } = useAct();
  const [open, setOpen] = useState(false);
  const [detail, setDetail] = useState<Run | null>(null);
  const took = run.startedUtc ? (Date.parse(run.updatedUtc) - Date.parse(run.startedUtc)) / 1000 : null;
  const failed = run.conclusion === "failure" || run.conclusion === "timed_out" || run.conclusion === "cancelled";

  useEffect(() => {
    if (open && !detail) api.run(run.id).then(setDetail, () => setOpen(false));
  }, [open, detail, api, run.id]);

  return (
    <>
      <div className={s.runRow}>
        <button className={s.rowButton} onClick={() => setOpen((x) => !x)}>
          <span className={s.rowTitle}>
            {run.name} <span className={s.small}>#{run.runNumber}</span>
          </span>
          <span className={s.small}>
            {run.title} · {words(run.event)}
            {run.actor && ` by ${run.actor}`} · {f.ago(run.createdUtc)}
            {took != null && took > 0 && ` · took ${f.seconds(took)}`}
          </span>
        </button>
        <RunBadge run={run} />
        {api.isSuperAdmin && failed && (
          <button
            className={s.buttonQuiet}
            style={smallButton}
            disabled={working}
            onClick={async () => {
              const ran = await act(() => api.rerun(run.id), {
                confirm: `Run ${run.name} #${run.runNumber} again${run.conclusion === "cancelled" ? "" : " (its failed jobs)"}? The repository is made public while it runs.`,
                confirmLabel: "Re-run",
                done: "Started again",
              });
              if (ran) onStarted();
            }}
          >
            Re-run
          </button>
        )}
        <a className={s.buttonQuiet} style={smallButton} href={run.url} target="_blank" rel="noreferrer">
          GitHub
        </a>
      </div>
      {open && (
        <div style={{ padding: "0 18px 12px" }}>
          {detail?.jobs ? <Jobs jobs={detail.jobs} now={Date.parse(run.updatedUtc)} /> : <p className={s.small}>Loading jobs…</p>}
          {detail && (
            <Info
              rows={[
                ["Commit", <a key="c" href={`${run.url.split("/actions/")[0]}/commit/${run.sha}`} target="_blank" rel="noreferrer">{run.sha.slice(0, 7)}</a>],
                ["Branch", run.branch],
                ["Started", f.dateTime(run.startedUtc ?? run.createdUtc)],
                ["Finished", f.dateTime(run.updatedUtc)],
              ]}
            />
          )}
        </div>
      )}
    </>
  );
}

function RunBadge({ run }: { run: Run }) {
  const o = outcome(run);
  return <span className={o.className}>{o.text}</span>;
}

function outcome(run: Run): { text: string; className: string } {
  if (run.status === "in_progress") return { text: "Running", className: s.badgeAccent };
  if (run.status === "waiting") return { text: "Waiting for approval", className: s.badgeWarning };
  if (run.status !== "completed") return { text: "Queued", className: s.badge };
  switch (run.conclusion) {
    case "success":
      return { text: "Succeeded", className: s.badgeSuccess };
    case "failure":
    case "timed_out":
    case "startup_failure":
      return { text: "Failed", className: s.badgeDanger };
    case "cancelled":
      return { text: "Cancelled", className: s.badge };
    case "skipped":
      return { text: "Skipped", className: s.badge };
    default:
      return { text: words(run.conclusion ?? "done"), className: s.badge };
  }
}

function icon(status: string, conclusion?: string | null) {
  if (status === "in_progress") return "●";
  if (status !== "completed") return "○";
  if (conclusion === "success") return "✓";
  if (conclusion === "skipped") return "–";
  if (conclusion === "cancelled") return "⊘";
  return "✕";
}

const words = (value: string) => f.words(value.replace(/_/g, " "));

/** A workflow's form starts over when its options change (the file was edited), so it never sends ones it lost. */
const formKey = (w: Workflow) => `${w.id}:${w.inputs.map((i) => i.name).join(",")}`;

const smallButton = { padding: "6px 12px", fontSize: 13 };

/** The time now, every second, for the elapsed clocks. */
function useNow() {
  const [now, setNow] = useState(() => Date.now());
  useEffect(() => {
    const timer = setInterval(() => setNow(Date.now()), 1000);
    return () => clearInterval(timer);
  }, []);
  return now;
}
