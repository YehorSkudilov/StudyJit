"use client";

import { ProForever, SuperAdminRole, isForever, type UserDetail } from "@/lib/api";
import * as f from "@/lib/format";
import { AccountPauseActions, AccountPauseCallout } from "@/kit";
import { ActionRow, Badges, Info, Status, StatusBadge, Tiles, useAct, useAdmin, useLoad } from "./ui";
import s from "@/kit/admin.module.css";

/**
 * One account: who it is, its study sets and files, its Pro, and what an admin can do about it. The API has the final say
 * on every action (nobody acts on their own account; only a SuperAdmin acts on another SuperAdmin; each action needs its
 * permission); the buttons follow the same rules so they don't offer what would be refused. Roles are given on Access.
 */
export function UserDetailScreen({ id }: { id: string }) {
  const { api } = useAdmin();
  const { data: d, error, busy, reload } = useLoad(() => api.user(id), id);

  return (
    <div className={s.stack}>
      <a href="#/users" className={s.small}>
        ← Users
      </a>
      <Status busy={busy && !d} error={error} onRetry={reload} />
      {d && <Detail d={d} reload={reload} />}
    </div>
  );
}

function Detail({ d, reload }: { d: UserDetail; reload: () => void }) {
  const { api, toast, go } = useAdmin();
  const { act, working } = useAct(reload);
  const u = d.user;
  const isSelf = u.id === api.session?.userId;
  const canAct = !isSelf && (!u.roles.includes(SuperAdminRole) || api.isSuperAdmin);
  const canManage = canAct && api.can("users.manage");
  const canDelete = canAct && api.can("users.delete");
  const canPro = api.can("users.pro");
  const note = isSelf ? "This is your account." : !canAct ? "Only a SuperAdmin can change a SuperAdmin's account." : null;
  const disabled = u.status === "Disabled";

  async function copy(text: string, what: string) {
    try {
      await navigator.clipboard.writeText(text);
      toast(`${what} copied`);
    } catch {
      window.prompt(`Copy the ${what.toLowerCase()}:`, text);
    }
  }

  async function givePro() {
    const typed = window.prompt(`Give ${u.email} StudyJit Pro for how many days? Leave it empty for good.`, "30");
    if (typed == null) return;
    const days = typed.trim() === "" ? null : Number(typed.trim());
    if (days != null && !(Number.isInteger(days) && days > 0 && days <= 3650)) return window.alert("A whole number of days, 1 to 3650, or empty for good.");
    const until = days == null ? ProForever : new Date(Date.now() + days * 86_400_000).toISOString();
    await act(() => api.setPro(u.id, until), { done: days == null ? "Pro given for good" : `Pro given for ${days} days` });
  }

  async function remove() {
    const typed = window.prompt(
      `This permanently deletes ${u.email} and all of its study sets and files. It can't be undone.\n\nType the email to confirm.`,
    );
    if (typed == null) return;
    if (typed.trim().toLowerCase() !== u.email.toLowerCase()) return window.alert("Not deleted: the email didn't match.");
    if (await act(() => api.deleteUser(u.id))) go("#/users");
  }

  return (
    <>
      <div className={s.head}>
        <div style={{ display: "flex", gap: 14, alignItems: "center", minWidth: 0 }}>
          <span className={s.avatarLarge}>{f.initials(u.name, u.email)}</span>
          <div style={{ minWidth: 0 }}>
            <h1 className={s.title} style={{ overflowWrap: "anywhere" }}>
              {u.name || u.email}
            </h1>
            <p className={s.caption}>Joined {f.date(u.createdAt)}</p>
          </div>
        </div>
        <div className={s.headActions}>
          <a className={s.buttonQuiet} href={`mailto:${u.email}`}>
            Email
          </a>
          <button className={s.buttonQuiet} onClick={() => copy(u.email, "Email")}>
            Copy email
          </button>
          <button className={s.buttonQuiet} onClick={reload}>
            Refresh
          </button>
        </div>
      </div>
      <Badges user={u} />
      <AccountPauseCallout user={u} reload={reload} canAct={canManage} />

      <h2 className={s.section}>Actions</h2>
      {note && (
        <div className={s.card}>
          <p className={s.caption}>{note}</p>
        </div>
      )}
      {(canManage || canDelete) && (
        <div className={s.cardFlush}>
          {canManage && (
            <>
              <ActionRow
                title={disabled ? "Enable account" : "Disable account"}
                detail={disabled ? "Lets them sign in again" : "Signs them out and keeps them out"}
                danger={!disabled}
                disabled={working}
                onClick={() =>
                  act(() => api.setDisabled(u.id, !disabled), {
                    confirm: disabled ? undefined : `${u.email} is signed out everywhere and can't sign in until it's enabled again.`,
                  })
                }
              />
              <ActionRow
                title="Sign out everywhere"
                detail={`Ends all ${f.number(d.activeSessions)} sessions`}
                disabled={working}
                onClick={() =>
                  act(() => api.signOutEverywhere(u.id), {
                    confirm: `Every device signed in as ${u.email} is signed out within a few minutes.`,
                    done: "Signed out everywhere",
                  })
                }
              />
            </>
          )}
          {api.can("access.manage") && !isSelf && (
            <ActionRow title="Admin roles" detail={u.roles.length ? u.roles.join(" + ") : "None: a regular user"} disabled={working} onClick={() => go("#/access")} />
          )}
          {canDelete && <ActionRow title="Delete account" detail="Removes it, its study sets and its files for good" danger disabled={working} onClick={remove} />}
        </div>
      )}

      {canManage && u.roles.length === 0 && (
        <>
          <h2 className={s.section}>When it isn&apos;t used</h2>
          <div className={s.cardFlush}>
            <AccountPauseActions user={u} reload={reload} />
          </div>
        </>
      )}

      <h2 className={s.section}>StudyJit Pro</h2>
      <div className={s.cardFlush}>
        <div className={s.row}>
          <span className={s.rowMain}>
            <span className={s.rowTitle}>{u.pro ? "Has Pro" : "No Pro"}</span>
            <span className={s.small}>
              {u.proGrantedUntil
                ? isForever(u.proGrantedUntil)
                  ? "Given by an admin, for good"
                  : `Given by an admin, until ${f.date(u.proGrantedUntil)}`
                : u.pro
                  ? "Bought in a store (cancelled in the store)"
                  : "Free, with the free AI generations and ads"}
            </span>
          </span>
        </div>
        {canPro && (
          <>
            <ActionRow title={u.proGrantedUntil ? "Change the Pro given" : "Give Pro"} detail="For a number of days, or for good" disabled={working} onClick={givePro} />
            {u.proGrantedUntil && (
              <ActionRow
                title="Take the Pro given back"
                detail="A store subscription stays"
                danger
                disabled={working}
                onClick={() => act(() => api.setPro(u.id, null), { confirm: `Take back the Pro given to ${u.email}?`, done: "Pro taken back" })}
              />
            )}
          </>
        )}
      </div>

      <h2 className={s.section}>Account</h2>
      <div className={s.card}>
        <Info
          rows={[
            ["Joined", f.dateTime(u.createdAt)],
            ["Status", u.status],
            ["Last used", u.lastUsedAt ? f.dateTime(u.lastUsedAt) : "Never"],
            ...(u.deactivatedAt ? ([["Deactivated", f.dateTime(u.deactivatedAt)]] as [string, string][]) : []),
            ...(u.keepActive ? ([["When not used", "Never deactivated"]] as [string, string][]) : []),
            ["Email", u.email],
            ["Signed-in devices", f.number(d.activeSessions)],
            ["Email verified", u.emailVerified ? "Yes" : "No"],
            ["Admin roles", u.roles.length ? u.roles.join(" + ") : "None"],
            ["Bio", d.bio || "—"],
            [
              "User ID",
              <button key="id" className={s.chip} onClick={() => copy(u.id, "User ID")} style={{ fontSize: 12 }}>
                {u.id}
              </button>,
            ],
          ]}
        />
      </div>

      <Tiles
        tiles={[
          { label: "Study sets", value: f.number(u.quizzes) },
          { label: "Files", value: f.number(u.files) },
          { label: "Storage", value: f.bytes(u.storageBytes) },
        ]}
      />

      <h2 className={s.section}>Study sets</h2>
      <div className={s.cardFlush}>
        {d.quizzes.length === 0 && <p className={`${s.caption} ${s.row}`}>No study sets yet.</p>}
        {d.quizzes.map((q) => (
          <div key={q.id} className={s.row}>
            <span className={s.rowMain}>
              <span className={s.rowTitle}>{q.name}</span>
              <span className={s.small}>
                {q.questions} of {q.numQuestions} questions · {q.files} files
                {q.lastScore != null ? ` · last score ${q.lastScore}%` : ""} · created {f.date(q.createdAt)}
              </span>
            </span>
            <StatusBadge status={q.status} />
          </div>
        ))}
      </div>

      <h2 className={s.section}>Files</h2>
      <div className={s.cardFlush}>
        {d.files.length === 0 && <p className={`${s.caption} ${s.row}`}>No files yet.</p>}
        {d.files.map((file) => (
          <div key={file.id} className={s.row}>
            <span className={s.rowMain}>
              <span className={s.rowTitle}>{file.name}</span>
              <span className={s.small}>
                {f.bytes(file.size)} · uploaded {f.dateTime(file.uploadedAt)}
              </span>
            </span>
          </div>
        ))}
      </div>
    </>
  );
}
