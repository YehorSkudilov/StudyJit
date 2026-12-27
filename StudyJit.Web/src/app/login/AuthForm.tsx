"use client";

import { useEffect, useState } from "react";
import { useRouter } from "next/navigation";
import {
  AccountPausedError,
  forgotPassword,
  keepPaused,
  keptPaused,
  pausedText,
  reactivate,
  ReactivationError,
  register,
  resetPassword,
  sendReactivationCode,
  sessionNotice,
  signIn,
  signUpEnabled,
  type PausedAccount,
} from "@/lib/api";
import Image from "next/image";
import Link from "next/link";
import { AnimatePresence, motion } from "framer-motion";
import { AlertCircle, KeyRound, Loader2, Lock, Mail, User } from "lucide-react";
import Logo from "@/components/ui/Logo";

export default function AuthForm() {
  const [mode, setMode] = useState<"login" | "register" | "forgot" | "reset" | "paused">("login");
  // "paused": the password was right, but the account was paused for not being used; the emailed code opens it again.
  const [paused, setPaused] = useState<PausedAccount | null>(null);
  const [notice, setNotice] = useState<string | null>(null);
  const [resendIn, setResendIn] = useState(0);
  const isRegister = mode === "register";
  const newPassword = mode === "register" || mode === "reset";
  const [code, setCode] = useState("");
  const [name, setName] = useState("");
  const [email, setEmail] = useState("");
  const [password, setPassword] = useState("");
  const [confirmPassword, setConfirmPassword] = useState("");
  const [error, setError] = useState<string | null>(null);
  const [canRegister, setCanRegister] = useState(true);
  const [busy, setBusy] = useState(false);
  const router = useRouter();

  // An admin can close sign-up; then accounts are only made from the admin site.
  useEffect(() => {
    signUpEnabled().then((enabled) => {
      setCanRegister(enabled);
      if (!enabled) setMode((m) => (m === "register" ? "login" : m));
    });
  }, []);

  // Back to the emailed code after a reload in the middle of it; or why the last session ended.
  useEffect(() => {
    const kept = keptPaused();
    // eslint-disable-next-line react-hooks/set-state-in-effect -- only the browser knows, once the page is up
    if (kept) showPaused(kept);
    else setNotice(sessionNotice());
  }, []);

  // Counts down to when another code can be asked for.
  const resendAt = paused?.resendAt ?? 0;
  useEffect(() => {
    const tick = () => setResendIn(Math.max(0, Math.ceil((resendAt - Date.now()) / 1000)));
    tick();
    const timer = setInterval(tick, 500);
    return () => clearInterval(timer);
  }, [resendAt]);

  function showPaused(account: PausedAccount) {
    setPaused(account);
    setNotice(null);
    setPassword("");
    setCode("");
    setMode("paused");
    setError(account.codeSent ? null : "We couldn't send the code just now. Send a new one below.");
  }

  function leavePaused() {
    keepPaused(null);
    setPaused(null);
    setCode("");
    setMode("login");
  }

  function waitToResend(seconds: number, sent: boolean) {
    if (!paused) return;
    const next = { ...paused, codeSent: paused.codeSent || sent, resendAt: Date.now() + seconds * 1000 };
    keepPaused(next);
    setPaused(next);
  }

  function showError(err: unknown) {
    // The ticket ran out: back to logging in, which sends a new code.
    if (err instanceof ReactivationError && err.code === "reactivation_ticket_invalid") leavePaused();
    setError(err instanceof TypeError ? "Couldn't reach the server. Please try again." : (err as Error).message);
  }

  const resend = async () => {
    if (!paused || busy) return;
    setError(null);
    setBusy(true);
    try {
      await sendReactivationCode(paused.ticket);
      waitToResend(60, true);
    } catch (err) {
      if (err instanceof ReactivationError && err.retryAfter) waitToResend(err.retryAfter, false);
      showError(err);
    } finally {
      setBusy(false);
    }
  };

  const handleSubmit = async (e: React.FormEvent) => {
    e.preventDefault();
    setError(null);

    // Basic validation
    if (mode === "paused" ? !code.trim() : !email || (mode !== "forgot" && !password) || (newPassword && !confirmPassword) || (isRegister && !name) || (mode === "reset" && !code)) {
      setError("Please fill out all required fields.");
      return;
    }

    if (newPassword && password.length < 8) {
      setError("Password must be at least 8 characters long.");
      return;
    }

    if (newPassword && password !== confirmPassword) {
      setError("Passwords do not match.");
      return;
    }

    setBusy(true);
    try {
      if (mode === "forgot") {
        await forgotPassword(email.trim());
        setPassword("");
        setConfirmPassword("");
        setCode("");
        setMode("reset");
        setBusy(false);
        return;
      }
      if (mode === "register") await register(name, email, password);
      else if (mode === "paused") await reactivate(paused!.ticket, code.trim());
      else if (mode === "reset") await resetPassword(email.trim(), code.trim(), password);
      else await signIn(email, password);
      router.push("/home");
    } catch (err) {
      if (err instanceof AccountPausedError) showPaused(err.paused);
      else showError(err);
      setBusy(false);
    }
  };

  const [title, subtitle, button] = {
    login: ["Welcome back", "Log in to pick up where you left off.", "Log in"],
    register: ["Create your account", "Start turning your notes into study sets.", "Create account"],
    forgot: ["Reset your password", "We'll email you a code to set a new one.", "Email me a code"],
    reset: ["Check your email", "If that email has an account, a code is on its way.", "Set new password"],
    paused: [
      "Welcome back",
      `${pausedText(paused?.days)} Everything is still there. Enter the code we sent to ${paused?.email} to open it again.`,
      "Open my account",
    ],
  }[mode];

  const field = (
    key: string,
    props: React.InputHTMLAttributes<HTMLInputElement> & { icon: React.ReactNode }
  ) => {
    const { icon, ...rest } = props;
    return (
      <motion.div
        key={key}
        layout
        initial={{ opacity: 0, height: 0 }}
        animate={{ opacity: 1, height: "auto" }}
        exit={{ opacity: 0, height: 0 }}
        className="relative"
      >
        <span className="absolute left-3.5 top-1/2 -translate-y-1/2 text-muted">{icon}</span>
        <input {...rest} aria-label={rest.placeholder} className="input pl-11" />
      </motion.div>
    );
  };

  return (
    <div className="relative min-h-screen grid lg:grid-cols-2">
      {/* Brand panel */}
      <div className="relative hidden lg:flex flex-col justify-between overflow-hidden bg-gradient-to-br from-[#0b2a5c] via-brand to-brand-2 p-12 text-white">
        <div className="animate-drift absolute -top-24 -left-24 h-96 w-96 rounded-full bg-white/10 blur-3xl" />
        <div className="animate-drift absolute bottom-0 right-0 h-80 w-80 rounded-full bg-cyan-300/20 blur-3xl [animation-delay:-8s]" />
        <Link href="/" className="relative">
          <Logo size={40} light />
        </Link>
        <div className="relative">
          <Image src="/images/logo-square.png" alt="" width={180} height={180} className="animate-float mb-8 drop-shadow-2xl" />
          <h1 className="text-4xl font-extrabold leading-tight">Learn smarter,<br />not longer.</h1>
          <p className="mt-4 text-white/80 text-lg max-w-md">
            Quizzes, flashcards, matching games and study guides, built from your own notes.
          </p>
        </div>
        <p className="relative text-sm text-white/60">© {new Date().getFullYear()} StudyJit</p>
      </div>

      {/* Form */}
      <div className="flex items-center justify-center px-6 py-12">
        <motion.div
          initial={{ opacity: 0, y: 20 }}
          animate={{ opacity: 1, y: 0 }}
          transition={{ duration: 0.5 }}
          className="w-full max-w-md"
        >
          <Link href="/" className="lg:hidden flex justify-center mb-8">
            <Logo size={44} />
          </Link>

          <AnimatePresence mode="wait">
            <motion.div
              key={mode}
              initial={{ opacity: 0, x: 12 }}
              animate={{ opacity: 1, x: 0 }}
              exit={{ opacity: 0, x: -12 }}
              transition={{ duration: 0.2 }}
            >
              <h2 className="text-3xl font-extrabold tracking-tight">
                {title}
              </h2>
              <p className="mt-2 text-muted">
                {subtitle}
              </p>
            </motion.div>
          </AnimatePresence>

          {notice && mode === "login" && (
            <p role="status" className="mt-6 rounded-xl border border-brand/30 bg-brand/10 px-4 py-3 text-sm">
              {notice}
            </p>
          )}

          <AnimatePresence>
            {error && (
              <motion.div
                role="alert"
                initial={{ opacity: 0, y: -6 }}
                animate={{ opacity: 1, y: 0 }}
                exit={{ opacity: 0 }}
                className="mt-6 flex items-center gap-2 rounded-xl border border-red-500/30 bg-red-500/10 px-4 py-3 text-sm text-red-600 dark:text-red-400"
              >
                <AlertCircle className="w-4 h-4 flex-shrink-0" /> {error}
              </motion.div>
            )}
          </AnimatePresence>

          <form onSubmit={handleSubmit} className="mt-6 flex flex-col gap-3">
            <AnimatePresence initial={false}>
              {isRegister &&
                field("name", {
                  icon: <User className="w-4 h-4" />,
                  type: "text",
                  placeholder: "Full name",
                  autoComplete: "name",
                  value: name,
                  onChange: (e) => setName(e.target.value),
                })}
              {mode !== "paused" &&
                field("email", {
                  icon: <Mail className="w-4 h-4" />,
                  type: "email",
                  placeholder: "Email address",
                  autoComplete: "email",
                  value: email,
                  onChange: (e) => setEmail(e.target.value),
                })}
              {(mode === "reset" || mode === "paused") &&
                field("code", {
                  icon: <KeyRound className="w-4 h-4" />,
                  type: "text",
                  inputMode: "numeric",
                  placeholder: "Code from the email",
                  autoComplete: "one-time-code",
                  maxLength: 10,
                  value: code,
                  onChange: (e) => setCode(e.target.value),
                })}
              {mode !== "forgot" && mode !== "paused" &&
                field("password", {
                  icon: <Lock className="w-4 h-4" />,
                  type: "password",
                  placeholder: mode === "reset" ? "New password" : "Password",
                  autoComplete: newPassword ? "new-password" : "current-password",
                  minLength: 8,
                  value: password,
                  onChange: (e) => setPassword(e.target.value),
                })}
              {newPassword &&
                field("confirm", {
                  icon: <Lock className="w-4 h-4" />,
                  type: "password",
                  placeholder: "Confirm password",
                  autoComplete: "new-password",
                  value: confirmPassword,
                  onChange: (e) => setConfirmPassword(e.target.value),
                })}
            </AnimatePresence>

            <button type="submit" className="btn-primary w-full py-3 mt-2 text-base" disabled={busy}>
              {busy && <Loader2 className="w-5 h-5 animate-spin" />} {button}
            </button>
          </form>

          {mode === "paused" && (
            <div className="mt-4 flex flex-col items-center gap-3 text-sm font-semibold text-brand">
              <button onClick={resend} disabled={busy || resendIn > 0} className="hover:underline disabled:opacity-60 disabled:no-underline">
                {resendIn > 0 ? `Resend code (${Math.floor(resendIn / 60)}:${String(resendIn % 60).padStart(2, "0")})` : "Resend code"}
              </button>
              <button
                onClick={() => {
                  leavePaused();
                  setError(null);
                }}
                className="hover:underline"
              >
                Use another account
              </button>
            </div>
          )}

          {mode !== "register" && mode !== "paused" && (
            <p className="mt-4 text-center">
              <button
                onClick={() => {
                  setMode(mode === "login" ? "forgot" : "login");
                  setError(null);
                }}
                className="text-sm font-semibold text-brand hover:underline"
              >
                {mode === "login" ? "Forgot password?" : "Back to log in"}
              </button>
            </p>
          )}

          {mode === "paused" ? null : canRegister ? (
            <p className="mt-6 text-center text-muted">
              {isRegister ? "Already have an account? " : "New to StudyJit? "}
              <button
                onClick={() => {
                  setMode(isRegister ? "login" : "register");
                  setError(null);
                }}
                className="font-semibold text-brand hover:underline"
              >
                {isRegister ? "Log in" : "Create an account"}
              </button>
            </p>
          ) : (
            <p className="mt-6 text-center text-muted">Sign-up is closed. Ask an admin for an account.</p>
          )}
        </motion.div>
      </div>
    </div>
  );
}
