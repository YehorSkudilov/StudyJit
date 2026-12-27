# End-to-end check of accounts deactivated for not being used (StudyJit.Api/Auth/AccountActivity.cs), on a scratch
# Postgres and API servers it starts and stops itself. Build the API first (dotnet build StudyJit.Api), then:
#   python Build/e2e/inactive.py <folder with initdb, pg_ctl and postgres> <folder for the scratch data> [psql]
# Codes are read from the server's log, where Development writes the emails. About 5 minutes: it waits for the daily job.
import concurrent.futures, http.server, json, os, re, shutil, subprocess, sys, threading, time, urllib.error, urllib.request

PG, WORK = sys.argv[1], os.path.abspath(sys.argv[2])
PSQL = sys.argv[3] if len(sys.argv) > 3 else os.path.join(PG, "psql")
ROOT = os.path.dirname(os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
DLL = os.environ.get("API_DLL") or os.path.join(ROOT, "StudyJit.Api", "bin", "Debug", "net11.0", "StudyJit.Api.dll")
DATA, PORT = os.path.join(WORK, "pg"), "55977"
A, B, C, OPENAI = 5977, 5978, 5979, 5980
fails, count, servers = [], 0, {}


def check(name, ok, info=""):
    global count
    count += 1
    print(("ok   " if ok else "FAIL ") + name + ("" if ok else f"  -> {info}"), flush=True)
    if not ok:
        fails.append(name)


def sql(q):
    r = subprocess.run([PSQL, "-h", "127.0.0.1", "-p", PORT, "-U", "studyjit", "-d", "postgres", "-At", "-v", "ON_ERROR_STOP=1", "-c", q],
                       capture_output=True, text=True, encoding="utf-8")
    if r.returncode:
        raise Exception(r.stderr)
    return r.stdout.strip()


def call(method, path, body=None, token=None, port=A, headers=None):
    req = urllib.request.Request(f"http://127.0.0.1:{port}/{path}", data=json.dumps(body).encode() if body is not None else None, method=method)
    req.add_header("Content-Type", "application/json")
    for k, v in (headers or {}).items():
        req.add_header(k, v)
    if token:
        req.add_header("Authorization", "Bearer " + token)
    try:
        with urllib.request.urlopen(req, timeout=60) as r:
            b = r.read()
            return r.status, json.loads(b) if b else None
    except urllib.error.HTTPError as e:
        b = e.read()
        try:
            return e.code, json.loads(b)
        except ValueError:
            return e.code, b.decode(errors="replace")


def start(port, env="Development", **more):
    log = open(os.path.join(WORK, f"api{port}-{int(time.time())}.log"), "w+", encoding="utf-8", errors="replace")
    e = dict(os.environ, ASPNETCORE_ENVIRONMENT=env, ASPNETCORE_URLS=f"http://127.0.0.1:{port}",
             ConnectionStrings__Default=f"Host=127.0.0.1;Port={PORT};Database=postgres;Username=studyjit",
             Jwt__Issuer="e2e", Jwt__Audience="e2e", Jwt__SigningKey="e2e-only-" + "0" * 48, Database__MigrateOnStartup="true",
             RateLimiting__AuthPerMinute="100000", Admin__BootstrapEmails="boss@example.com", OpenAI__ApiKey="x", OpenAI__BaseUrl=f"http://127.0.0.1:{OPENAI}/v1/", Storage__Root=os.path.join(WORK, "files"), Logging__LogLevel__Default="Information", SwaggerAuth__Username="e2e", SwaggerAuth__Password="e2e", **more)
    p = subprocess.Popen(["dotnet", DLL], env=e, cwd=WORK, stdout=log, stderr=subprocess.STDOUT)
    servers[port] = (p, log.name)
    for _ in range(120):
        try:
            if call("GET", "health", port=port)[0] == 200:
                return
        except OSError:
            pass
        if p.poll() is not None:
            break
        time.sleep(0.5)
    raise Exception(f"The API didn't start: see {log.name}")


class OpenAi(http.server.BaseHTTPRequestHandler):
    """Stands in for OpenAI: counts the calls, holds them while `gate` is closed, then refuses them (the set is marked failed)."""
    calls, gate = 0, threading.Event()

    def do_POST(self):
        self.rfile.read(int(self.headers.get("Content-Length") or 0))
        OpenAi.calls += 1
        OpenAi.gate.wait(60)
        try:
            self.send_response(400)
            self.send_header("Content-Length", "2")
            self.end_headers()
            self.wfile.write(b"{}")
        except OSError:
            pass

    do_GET = do_DELETE = do_POST

    def log_message(self, *a):
        pass


def stop(port):
    p, _ = servers.pop(port)
    p.kill()
    p.wait()


def logged(port=A):
    return open(servers[port][1], encoding="utf-8", errors="replace").read()


def code_for(email, subject, port=A):
    """The newest code emailed to them with that subject."""
    time.sleep(0.3)
    text = logged(port)
    at = text.rfind(f"email to {email} not sent: {subject}")
    m = re.search(r"\b(\d{6})\b", text[at:]) if at >= 0 else None
    return m.group(1) if m else None


PW = "correct horse 9"
OPEN = "Your code to open StudyJit again"


def make(name, verified=True):
    s, r = call("POST", "api/auth/register", {"email": f"{name}@example.com", "password": PW, "name": name})
    assert s == 200, (s, r)
    if verified:
        sql(f"update \"AspNetUsers\" set \"EmailConfirmed\"=true where \"Email\"='{name}@example.com'")
    return r


def uid(name):
    return sql(f"select \"Id\" from \"AspNetUsers\" where \"Email\"='{name}@example.com'")


def unused(name, days, seconds=0):
    """As if nothing of the account was used for that long, its row and its sessions alike."""
    i = uid(name)
    ago = f"now() - interval '{days} days {seconds} seconds'"
    sql(f"update \"AspNetUsers\" set \"CreatedAt\"=least(\"CreatedAt\",{ago}) where \"Id\"='{i}';"
        f"update account_use set \"LastUsedAt\"={ago} where \"UserId\"='{i}';"
        f"update \"RefreshTokens\" set \"CreatedAt\"={ago} where \"UserId\"='{i}'")


def paused(name):
    return sql(f"select count(*) from account_use where \"UserId\"='{uid(name)}' and \"DeactivatedAt\" is not null") == "1"


def login(name, pw=PW, port=A, headers=None):
    return call("POST", "api/auth/login", {"email": f"{name}@example.com", "password": pw}, port=port, headers=headers)


def wrong(code):
    return f"{(int(code) + 1) % 1000000:06d}"


def run():
    start(A)
    first = sql("select \"UpdatedAt\" from \"Settings\" where \"Key\"='accounts.inactive_clock_start'")
    check("the first start writes when counting began", first != "")

    # ---- First deployment
    make("old")
    unused("old", 400)
    s, r = login("old")
    check("first deployment: an account unused for 400 days still signs in", s == 200 and not paused("old"), (s, r))

    stop(A)
    sql("update \"Settings\" set \"UpdatedAt\"=now()-interval '29 days 23 hours' where \"Key\"='accounts.inactive_clock_start'")
    unused("old", 400)
    start(A)
    check("a restart keeps the clock's start", sql("select \"UpdatedAt\" < now()-interval '29 days' from \"Settings\" where \"Key\"='accounts.inactive_clock_start'") == "t")
    check("not before the days since then have passed", login("old")[0] == 200)
    stop(A)
    sql("update \"Settings\" set \"UpdatedAt\"=now()-interval '300 days' where \"Key\"='accounts.inactive_clock_start'")
    start(A)

    boss = call("POST", "api/auth/register", {"email": "boss@example.com", "password": PW, "name": "Boss"})[1]
    sql("update \"AspNetUsers\" set \"EmailConfirmed\"=true where \"Email\"='boss@example.com'")
    s, boss = login("boss")
    admin = boss["accessToken"]

    # ---- The limits, and use on another device
    make("edge")
    unused("edge", 29, 86340)
    check("a minute short of 30 days: signs in", login("edge")[0] == 200)
    unused("edge", 30, 1)
    s, r = login("edge")
    check("30 days: answered with the state instead of a session", s == 403 and r.get("code") == "account_deactivated" and "accessToken" not in r, (s, r))
    check("... with a ticket, a masked email, the days and that a code went out", r.get("ticket") and r.get("email") == "e***@example.com"
          and r.get("inactiveDays") == 30 and r.get("codeSent") is True and 0 < r.get("retryAfter", 0) <= 60 and r.get("ticketExpiresAt"), r)
    check("the email isn't in the answer", "edge@example.com" not in json.dumps(r))
    s, bad = login("edge", "wrong password 1")
    s2, none = login("nobody", "wrong password 1")
    for x in (bad, none):
        x.pop("traceId", None)
    check("a wrong password answers as for an account that isn't there", s == s2 == 401 and bad == none, (s, bad, s2, none))
    ticket, code = r["ticket"], code_for("edge@example.com", OPEN)
    check("a code was emailed", code is not None)

    other = make("other")
    unused("other", 31)
    sql(f"update \"RefreshTokens\" set \"CreatedAt\"=now()-interval '2 days' where \"UserId\"='{uid('other')}'")
    check("a session of another device renewed 2 days ago keeps it active", login("other")[0] == 200 and not paused("other"))
    tok = call("POST", "api/auth/refresh", {"refreshToken": other["refreshToken"]})[1]
    sql(f"update account_use set \"LastUsedAt\"=now()-interval '20 days' where \"UserId\"='{uid('other')}'")
    # The in-memory note keeps this from being written again at once: a restart forgets it.
    stop(A)
    start(A)
    check("a signed-in request works", call("GET", "api/users", token=tok["accessToken"])[0] == 200)
    check("... and counts as use", sql(f"select \"LastUsedAt\" > now()-interval '1 minute' from account_use where \"UserId\"='{uid('other')}'") == "t")

    # ---- Coming back
    s, r = call("POST", "api/auth/reactivate", {"ticket": ticket, "code": wrong(code)})
    check("a wrong code is refused", s == 400 and r["code"] == "reactivation_code_invalid" and paused("edge"), (s, r))
    s, r = call("POST", "api/auth/reactivate", {"ticket": ticket + "x", "code": code})
    check("a broken ticket is refused", s == 401 and r["code"] == "reactivation_ticket_invalid", (s, r))
    make("third")
    unused("third", 45)
    s, t3 = login("third")
    s, r = call("POST", "api/auth/reactivate", {"ticket": t3["ticket"], "code": code})
    check("another account's ticket doesn't take this one's code", s == 400 and r["code"] == "reactivation_code_invalid" and paused("third") and paused("edge"), (s, r))
    call("POST", "api/auth/password/forgot", {"email": "edge@example.com"})
    reset_code = code_for("edge@example.com", "")
    s, r = call("POST", "api/auth/reactivate", {"ticket": ticket, "code": reset_code})
    check("a password reset code isn't a reactivation code", s == 400, (s, r, reset_code))
    s, r = call("POST", "api/auth/password/reset", {"email": "edge@example.com", "code": code, "newPassword": PW})
    check("... nor the other way", s == 400, (s, r))
    with concurrent.futures.ThreadPoolExecutor(8) as pool:
        answers = list(pool.map(lambda _: call("POST", "api/auth/reactivate", {"ticket": ticket, "code": code}), range(8)))
    good = [a for a in answers if a[0] == 200]
    check("of 8 at once with the right code one signs in", len(good) == 1, [a[0] for a in answers])
    check("the others get no session", all(a[0] in (401, 403) for a in answers if a[0] != 200), answers)
    check("the session works", call("GET", "api/users", token=good[0][1]["accessToken"])[0] == 200)
    s, r = call("POST", "api/auth/reactivate", {"ticket": ticket, "code": code})
    check("a used ticket is used up", s == 401 and r["code"] == "reactivation_ticket_invalid", (s, r))
    check("signing in works as before", login("edge")[0] == 200)
    unused("edge", 60)
    login("edge")
    s, r = call("POST", "api/auth/reactivate", {"ticket": ticket, "code": code})
    check("nor does it work for a later deactivation", s == 401 and paused("edge"), (s, r))

    # ---- Sending again, and too many tries
    s, r = call("POST", "api/auth/reactivate/send", {"ticket": t3["ticket"]})
    check("a second code within the minute is refused, with the wait", s == 429, (s, r))
    s, again = login("third")
    check("signing in again within the minute says the code is there", s == 403 and again["codeSent"] is True and again["retryAfter"] > 0, again)
    c3 = code_for("third@example.com", OPEN)
    states = [call("POST", "api/auth/reactivate", {"ticket": t3["ticket"], "code": wrong(c3)}) for _ in range(5)]
    check("five wrong codes (one was tried above), then no more tries", [x[0] for x in states] == [400] * 4 + [403] and states[-1][1]["code"] == "reactivation_too_many_tries", states)
    s, r = call("POST", "api/auth/reactivate", {"ticket": t3["ticket"], "code": c3})
    check("... not even with the right one", s == 403 and paused("third"), (s, r))
    make("guessed")
    unused("guessed", 45)
    s, g = login("guessed")
    call("POST", "api/auth/password/forgot", {"email": "guessed@example.com"})
    guess = wrong(code_for("guessed@example.com", ""))
    states = [call("POST", "api/auth/password/reset", {"email": "guessed@example.com", "code": guess, "newPassword": PW})[0] for _ in range(6)]
    s, r = call("POST", "api/auth/reactivate", {"ticket": g["ticket"], "code": code_for("guessed@example.com", OPEN)})
    check("someone else's guesses at a password reset don't keep the owner out", states == [400] * 5 + [403] and s == 200, (states, s, r))
    stop(A)
    sql(f"update \"AspNetUsers\" set \"SecurityStamp\"='CHANGED' where \"Id\"='{uid('third')}'")
    start(A)  # the tries are counted in memory
    s, r = call("POST", "api/auth/reactivate", {"ticket": t3["ticket"], "code": c3})
    check("a code that no longer counts is refused", s == 400 and r["code"] == "reactivation_code_invalid", (s, r))
    s, r = call("POST", "api/auth/reactivate/send", {"ticket": t3["ticket"]})
    check("the ticket outlives a restart: it gets a new code", s == 204, (s, r))
    s, r = call("POST", "api/auth/reactivate", {"ticket": t3["ticket"], "code": code_for("third@example.com", OPEN)})
    check("... which opens the account", s == 200 and not paused("third"), (s, r))

    # ---- A session that ends
    ph = make("phone")
    site = login("phone")[1]
    unused("phone", 31)
    s, r = call("POST", "api/auth/refresh", {"refreshToken": ph["refreshToken"]})
    check("a refresh after 31 days: 401 with the state, no ticket", s == 401 and r["code"] == "account_deactivated" and "ticket" not in r and "email" not in r, (s, r))
    s, r = call("POST", "api/auth/refresh", {"refreshToken": site["refreshToken"]})
    check("the same for the other device's session", s == 401 and r["code"] == "account_deactivated", (s, r))
    s, r = call("GET", "api/users", token=ph["accessToken"])
    check("an access token that's still good is refused too", s == 401 and r["code"] == "account_deactivated", (s, r))

    # ---- What apps from before this show, and back by resetting the password
    s, r = login("phone", headers={})
    shown = r.get("error") or r.get("title")  # as every published app and website reads a refusal (ErrorBody, errorOf)
    check("an old app shows how to get back: on the website", s == 403 and "sign in on the StudyJit website" in shown and "30 days" in shown, (s, r))
    s, _ = call("POST", "api/auth/password/forgot", {"email": "phone@example.com"})
    code = code_for("phone@example.com", "")
    s, r = call("POST", "api/auth/password/reset", {"email": "phone@example.com", "code": code, "newPassword": PW + "x"})
    check("resetting the password opens the account and signs in", s == 200 and not paused("phone"), (s, r))
    check("... and the new password works", login("phone", PW + "x")[0] == 200)

    # ---- By hand, the list, the history, the numbers
    make("hand")
    hand = uid("hand")
    s, r = call("POST", f"api/admin/users/{hand}/deactivated", {"deactivated": True}, admin)
    check("an admin deactivates by hand", s == 204 and paused("hand"), (s, r))
    s, r = login("hand")
    check("... no number of days then", s == 403 and r["code"] == "account_deactivated" and "inactiveDays" not in r and r["title"].startswith("Your account is paused."), r)
    s, r = call("GET", "api/admin/users?filter=deactivated", token=admin)
    names = {u["email"] for u in r} if s == 200 else {}
    check("the filter lists the deactivated", "hand@example.com" in names and "other@example.com" not in names, r)
    s, r = call("GET", f"api/admin/users/{hand}", token=admin)
    check("the user page says since when", "Deactivated" in json.dumps(r) and "deactivatedAt" in json.dumps(r), r)
    s, r = call("GET", "api/admin/dashboard", token=admin)
    total = int(sql("select count(*) from \"AspNetUsers\""))
    check("the dashboard counts them, and still as users", s == 200 and r["deactivatedUsers"] == int(sql("select count(*) from account_use where \"DeactivatedAt\" is not null")) >= 2 and total in r.values(), r)
    s, r = call("POST", f"api/admin/users/{hand}/deactivated", {"deactivated": False}, admin)
    check("an admin reactivates without a code", s == 204 and login("hand")[0] == 200, (s, r))
    s, r = call("POST", f"api/admin/users/{hand}/deactivated", {"deactivated": True}, login("hand")[1]["accessToken"])
    check("nobody else may", s == 403, (s, r))
    check("an admin's account can't be deactivated by hand", call("POST", f"api/admin/users/{uid('boss')}/deactivated", {"deactivated": True}, admin)[0] in (400, 403))

    # ---- Never
    unused("boss", 500)
    check("an admin's account isn't", login("boss")[0] == 200 and not paused("boss"))
    admin = login("boss")[1]["accessToken"]
    make("unverified", verified=False)
    unused("unverified", 500)
    check("one whose email isn't verified isn't", login("unverified")[0] == 200)
    s, r = call("POST", f"api/admin/users/{uid('unverified')}/deactivated", {"deactivated": True}, admin)
    check("... nor by hand", s == 400 and not paused("unverified"), (s, r))
    make("exempt")
    check("an admin exempts one", call("POST", f"api/admin/users/{uid('exempt')}/keep-active", {"keepActive": True}, admin)[0] == 204)
    unused("exempt", 500)
    check("... which isn't", login("exempt")[0] == 200)
    unused("exempt", 500)
    call("POST", f"api/admin/users/{uid('exempt')}/keep-active", {"keepActive": False}, admin)
    check("exempt no more: its days count from then", login("exempt")[0] == 200)

    # ---- Disabled as well
    make("both")
    unused("both", 40)
    s, r = login("both")
    t, c = r["ticket"], code_for("both@example.com", OPEN)
    call("POST", f"api/admin/users/{uid('both')}/disabled", {"disabled": True}, admin)
    s, r = call("GET", f"api/admin/users/{uid('both')}", token=admin)
    check("the user page says disabled first", s == 200 and r["user"]["status"] == "Disabled" and r["user"]["deactivatedAt"], (s, r))
    s, r = call("GET", "api/admin/dashboard", token=admin)
    check("... and the dashboard counts it as both", s == 200 and r["disabledUsers"] == 1, (s, r))
    s, r = call("GET", "api/admin/users?filter=disabled", token=admin)
    check("... and the filter finds it", s == 200 and [u["name"] for u in r] == ["both"], (s, r))
    s, r = call("POST", "api/auth/reactivate", {"ticket": t, "code": c})
    check("disabled and deactivated: the code doesn't open it", s == 403 and "disabled" in r["error"], (s, r))
    s, r = login("both")
    check("... nor does signing in say more than before", s in (401, 403) and "ticket" not in r, (s, r))
    call("POST", "api/auth/password/forgot", {"email": "both@example.com"})
    call("POST", f"api/admin/users/{uid('both')}/disabled", {"disabled": False}, admin)
    s, r = login("both")
    check("enabled again: still deactivated, and the code opens it", s == 403 and call("POST", "api/auth/reactivate", {"ticket": r["ticket"], "code": code_for("both@example.com", OPEN)})[0] == 200, (s, r))

    # ---- The setting
    s, r = call("GET", "api/admin/config", token=admin)
    check("the setting is on the Settings screen", "accounts.inactive_days" in json.dumps(r), s)
    make("setting")
    unused("setting", 10)
    check("10 days are nothing at 30", login("setting")[0] == 200)
    unused("setting", 10)
    put = lambda v: call("PUT", "api/admin/config", {"values": {"accounts.inactive_days": v}}, admin)
    s, r = put("3")
    check("3 days are refused", s == 400, (s, r))
    s, r = put("7")
    check("7 are taken", s in (200, 204), (s, r))
    s, r = login("setting")
    check("... at once, without a restart", s == 403 and r["inactiveDays"] == 7, (s, r))
    put("0")
    make("off")
    unused("off", 900)
    check("0 turns it off", login("off")[0] == 200 and not paused("off"))
    check("... those already deactivated still need the code", login("setting")[0] == 403)
    put("30")

    # ---- Purchases, webhooks, and what others see
    make("payer")
    payer = uid("payer")
    sql(f"insert into subscriptions (\"UserId\",\"Provider\",\"ProductId\",\"PurchaseToken\",\"State\",\"ExpiresAt\",\"AutoRenewing\",\"Test\",\"LastCheckedAt\") "
        f"values ('{payer}','GooglePlay','studyjit_pro','tok','ACTIVE',now()+interval '20 days',true,false,now())")
    before = sql(f"select * from subscriptions where \"UserId\"='{payer}'")
    unused("payer", 31)
    check("a paying account that isn't used is deactivated too", login("payer")[0] == 403 and paused("payer"))
    check("its subscription is untouched", sql(f"select * from subscriptions where \"UserId\"='{payer}'") == before)
    s, r = call("GET", "api/admin/users?filter=pro", token=admin)
    check("... and still Pro", "payer@example.com" in json.dumps(r), r)
    s, r = call("GET", "api/ads/reward?ad_unit=1&custom_data=x&signature=x&key_id=1")
    check("AdMob's callback is answered as always (an unsigned one: 400)", s == 400, (s, r))
    s, r = call("POST", "api/auth/reactivate", {"ticket": login("payer")[1]["ticket"], "code": code_for("payer@example.com", OPEN)})
    s, r = call("GET", "api/users", token=r["accessToken"]) if s == 200 else (s, r)
    check("back, with its subscription as it was", s == 200 and sql(f"select * from subscriptions where \"UserId\"='{payer}'") == before, (s, r))

    # ---- Paid work: what's queued waits while the account is deactivated
    student = make("student")
    make("busy")
    ids = {}
    for who, many in (("student", 5), ("busy", 1)):
        ids[who] = sql("insert into \"Quizzes\" (\"UserId\",\"Name\",\"Description\",\"Prompt\",\"NumQuestions\",\"GenerationStatus\",\"Kind\",\"CheatSheetSize\",\"CheatSheetHandwritten\",\"CheatSheetOrder\",\"CreatedAt\") "
                       f"select '{uid(who)}','Set '||n,'','Photosynthesis',5,'never_generated','set','full',false,'forward',now() from generate_series(1,{many}) n returning \"Id\"").split("\n")
    left = lambda who, status: int(sql(f"select count(*) from \"Quizzes\" where \"UserId\"='{uid(who)}' and \"GenerationStatus\"='{status}'"))
    ids = {who: [int(i) for i in rows if i.isdigit()] for who, rows in ids.items()}
    OpenAi.gate.clear()
    s, r = call("POST", "api/ai/regenerate", {"quiz_ids": ids["student"]}, student["accessToken"])
    time.sleep(3)
    check("five sets asked for: three run, two wait", s == 200 and left("student", "pending") == 3 and left("student", "queued") == 2, (s, r))
    s, r = call("POST", f"api/admin/users/{uid('student')}/deactivated", {"deactivated": True}, admin)
    OpenAi.gate.set()
    time.sleep(6)
    check("deactivated meanwhile: the two still waiting stay queued", s == 204 and left("student", "queued") == 2 and left("student", "failed") == 3, (s, r))
    stop(A)
    sql(f"update \"Quizzes\" set \"GenerationStatus\"='queued' where \"UserId\"='{uid('busy')}'")
    calls = OpenAi.calls
    start(A)
    time.sleep(6)
    check("after a restart they still wait, and hold up nobody", left("student", "queued") == 2 and left("busy", "failed") == 1 and OpenAi.calls > calls, OpenAi.calls)
    admin = login("boss")[1]["accessToken"]
    s, r = call("GET", "api/admin/generation", token=admin)
    check("the admin sees them in the queue", s == 200 and len(r["queued"]) == 2, r)
    calls, (s, r) = OpenAi.calls, login("student")
    s, r = call("POST", "api/auth/reactivate", {"ticket": r["ticket"], "code": code_for("student@example.com", OPEN)})
    time.sleep(6)
    check("back: they're generated without asking again", s == 200 and left("student", "queued") == 0 and OpenAi.calls > calls, (s, r))

    # ---- The daily job, on two servers at once
    for i in range(5):
        make(f"job{i}")
        unused(f"job{i}", 50)
    make("jobkeep")
    unused("jobkeep", 12)
    sql("delete from \"Settings\" where \"Key\"='accounts.inactive_last_run'")
    stop(A)
    start(A)
    start(B)
    for _ in range(50):
        if "Deactivated 5 accounts" in logged(A) + logged(B):
            break
        time.sleep(5)
    time.sleep(5)
    both = logged(A) + logged(B)
    check("the job deactivates what's due, once, on one of two servers", both.count("Deactivated 5 accounts not used for 30 days") == 1 and len(re.findall(r"Deactivated \d+ accounts", both)) == 1,
          re.findall(r"Deactivated \d+ accounts.*", both))
    check("... and nobody else", all(paused(f"job{i}") for i in range(5)) and not paused("jobkeep"))
    check("the time and number are kept", re.fullmatch(r"\d{4}-\d\d-\d\dT\d\d:\d\d:\d\dZ 5", sql("select \"Value\" from \"Settings\" where \"Key\"='accounts.inactive_last_run'")) is not None)
    check("their sessions ended", sql("select count(*) from \"RefreshTokens\" t join \"AspNetUsers\" u on u.\"Id\"=t.\"UserId\" where u.\"Email\" ~ '^job[0-9]' and t.\"RevokedAt\" is null") == "0")

    # ---- A server that can't send email
    make("nomail")
    unused("nomail", 90)
    start(C, "Production")
    s, r = login("nomail", port=C)
    check("no email on the server: nobody is deactivated", s == 200 and not paused("nomail"), (s, r))
    s, r = login("job1", port=C)
    check("... and one that was just signs in", s == 200 and not paused("job1"), (s, r))
    errors = [l for p in list(servers) for l in logged(p).splitlines() if "Unhandled exception" in l or "Exception:" in l]
    check("no errors in the servers' logs", not errors, errors[:5])


os.makedirs(WORK, exist_ok=True)
if os.path.exists(DATA):
    sys.exit(f"{DATA} exists already: a run before didn't end well. Look, then delete it.")
openai = http.server.ThreadingHTTPServer(("127.0.0.1", OPENAI), OpenAi)
threading.Thread(target=openai.serve_forever, daemon=True).start()
subprocess.run([os.path.join(PG, "initdb"), "-D", DATA, "-U", "studyjit", "-A", "trust", "-E", "UTF8", "--locale=C"], check=True, stdout=subprocess.DEVNULL)
subprocess.run([os.path.join(PG, "pg_ctl"), "-D", DATA, "-l", os.path.join(WORK, "pg.log"), "-w", "-o", f"-p {PORT} -c listen_addresses=127.0.0.1", "start"],
               check=True, stdout=subprocess.DEVNULL)
try:
    run()
finally:
    for port in list(servers):
        stop(port)
    subprocess.run([os.path.join(PG, "pg_ctl"), "-D", DATA, "-m", "immediate", "-w", "stop"], stdout=subprocess.DEVNULL)
    shutil.rmtree(DATA, ignore_errors=True)
print(f"\n{count - len(fails)} of {count} passed" + ("" if not fails else "; FAILED:\n  " + "\n  ".join(fails)))
sys.exit(1 if fails else 0)
