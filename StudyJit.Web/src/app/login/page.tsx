"use client";

import { useEffect } from "react";
import { useRouter } from "next/navigation";
import { isSignedIn } from "@/lib/api";
import { usePageTitle } from "@/lib/hooks";
import AuthForm from "./AuthForm";

export default function LoginPage() {
  const router = useRouter();
  usePageTitle("Log in");

  useEffect(() => {
    if (isSignedIn()) router.replace("/home");
  }, [router]);

  return <AuthForm />;
}
