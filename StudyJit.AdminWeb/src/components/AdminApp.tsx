"use client";

import { useMemo } from "react";
import { AccountScreen, AdminApp as KitAdminApp, bugSources, sharedScreens, type Screen } from "@/kit";
import { AdminApi } from "@/lib/api";
import { Dashboard } from "./Dashboard";
import { Generation } from "./Generation";
import { UserDetailScreen } from "./UserDetail";
import { Users } from "./Users";

// StudyJit's admin web: the kit's shell (AppSkeleton/Web/admin: sign-in, menu, the screens every app has) with StudyJit's
// own screens, the same as Gym Book's. Screens are picked by the part after # in the address: #/users?filter=pro,
// #/user/<id>, #/generation, #/bugs...; the first one the role can see opens at the start. Each shows only to roles
// allowed its permission (given on the Access screen).

const groups = ["Overview", "Users", "Support", "System"];

/** The phone's bottom bar: the screens opened most; More has the rest. */
const quick = ["dashboard", "users", "generation", "bugs"];

/** StudyJit's own tabs, for the Access screen's roles (the shared screens' names come with the kit). */
const tabNames = { dashboard: "Dashboard", users: "Users", generation: "Generation" };

const screens: Screen[] = [
  { id: "dashboard", title: "Dashboard", group: "Overview", icon: "dashboard", permission: "dashboard.view", render: () => <Dashboard /> },
  {
    id: "users",
    title: "Users",
    group: "Users",
    icon: "users",
    permission: "users.view",
    render: (r) => <Users filter={r.query.get("filter")} create={r.query.get("new") === "1"} />,
  },
  { id: "user", title: "User", permission: "users.view", menu: "users", icon: "user", render: (r) => <UserDetailScreen id={r.id ?? ""} key={r.id} /> },
  { id: "generation", title: "Generation", group: "Overview", icon: "sparkle", permission: "generation.view", render: () => <Generation /> },
  // Every crash and error from the app, the server and this admin web, one report per distinct error (as in Gym Book).
  sharedScreens.bugs("Support", { sources: [...bugSources, ["Windows", "windows"], ["Mac", "maccatalyst"]] }),
  sharedScreens.deployments(),
  sharedScreens.logs(),
  sharedScreens.stats(),
  sharedScreens.access("System", { tabNames }),
  // Sign-up, accounts nobody uses, StudyJit Pro (subscriptions, the free generations) and the ads (AdMob units). The API's GET/PUT api/admin/config.
  sharedScreens.settings("System", { resetNote: "Sign-up opens, accounts not used for 30 days are deactivated, subscriptions go back off, and the ads lose their units (no ads)." }),
  // Your own account: its password (change it, or reset it with an emailed code).
  { id: "account", title: "Account", permission: null, icon: "account", render: () => <AccountScreen /> },
];

const brand = {
  logo: "/logo.png",
  logoWidth: 110,
  logoHeight: 110,
  logoTile: false,
  tagline: "Everything behind StudyJit, in one place.",
  points: ["Users, roles and StudyJit Pro", "AI generation, bugs and logs", "Publishing the app and the server"],
};

export function AdminApp() {
  const client = useMemo(() => new AdminApi(), []);
  return <KitAdminApp client={client} screens={screens} groups={groups} brand={brand} quick={quick} />;
}
