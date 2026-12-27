// The website's side of the StudyJit API (StudyJit.Api). The API's address is baked in at build time
// (NEXT_PUBLIC_API_URL), and the API must allow this site's origin (Cors__AllowedOrigins).
//
// Signing in gives a short-lived access token (kept for the tab, so a reload doesn't have to renew it first) and a refresh token (kept in localStorage, so the
// session survives a reload). apiFetch adds the access token to each call and renews it when it runs out.

export const apiUrl = (process.env.NEXT_PUBLIC_API_URL || "").replace(/\/+$/, "");

type AuthResponse = {
  userId: string;
  email: string;
  name: string;
  accessToken: string;
  accessTokenExpiresAt: string;
  refreshToken: string;
};

type Session = {
  userId: string;
  email: string;
  name: string;
  refreshToken: string;
  accessToken?: string;
  accessTokenExpiresAt?: number;
};

const storageKey = "studyjit.session";
const accessKey = "studyjit.access";
let session: Session | null = null;
let loaded = false;
// This browser wouldn't store the session, so the one in memory is the only one.
let unsaved = false;
let refreshing: Promise<string | null> | null = null;

/** The saved session as it is now; undefined when storage can't be read (blocked, or damaged). */
function saved(): Session | null | undefined {
  try {
    const text = localStorage.getItem(storageKey);
    return text ? (JSON.parse(text) as Session) : null;
  } catch {
    return undefined;
  }
}

/** The tab's access token from before a reload, if it's still this session's. */
function withAccess(s: Session | null): Session | null {
  if (!s) return null;
  try {
    const kept = JSON.parse(sessionStorage.getItem(accessKey) ?? "null") as Session | null;
    return kept?.refreshToken === s.refreshToken ? { ...s, accessToken: kept.accessToken, accessTokenExpiresAt: kept.accessTokenExpiresAt } : s;
  } catch {
    return s;
  }
}

function current(): Session | null {
  if (!loaded && typeof window !== "undefined") {
    loaded = true;
    if (!unsaved) session = withAccess(saved() ?? null);
    // Every open tab shares the one session: another one renewed it (the refresh token here no longer works), signed in
    // or signed out.
    window.addEventListener("storage", (e) => {
      if (e.key === storageKey || e.key === null) adopt();
    });
  }
  return session;
}

/** Takes on the saved session where another tab changed it. */
function adopt() {
  if (unsaved) return;
  const now = saved();
  if (now !== undefined && now?.refreshToken !== session?.refreshToken) session = now;
}

function save(next: Session | null) {
  session = next;
  unsaved = false;
  try {
    if (next) {
      const { userId, email, name, refreshToken } = next;
      localStorage.setItem(storageKey, JSON.stringify({ userId, email, name, refreshToken }));
    } else localStorage.removeItem(storageKey);
  } catch {
    // Storage blocked (private window): the session lasts until the tab closes.
    unsaved = true;
  }
  try {
    if (next?.accessToken) {
      const { refreshToken, accessToken, accessTokenExpiresAt } = next;
      sessionStorage.setItem(accessKey, JSON.stringify({ refreshToken, accessToken, accessTokenExpiresAt }));
    } else sessionStorage.removeItem(accessKey);
  } catch {
    // It's renewed after a reload instead.
  }
}

function set(auth: AuthResponse) {
  keepPaused(null);
  setNotice(null);
  save({
    userId: auth.userId,
    email: auth.email,
    name: auth.name,
    refreshToken: auth.refreshToken,
    accessToken: auth.accessToken,
    accessTokenExpiresAt: Date.parse(auth.accessTokenExpiresAt),
  });
}

/** The signed-in user's name, for greetings. */
export const userName = () => current()?.name ?? "";

/** The signed-in user's id; empty when signed out. */
export const userId = () => current()?.userId ?? "";

/** True when there's a saved session (it may still turn out to have expired). */
export const isSignedIn = () => current() !== null;

async function post(path: string, body: unknown) {
  return fetch(`${apiUrl}${path}`, {
    method: "POST",
    headers: { "Content-Type": "application/json" },
    body: JSON.stringify(body),
  });
}

