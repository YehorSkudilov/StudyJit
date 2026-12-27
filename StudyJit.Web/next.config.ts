import type { NextConfig } from "next";

// The UI only: every bit of data comes from StudyJit.Api (see src/lib/api.ts). "standalone" bundles the server with
// just the files it needs, for the Docker image (see Dockerfile).

// The scripts are this site's own (and Next's inline ones); PDF.js compiles WebAssembly to decode some images. Not in
// development, where Next evaluates code.
const headers = [
  { key: "X-Content-Type-Options", value: "nosniff" },
  { key: "X-Frame-Options", value: "DENY" },
  { key: "Referrer-Policy", value: "strict-origin-when-cross-origin" },
  { key: "Permissions-Policy", value: "camera=(), microphone=(), geolocation=()" },
  ...(process.env.NODE_ENV === "production"
    ? [
        {
          key: "Content-Security-Policy",
          value:
            "frame-ancestors 'none'; base-uri 'self'; object-src 'none'; form-action 'self'; " +
            "script-src 'self' 'unsafe-inline' 'wasm-unsafe-eval'; worker-src 'self' blob:",
        },
      ]
    : []),
];

const nextConfig: NextConfig = {
  output: "standalone",
  poweredByHeader: false,
  typescript: { ignoreBuildErrors: false },
  headers: async () => [{ source: "/:path*", headers }],
  // Study sets and files live in courses now; the old sections' addresses go to the course list.
  async redirects() {
    return [
      { source: "/learningSpace", destination: "/courses", permanent: true },
      { source: "/files", destination: "/courses", permanent: true },
    ];
  },
};

export default nextConfig;
