// Copies one of AppSkeleton's shared web kits into this project: node scripts/kit.mjs <admin|site>. The kit goes to
// src/kit, and its public files (the admin's auth-callback.html) to public/. Runs on npm install, dev and build
// (package.json). AppSkeleton is next to this repository (../../AppSkeleton from this project), or where APPSKELETON_DIR
// says (the Docker build: see Dockerfile).
import { execFileSync } from "node:child_process";
import { existsSync } from "node:fs";
import { dirname, join, resolve } from "node:path";
import { fileURLToPath } from "node:url";

const kit = process.argv[2];
const project = join(dirname(fileURLToPath(import.meta.url)), "..");
const skeleton = resolve(process.env.APPSKELETON_DIR || join(project, "..", "..", "AppSkeleton"));
const sync = join(skeleton, "Web", "sync.mjs");
if (!existsSync(sync)) {
  console.error(`AppSkeleton isn't at ${skeleton}: clone it next to this repository, or set APPSKELETON_DIR.`);
  process.exit(1);
}
execFileSync(process.execPath, [sync, kit, join(project, "src", "kit"), join(project, "public")], { stdio: "inherit" });