/**
 * The password was right, but the account was paused for not being used: the code emailed to it, with this ticket, opens
 * it again (reactivate). The API's account_deactivated answer.
 */
export type PausedAccount = {
  ticket: string;
  /** Where the code went, masked ("j***@example.com"). */
  email: string;
  /** The days without use; none when an admin paused it. */
  days?: number;
  codeSent: boolean;
  /** When the ticket runs out, and when another code can be asked for (milliseconds since 1970). */
  expiresAt: number;
  resendAt: number;
};

export class AccountPausedError extends Error {
  constructor(public paused: PausedAccount) {
    super(pausedText(paused.days));
  }
}

/** A reactivation that was refused, by the API's code ("reactivation_ticket_invalid"). */
export class ReactivationError extends Error {
  constructor(
    message: string,
    public code?: string,
    /** Seconds until another code can be asked for, when the API said. */
    public retryAfter?: number,
  ) {
    super(message);
  }
}

export const pausedText = (days?: number) =>
  days ? `Your account was paused because it wasn't used for ${days} days.` : "Your account is paused.";

const pausedKey = "studyjit.paused";
const noticeKey = "studyjit.notice";

/** Kept for the tab, so a reload while the email is on its way comes back to the code. */
export function keepPaused(paused: PausedAccount | null) {
  try {
    if (paused) sessionStorage.setItem(pausedKey, JSON.stringify(paused));
    else sessionStorage.removeItem(pausedKey);
  } catch {
    // Storage blocked: a reload only means signing in again.
  }
}

/** The one kept, while its ticket still works. */
export function keptPaused(): PausedAccount | null {
  try {
    const paused = JSON.parse(sessionStorage.getItem(pausedKey) ?? "null") as PausedAccount | null;
    if (paused?.ticket && paused.expiresAt > Date.now()) return paused;
  } catch {
    // As if there were none.
  }
  keepPaused(null);
  return null;
}

/** Why the last session ended, when it's because the account was paused; until the next sign-in. */
export function sessionNotice(): string | null {
  try {
    return sessionStorage.getItem(noticeKey);
  } catch {
    return null;
  }
}

function setNotice(text: string | null) {
  try {
    if (text) sessionStorage.setItem(noticeKey, text);
    else sessionStorage.removeItem(noticeKey);
  } catch {
    // Only a line on the sign-in page.
  }
}

/** The API's message for a refused request, safe to show. */
async function errorOf(response: Response, fallback: string) {
  try {
    const body = await response.json();
    return (body?.error as string) || (body?.title as string) || fallback;
  } catch {
    return response.status === 429 ? "Too many attempts. Please wait a minute and try again." : fallback;
  }
}

/** Whether anyone may register; an admin can turn sign-up off. Assumes open if the API can't be reached. */
export async function signUpEnabled(): Promise<boolean> {
  try {
    const response = await fetch(`${apiUrl}/api/auth/options`);
    return response.ok ? ((await response.json()) as { signUpEnabled: boolean }).signUpEnabled : true;
  } catch {
    return true;
  }
}

export async function signIn(email: string, password: string) {
  const response = await post("/api/auth/login", { email, password });
  if (!response.ok) {
    const body = response.status === 403 ? await response.clone().json().catch(() => null) : null;
    if (body?.code === "account_deactivated" && body.ticket) {
      const paused: PausedAccount = {
        ticket: body.ticket,
        email: body.email ?? "your email",
        days: body.inactiveDays ?? undefined,
        codeSent: body.codeSent !== false,
        expiresAt: Date.parse(body.ticketExpiresAt) || Date.now() + 30 * 60_000,
        resendAt: Date.now() + (body.retryAfter ?? 0) * 1000,
      };
      keepPaused(paused);
      throw new AccountPausedError(paused);
    }
    throw new Error(await errorOf(response, "Invalid email or password"));
  }
  set((await response.json()) as AuthResponse);
}

async function reactivationError(response: Response, fallback: string) {
  const body = await response.clone().json().catch(() => null);
  return new ReactivationError(await errorOf(response, fallback), body?.code, Number(response.headers.get("Retry-After")) || undefined);
}

