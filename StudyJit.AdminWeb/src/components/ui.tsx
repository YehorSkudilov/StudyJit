"use client";

// The kit's widgets (AppSkeleton/Web/admin/ui.tsx, in src/kit), with useAdmin typed for StudyJit's own client, and the
// badges and rows StudyJit's screens use.

import { useAdmin as useKitAdmin } from "@/kit";
import type { AdminApi, UserRow } from "@/lib/api";
import * as f from "@/lib/format";
import s from "@/kit/admin.module.css";

export { Ago, Bars, Chips, Empty, Head, Info, Section, smallButton, Status, Tiles, useAct, useEvery, useLoad } from "@/kit";
export type Admin = import("@/kit").Admin<AdminApi>;

/** The screen's admin, with StudyJit's own calls. */
export const useAdmin = () => useKitAdmin<AdminApi>();

/** The user's labels: roles, disabled, deactivated or locked out, unverified, Pro. */
export function Badges({ user }: { user: UserRow }) {
  const badges: [string, string][] = [];
  for (const role of user.roles ?? []) badges.push([role, s.badgeAccent]);
  if (user.status === "Disabled") badges.push(["Disabled", s.badgeDanger]);
  else if (user.status === "Deactivated") badges.push(["Deactivated", s.badgeWarning]);
  else if (user.status === "Locked") badges.push(["Locked out", s.badgeWarning]);
  if (!user.emailVerified) badges.push(["Unverified", s.badgeWarning]);
  if (user.pro) badges.push(["Pro", s.badgeSuccess]);
  if (badges.length === 0) return null;
  return (
    <div className={s.badges}>
      {badges.map(([text, className]) => (
        <span key={text} className={className}>
          {text}
        </span>
      ))}
    </div>
  );
}

/** A study set's generation status as a badge. */
export function StatusBadge({ status }: { status: string }) {
  const className =
    status === "failed" ? s.badgeDanger : status === "success" ? s.badgeSuccess : status === "queued" || status === "pending" ? s.badgeWarning : s.badge;
  return <span className={className}>{f.status(status)}</span>;
}

/** A row that runs an admin action. */
export function ActionRow({ title, detail, danger, disabled, onClick }: { title: string; detail: string; danger?: boolean; disabled?: boolean; onClick: () => void }) {
  return (
    <button className={s.row} onClick={onClick} disabled={disabled}>
      <span className={s.rowMain}>
        <span className={`${s.rowTitle} ${danger ? s.rowDanger : ""}`}>{title}</span>
        <span className={s.small}>{detail}</span>
      </span>
      <span className={s.small}>›</span>
    </button>
  );
}
