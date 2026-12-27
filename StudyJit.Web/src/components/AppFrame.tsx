"use client";

import { MotionConfig } from "framer-motion";
import { usePathname } from "next/navigation";
import AuthGuard from "@/components/AuthGuard";
import Navbar from "@/components/Navbar";

// Pages without the Navbar: the landing page and sign-in have their own, and study sessions take the whole screen.
const NAVBAR_EXCLUDED_PAGES = ["/login", "/study"];

/** What's around every page: the Navbar where it belongs, the sign-in check, and animations that follow the device's reduced motion. */
export default function AppFrame({ children }: { children: React.ReactNode }) {
  const pathname = usePathname();

  const shouldShowNavbar =
    pathname !== "/" &&
    !NAVBAR_EXCLUDED_PAGES.some((excludedPath) => pathname === excludedPath || pathname?.startsWith(`${excludedPath}/`));

  return (
    <MotionConfig reducedMotion="user">
      {shouldShowNavbar && <Navbar />}

      <AuthGuard>{children}</AuthGuard>
    </MotionConfig>
  );
}