/** Opens a paused account again with its ticket (AccountPausedError) and the emailed code, and signs in. */
export async function reactivate(ticket: string, code: string) {
  const response = await post("/api/auth/reactivate", { ticket, code });
  if (!response.ok) throw await reactivationError(response, "Couldn't open the account");
  set((await response.json()) as AuthResponse);
}

/** Emails another code for a paused account. */
export async function sendReactivationCode(ticket: string) {
  const response = await post("/api/auth/reactivate/send", { ticket });
  if (!response.ok) throw await reactivationError(response, "Couldn't send the code");
}

export async function register(name: string, email: string, password: string) {
  const response = await post("/api/auth/register", { name, email, password });
  if (!response.ok) throw new Error(await errorOf(response, "Registration failed"));
  set((await response.json()) as AuthResponse);
}

/** Emails a code to reset the password with; the answer is the same whether or not the email has an account. */
export async function forgotPassword(email: string) {
  const response = await post("/api/auth/password/forgot", { email });
  if (!response.ok) throw new Error(await errorOf(response, "Couldn't send the code"));
}

/** Sets a new password with the emailed code, and signs in. */
export async function resetPassword(email: string, code: string, newPassword: string) {
  const response = await post("/api/auth/password/reset", { email, code, newPassword });
  if (!response.ok) throw new Error(await errorOf(response, "Couldn't reset the password"));
  set((await response.json()) as AuthResponse);
}

/** Changing the password signs out every session and answers with a new one for this browser: kept here. */
export function keepSession(auth: AuthResponse | null | undefined) {
  if (auth?.refreshToken) set(auth);
}

export async function signOut() {
  const s = current();
  save(null);
  if (s) {
    try {
      await post("/api/auth/logout", { refreshToken: s.refreshToken });
    } catch {
      // Best effort: the session is gone here either way.
    }
  }
}

/** Sends the user to the sign-in page, e.g. once the session can't be renewed. */
function expire() {
  save(null);
  if (typeof window !== "undefined" && window.location.pathname !== "/login") window.location.href = "/login";
}

async function accessToken(forceRefresh: boolean): Promise<string | null> {
  const s = current();
  if (!s) return null;
  if (!forceRefresh && s.accessToken && (s.accessTokenExpiresAt ?? 0) > Date.now() + 30_000) return s.accessToken;
  // One refresh at a time, over every open tab: a refresh token works once, and using one again ends the session.
  refreshing ??= (async () => {
    try {
      return await (navigator.locks ? navigator.locks.request("studyjit.refresh", renew) : renew());
    } finally {
      refreshing = null;
    }
  })();
  return refreshing;
}

async function renew(): Promise<string | null> {
  // Another tab may have renewed it (or signed out) while this one waited.
  adopt();
  const s = session;
  if (!s) return null;
  const response = await post("/api/auth/refresh", { refreshToken: s.refreshToken });
  if (!response.ok) {
    if (response.status === 401 || response.status === 400) {
      const body = await response.json().catch(() => null);
      if (body?.code === "account_deactivated") setNotice(`${pausedText(body.inactiveDays)} Everything is still there. Log in to open it again.`);
      expire();
    }
    return null;
  }
  const auth = (await response.json()) as AuthResponse;
  set(auth);
  return auth.accessToken;
}

/**
 * fetch() for the API: path is the API path ("/api/items/files"), and the signed-in user's access token goes with it.
 * A rejected token is renewed once and the call retried; if the session can't be renewed, it's off to sign-in.
 */
export async function apiFetch(path: string, init: RequestInit = {}): Promise<Response> {
  const request = (token: string | null) => {
    const headers = new Headers(init.headers);
    if (token) headers.set("Authorization", `Bearer ${token}`);
    return fetch(`${apiUrl}${path}`, { ...init, headers });
  };
  let response = await request(await accessToken(false));
  if (response.status === 401 && current()) {
    const token = await accessToken(true);
    if (!token) return response;
    response = await request(token);
    if (response.status === 401) expire();
  }
  return response;
}
