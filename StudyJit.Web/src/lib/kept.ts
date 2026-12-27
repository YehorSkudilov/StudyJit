// What pages last showed, so coming back to one shows it at once while it loads again. In memory only, and only for the
// account that loaded it.

import { userId } from "@/lib/api";

const kept = new Map<string, unknown>();
let owner = "";

function mine() {
  const user = userId();
  if (user !== owner) kept.clear();
  owner = user;
  return kept;
}

export const keep = (key: string, value: unknown) => {
  mine().set(key, value);
};

export const lastShown = <T>(key: string) => mine().get(key) as T | undefined;
