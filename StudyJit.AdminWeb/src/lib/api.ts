// The web admin's side of the API's api/admin endpoints. Signing in, the session and the shared screens' calls (logs,
// stats, deployments, bugs, access, settings) are the kit's (AppSkeleton/Web/admin, src/kit); this adds StudyJit's own.
// Accounts sign in with email and password, as in Gym Book (the kit's identityAuth); an account gets in once it has a
// role and a verified email, which the first SuperAdmins get from the API's Admin__BootstrapEmails. The API checks every
// permission; the page only follows the same rules so it doesn't offer what would be refused. The API's address is baked
// in at build time (NEXT_PUBLIC_API_URL), and the API must allow this site's origin (Cors__AllowedOrigins).

import { AdminClient, identityAuth } from "@/kit";

export { AdminRole, ApiError, ProForever, SessionExpiredError, SuperAdminRole, isForever, type Session } from "@/kit";

// "api.example.com" without https:// would be taken as a path on this site (and 404), so it's added when missing.
const rawApiUrl = (process.env.NEXT_PUBLIC_API_URL || "").trim().replace(/\/+$/, "");
export const apiUrl = rawApiUrl && !/^https?:\/\//i.test(rawApiUrl) ? `https://${rawApiUrl}` : rawApiUrl;

export type UserRow = {
  id: string;
  email: string;
  name: string;
  createdAt: string;
  /** Their web admin roles (empty for everyone else). */
  roles: string[];
  status: string;
  emailVerified: boolean;
  quizzes: number;
  files: number;
  storageBytes: number;
  /** Has StudyJit Pro: bought or given. */
  pro: boolean;
  /** Pro an admin gave, until then (ProForever: for good); null for none. */
  proGrantedUntil: string | null;
  /** The last sign-in, session renewal or signed-in request, on any device; null for none yet. */
  lastUsedAt?: string | null;
  /** Deactivated for not being used (or by an admin) since then. */
  deactivatedAt?: string | null;
  deactivatedDays?: number | null;
  /** Never deactivated for not being used. */
  keepActive?: boolean;
};

export type DayCount = { date: string; count: number };

export type DashboardResponse = {
  totalUsers: number;
  newUsers7d: number;
  newUsers30d: number;
  disabledUsers: number;
  deactivatedUsers: number;
  admins: number;
  proMembers: number;
  quizzesTotal: number;
  quizzesGenerated: number;
  questionsTotal: number;
  filesTotal: number;
  storageBytes: number;
  queued: number;
  generating: number;
  failed: number;
  signupsByDay: DayCount[];
  quizzesByDay: DayCount[];
  recentUsers: UserRow[];
};

export type QuizRow = {
  id: number;
  name: string;
  userId: string;
  userEmail: string;
  status: string;
  queueNumber?: number | null;
  numQuestions: number;
  questions: number;
  lastScore?: number | null;
  files: number;
  createdAt: string;
};

export type FileRow = { id: number; name: string; size: number; mimeType?: string | null; uploadedAt: string };

export type UserDetail = { user: UserRow; bio?: string | null; activeSessions: number; quizzes: QuizRow[]; files: FileRow[] };

export type GenerationResponse = { openAiConfigured: boolean; running: QuizRow[]; queued: QuizRow[]; recentFailed: QuizRow[] };

export type CreateUserInput = { email: string; name: string; password: string };

export class AdminApi extends AdminClient {
  constructor() {
    super({
      appName: "StudyJit",
      apiUrl,
      adminPath: "api/admin",
      storageKey: "studyjit.admin",
      // Create account asks for an email, a password and a name (StudyJit's accounts have a name, not a username).
      auth: { ...identityAuth(apiUrl), usernames: true, usernamePlaceholder: "Your name" },
      // Roles with permissions (GET api/admin/me), given on the Access screen.
      permissions: true,
      // This site's own errors go to the API's error reports (the Bugs screen's "Admin web"), as the app's crashes do.
      errorsPath: "api/errors",
    });
  }

  dashboard = () => this.get<DashboardResponse>(this.admin("dashboard"));

  users(q: string, filter: string | null) {
    const params = new URLSearchParams();
    if (q.trim()) params.set("q", q.trim());
    if (filter) params.set("filter", filter);
    return this.get<UserRow[]>(this.admin(`users?${params}`));
  }

  user = (id: string) => this.get<UserDetail>(this.admin(`users/${encodeURIComponent(id)}`));
  createUser = (input: CreateUserInput) => this.send<UserRow>("POST", this.admin("users"), input);
  setDisabled = (id: string, disabled: boolean) => this.send("POST", this.admin(`users/${encodeURIComponent(id)}/disabled`), { disabled });
  signOutEverywhere = (id: string) => this.send("POST", this.admin(`users/${encodeURIComponent(id)}/sign-out`));
  /** Pro until <paramref name="until"/> (ProForever: for good); null takes it back. */
  setPro = (id: string, until: string | null) => this.send("POST", this.admin(`users/${encodeURIComponent(id)}/pro`), { until });
  deleteUser = (id: string) => this.send("DELETE", this.admin(`users/${encodeURIComponent(id)}`));

  generation = () => this.get<GenerationResponse>(this.admin("generation"));
  retryQuiz = (id: number) => this.send("POST", this.admin(`quizzes/${id}/retry`));
}
