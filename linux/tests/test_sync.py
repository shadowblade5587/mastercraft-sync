# Tests for mastercraft-sync.py against a mock site on 127.0.0.1. Never touches the real site or real settings.
# Run:  python -I tests/test_sync.py   (from the linux folder)
import gzip, importlib.util, json, os, shutil, sys, tempfile, threading, time, email.parser, email.policy
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer

HERE = os.path.dirname(os.path.abspath(__file__))
SCRIPT = os.path.join(HERE, "..", "mastercraft-sync.py")
TMP = tempfile.mkdtemp(prefix="mcsync-")
os.environ["XDG_CONFIG_HOME"] = os.path.join(TMP, "config")
os.environ["HOME"] = os.path.join(TMP, "home")
os.environ["USERPROFILE"] = os.environ["HOME"]          # Windows test runs: expanduser reads this
os.makedirs(os.environ["HOME"])

STATE = {"uploads": [], "polls": 0, "upload_answer": None, "seen_headers": [], "unlinked": 0}
TOKEN = "tok_" + "a" * 40


class H(BaseHTTPRequestHandler):
    def log_message(self, *a):
        pass

    def out(self, code, obj):
        b = json.dumps(obj).encode()
        self.send_response(code)
        for k, v in STATE.get("extra", {}).items():
            self.send_header(k, v)
        self.send_header("Content-Type", "application/json")
        self.send_header("Content-Length", str(len(b)))
        self.end_headers()
        self.wfile.write(b)

    def body(self):
        return self.rfile.read(int(self.headers.get("Content-Length") or 0))

    def authed(self):
        return self.headers.get("Authorization") == "Bearer " + TOKEN and self.headers.get("X-MC-Token") == TOKEN

    def do_GET(self):
        STATE["seen_headers"].append({k.lower(): v for k, v in self.headers.items()})
        if self.path.endswith("/sync/me"):
            if not self.authed():
                return self.out(401, {"ok": False, "code": "revoked"})
            return self.out(200, {"ok": True, "name": "Adventurer", "latest": m.VERSION, "accounts": {}})
        self.out(404, {"code": "rest_no_route"})

    def do_POST(self):
        STATE["seen_headers"].append({k.lower(): v for k, v in self.headers.items()})
        p, b = self.path, self.body()
        if p.endswith("/sync/start"):
            assert b"device=" in b and b"name=" in b, b
            return self.out(200, {"ok": True, "req": "R1", "secret": "S1", "code": "AB-12", "url": "http://127.0.0.1/link?r=R1"})
        if p.endswith("/sync/poll"):
            assert b"req=R1" in b and b"secret=S1" in b, b
            STATE["polls"] += 1
            if STATE.get("poll_first"):           # the site is busy for a moment
                return self.out(*STATE["poll_first"].pop(0))
            if STATE["polls"] < 2:
                return self.out(200, {"ok": True, "st": "pending"})
            return self.out(200, {"ok": True, "st": "approved", "token": TOKEN, "name": "Adventurer"})
        if p.endswith("/sync/upload"):
            if not self.authed():
                return self.out(401, {"ok": False, "code": "revoked"})
            if STATE["upload_answer"]:
                return self.out(*STATE["upload_answer"])
            msg = email.parser.BytesParser(policy=email.policy.default).parsebytes(
                b"Content-Type: " + self.headers["Content-Type"].encode() + b"\r\n\r\n" + b)
            f = {}
            for part in msg.iter_parts():
                f[part.get_param("name", header="content-disposition")] = (part.get_filename(), part.get_content_type(), part.get_payload(decode=True))
            raw = gzip.decompress(f["file"][2])
            STATE["uploads"].append({"account": f["account"][2].decode(), "gz": f["gz"][2], "filename": f["file"][0],
                                     "ctype": f["file"][1], "raw": raw})
            return self.out(200, {"ok": True, "chars": len(raw)})
        if p.endswith("/sync/unlink"):
            STATE["unlinked"] += 1
            return self.out(200, {"ok": True})
        self.out(404, {"code": "rest_no_route"})


srv = ThreadingHTTPServer(("127.0.0.1", 0), H)
threading.Thread(target=srv.serve_forever, daemon=True).start()
os.environ["MC_SYNC_TEST_API"] = "http://127.0.0.1:%d/wp-json/mastercraft/v1" % srv.server_address[1]

spec = importlib.util.spec_from_file_location("mcsync", SCRIPT)
m = importlib.util.module_from_spec(spec)
spec.loader.exec_module(m)
REAL_WIN = m.WIN
m.WIN, m.MAC, m.OSNAME = False, False, "Linux"   # the Linux/Wine paths are tested on every host (also on Windows and macOS)
real_in = m.forever_in
m.forever_in = lambda game: real_in(game) if os.path.abspath(game).startswith(os.path.abspath(TMP)) else None   # never the real game of this PC
import webbrowser
webbrowser.open = lambda *a, **k: True        # never open a real browser
m.time.sleep = lambda s: None                  # fast polling in tests

PASS = FAIL = 0


def check(name, cond):
    global PASS, FAIL
    if cond:
        PASS += 1
    else:
        FAIL += 1
        print("FAIL:", name)


check("API points to mock only", m.API.startswith("http://127.0.0.1:"))

# a fake Wine prefix with WoW Forever, two accounts (CRLF like the real files), lower-case wtf on one level
home = os.environ["HOME"]
forever = os.path.join(home, ".wine", "drive_c", "Program Files (x86)", "World of Warcraft", "_forever_")
for acc in ("ACC1", "ACC2"):
    sv = os.path.join(forever, "WTF", "Account", acc, "SavedVariables")
    os.makedirs(sv)
    with open(os.path.join(sv, "Mastercraft.lua"), "wb") as f:
        f.write(("MastercraftDB = {\r\n[\"acc\"] = \"%s\",\r\n}\r\n" % acc).encode())
os.makedirs(os.path.join(forever, "WTF", "Account", "EMPTY", "SavedVariables"))

check("find_wow finds the prefix", m.find_wow() == forever)
check("normalize from WoW root", m.normalize(os.path.dirname(forever)) == forever)
check("normalize from SavedVariables", m.normalize(os.path.join(forever, "WTF", "Account", "ACC1", "SavedVariables")) == forever)
check("normalize junk = None", m.normalize(os.path.join(home, "nothing")) is None)
# other games of the family next to it, and a WTF folder from long ago
game = os.path.dirname(forever)
for other_dir in (("_retail_", "WTF", "Account"), ("_classic_era_", "WTF", "Account"), ("WTF", "Account")):
    os.makedirs(os.path.join(game, *other_dir))
for pick in ((), ("_retail_",), ("_classic_era_", "WTF"), ("WTF",)):
    check("picked " + "/".join(pick or ("the game folder",)) + ": WoW Forever is found", m.normalize(os.path.join(game, *pick)) == forever)
check("find_wow is not misled by them", m.find_wow() == forever)
lone = os.path.join(TMP, "lone", "_retail_")
os.makedirs(os.path.join(lone, "WTF", "Account"))
check("another game of the family is not taken", m.normalize(lone) is None and m.forever_in(os.path.dirname(lone)) is None)
check("accounts only with Mastercraft.lua", m.accounts(forever) == ["ACC1", "ACC2"])
check("ci_path case-insensitive", m.ci_path(forever, "wtf", "account") is not None)

# not linked yet
s = m.load()
check("device id 32 hex", len(s["device"]) == 32 and s["device_v"] == 2)
try:
    m.cmd_sync_now(s, [])
    check("sync-now refuses unlinked", False)
except m.Stop:
    check("sync-now refuses unlinked", True)

# link; an id from an older version (made from a system id) is replaced now, and only now
s["device"] = "0123456789abcdef" * 2
del s["device_v"]
m.save(s)
s = m.load()
check("an old id stays until the next link", s["device"] == "0123456789abcdef" * 2)
STATE["poll_first"] = [(429, {"ok": False, "code": "slow"}), (500, {"ok": False, "code": "boom"})]
m.cmd_link(s, [])
s = m.load()
check("the next link makes a random id", s["device"] != "0123456789abcdef" * 2 and len(s["device"]) == 32 and s["device_v"] == 2)
dev = s["device"]
check("token saved", s.get("token") == TOKEN)
check("name saved", s.get("name") == "Adventurer")
check("wow saved", s.get("wow") == forever)
check("polled until approved, also over a busy moment of the site", STATE["polls"] == 3)
if os.name == "posix":
    check("settings chmod 600", (os.stat(m.conf_file()).st_mode & 0o777) == 0o600)

# headers
h = STATE["seen_headers"][0]
check("User-Agent Linux", h.get("user-agent", "").startswith("MastercraftSync/" + m.VERSION + " (Linux)"))
check("X-MC-App", h.get("x-mc-app") == m.VERSION)

# sync-now uploads both
m.cmd_sync_now(s, [])
check("two uploads", len(STATE["uploads"]) == 2)
check("a random id is kept", m.load()["device"] == dev)
u = STATE["uploads"][0]
check("upload account", u["account"] == "ACC1")
check("upload gz=1", u["gz"] == b"1")
check("upload filename", u["filename"] == "Mastercraft.lua.gz")
check("upload ctype", u["ctype"] == "application/gzip")
check("upload bytes identical (CRLF kept)", u["raw"] == open(m.mc_file(forever, "ACC1"), "rb").read())
check("device header on upload", STATE["seen_headers"][-1].get("x-mc-device") == s["device"])
check("token never in log", TOKEN not in open(os.path.join(m.conf_dir(), "sync.log"), encoding="utf-8").read())

# unchanged -> not sent again
s = m.load()
n = len(STATE["uploads"])
check("unchanged returns True", m.send(s, "ACC1") is True)
check("unchanged not sent", len(STATE["uploads"]) == n)

# changed -> sent
with open(m.mc_file(forever, "ACC1"), "ab") as f:
    f.write(b"-- more\r\n")
check("changed sent", m.send(s, "ACC1") is True and len(STATE["uploads"]) == n + 1)

# site says import error -> marked, not retried for this exact file
with open(m.mc_file(forever, "ACC2"), "ab") as f:
    f.write(b"broken\r\n")
STATE["upload_answer"] = (400, {"ok": False, "code": "import", "msg": "Could not read the file."})
check("import error returns True (wait next save)", m.send(s, "ACC2") is True)
check("import msg saved", m.load()["accounts"]["ACC2"]["msg"] == "Could not read the file.")

for answer in ((400, {"ok": False, "code": "bad"}), (413, {"ok": False})):
    STATE["upload_answer"] = answer
    check("never taken by the site, wait for the next save: " + str(answer[0]), m.send(s, "ACC2", force=True) is True and m.load()["accounts"]["ACC2"]["msg"])

# not_open -> False, neutral note, no token loss
STATE["upload_answer"] = (403, {"ok": False, "code": "not_open"})
check("not_open returns False", m.send(s, "ACC1", force=True) is False)
check("token kept after not_open", m.load().get("token") == TOKEN)

# server error -> False
STATE["upload_answer"] = (500, {"ok": False, "code": "boom", "msg": "x"})
check("500 returns False", m.send(s, "ACC1", force=True) is False)

# no connection -> False
saved_api = m.API
m.API = "http://127.0.0.1:1/x"
check("no connection returns False", m.send(m.load(), "ACC1", force=True) is False)
m.API = saved_api

# me + update notice
STATE["upload_answer"] = None
m.check_me(m.load())
check("newer works", m.newer("1.3.2", "1.3.1") and not m.newer("1.3.1", "1.3.1") and m.newer("1.10.0", "1.9.9"))

# status prints without error
m.cmd_status(m.load(), [])
check("status ok", True)

# a big file goes out in small blocks: the time limit is for each of them
blocks, real_send = [], m.http.client.HTTPConnection.send
m.http.client.HTTPConnection.send = lambda self, data: (blocks.append(len(data)), real_send(self, data))[1]
r = m.call("POST", "/sync/unlink", m.load(), b"x" * 300000, "application/x-www-form-urlencoded")
m.http.client.HTTPConnection.send, STATE["unlinked"] = real_send, 0
check("sent in small blocks, all of it", m.ok(r) and sum(b for b in blocks[1:]) == 300000 and max(blocks) <= 65536)

# set-wow
s = m.load()
m.cmd_set_wow(s, [os.path.join(forever, "WTF")])
check("set-wow normalizes", m.load()["wow"] == forever)
try:
    m.cmd_set_wow(m.load(), [home])
    check("set-wow rejects bad", False)
except m.Stop:
    check("set-wow rejects bad", True)

# run loop: one cycle sends the pending change, then stops (we break the loop with a Stop after 3 scans)
with open(m.mc_file(forever, "ACC2"), "ab") as f:
    f.write(b"-- run\r\n")
n = len(STATE["uploads"])
real_time = time.time
clock = [real_time()]
calls = [0]


def fake_sleep(sec):
    calls[0] += 1
    clock[0] += sec
    if calls[0] > 4:
        raise m.Stop("test end")


m.time.time = lambda: clock[0]
m.time.sleep = fake_sleep
try:
    m.cmd_run(m.load(), [])
except m.Stop:
    pass
m.time.time = real_time
m.time.sleep = lambda s: None
check("run sent the changed account", "ACC2" in [x["account"] for x in STATE["uploads"][n:]])

# revoked -> token cleared, Stop
s = m.load()
s["token"] = "wrong"
m.save(s)
try:
    m.send(m.load(), "ACC1", force=True)
    check("revoked stops", False)
except m.Stop:
    check("revoked stops", True)
check("revoked clears token", not m.load().get("token"))

# unlink
s = m.load()
s["token"] = TOKEN
m.save(s)
m.cmd_unlink(m.load(), [])
check("unlink calls site", STATE["unlinked"] == 1)
check("unlink clears token", not m.load().get("token"))

# ---- 1.3.5
# the site cannot be told about the unlink: said, not hidden
said = []
real_say = m.say
m.say = lambda t: (said.append(t), real_say(t))
s = m.load()
s["token"] = TOKEN
m.save(s)
m.API = "http://127.0.0.1:1/x"
m.cmd_unlink(m.load(), [])
m.API = saved_api
check("offline unlink says so", "could not be told" in said[-1] and not m.load().get("token"))

# a redirect is never followed: the link key stays with the site
other_seen = []


class Other(BaseHTTPRequestHandler):
    def log_message(self, *a):
        pass

    def do_GET(self):
        other_seen.append(dict(self.headers.items()))
        self.send_response(200)
        self.end_headers()
    do_POST = do_GET


other = ThreadingHTTPServer(("127.0.0.1", 0), Other)
threading.Thread(target=other.serve_forever, daemon=True).start()


class Redirecting(Other):
    def do_GET(self):
        self.rfile.read(int(self.headers.get("Content-Length") or 0))
        self.send_response(302)
        self.send_header("Location", "http://127.0.0.1:%d/elsewhere" % other.server_address[1])
        self.send_header("Content-Length", "0")
        self.end_headers()
    do_POST = do_GET


redir = ThreadingHTTPServer(("127.0.0.1", 0), Redirecting)
threading.Thread(target=redir.serve_forever, daemon=True).start()
m.API = "http://127.0.0.1:%d/x" % redir.server_address[1]
s = m.load()
s["token"] = TOKEN
m.save(s)
r1 = m.call("GET", "/sync/me", s)
r2 = m.call("POST", "/sync/upload", s, b"x", "text/plain")
check("redirect is an error", r1["_status"] == 302 and r1.get("_error") and r2["_status"] == 302)
check("redirect not followed, the key goes nowhere else", other_seen == [])
m.API = saved_api

# only pages of the site are opened
check("own page ok", m.own_page("http://127.0.0.1/link?r=R1") == "http://127.0.0.1/link?r=R1")
for bad in (None, "", "https://evil.example/", "file:///etc/passwd", "http://127.0.0.1@evil.example/", "javascript:alert(1)", "http://127.0.0.1:99999999/"):
    check("never opened: " + str(bad), m.own_page(bad) is None)

# texts of the site: one line, no terminal control characters
check("clean", m.clean("a\x1b[31mb\r\nc" + "!" * 900) .startswith("a [31mb  c!") and len(m.clean("x" * 900)) == 300 and m.clean(None) == "")

# a failed send: tried again after 2, 5, 15, 30, then every 60 minutes, never more often
check("retry steps", [m.retry_after(n, 0) // 60 for n in range(6)] == [2, 5, 15, 30, 60, 60])
check("the site can ask for more, at most 6 hours", m.retry_after(0, 1200) == 1200 and m.retry_after(0, 10 ** 9) == 21600)


def run_for(seconds, on_tick=None):
    """The run loop with a made-up clock."""
    c = [real_time()]
    end = c[0] + seconds

    def nap(sec):
        c[0] += sec
        if on_tick:
            on_tick(c[0] - (end - seconds))
        if c[0] >= end:
            raise m.Stop("test end")
    m.time.time, m.time.sleep, m.SCAN = (lambda: c[0]), nap, 30   # bigger steps: the same result, a faster test
    try:
        m.cmd_run(m.load(), [])
    except m.Stop:
        pass
    m.time.time, m.time.sleep, m.SCAN = real_time, (lambda s: None), 5


def posts():
    return sum(1 for h in STATE["seen_headers"] if h.get("content-type", "").startswith("multipart/"))


def glob_conf():
    return [n for n in os.listdir(m.conf_dir()) if n.startswith("settings.json")]


shutil.rmtree(os.path.join(forever, "WTF", "Account", "ACC2"))
STATE["upload_answer"] = (500, {"ok": False, "code": "boom", "msg": "x"})
with open(m.mc_file(forever, "ACC1"), "ab") as f:
    f.write(b"-- a\r\n")
n = posts()
run_for(4 * 3600)
check("site down for 4 hours: 8 tries, not 120", posts() - n == 8)



class Offline:
    def open(self, *a, **k):
        raise m.urllib.error.URLError(ConnectionRefusedError(m.errno.ECONNREFUSED, "refused"))


real_opener, m.opener = m.opener, Offline()
with open(m.mc_file(forever, "ACC1"), "ab") as f:
    f.write(b"-- offline\r\n")
said.clear()
run_for(1850)                                 # tries at 0.5, 2.5 ... 30.5 min
m.opener = real_opener
check("no connection: every 2 minutes", sum("next try in 2 minutes" in t for t in said) == 16 and not any("next try in 5" in t for t in said))
wrote = []


def play(sec):
    if sec > 1800 and not wrote:
        wrote.append(1)
        STATE["upload_answer"] = None
        with open(m.mc_file(forever, "ACC1"), "ab") as f:
            f.write(b"-- played\r\n")


with open(m.mc_file(forever, "ACC1"), "ab") as f:
    f.write(b"-- b\r\n")
n = len(STATE["uploads"])
run_for(1950, play)                           # tries at 0, 2, 7, 22 min; the next one would be at 52 min
check("a new save of the game is sent at once", len(STATE["uploads"]) == n + 1)

STATE["upload_answer"] = (429, {"ok": False, "code": "slow", "msg": "x"})
STATE["extra"] = {"Retry-After": "3000"}
with open(m.mc_file(forever, "ACC1"), "ab") as f:
    f.write(b"-- c\r\n")
n = posts()
run_for(2900)
check("Retry-After is kept", posts() - n == 1)
STATE["upload_answer"], STATE["extra"] = None, {}

# ---- other commands while "run" is going. Each one is a program of its own: it reads the settings itself, like here.
def also(cmd, *args):
    m.COMMANDS[cmd](m.load(), list(args))


def at(steps):
    """on_tick for run_for: every step once, at its second."""
    todo = sorted(steps, key=lambda x: x[0])

    def tick(sec):
        while todo and sec >= todo[0][0]:
            todo.pop(0)[1]()
    return tick


def played(text):
    with open(m.mc_file(forever, "ACC1"), "ab") as f:
        f.write(text)


def settings():
    with open(m.conf_file(), encoding="utf-8") as f:
        return json.load(f)


played(b"-- d\r\n")
n, count = len(STATE["uploads"]), []
said.clear()
run_for(1500, at([(300, lambda: also("unlink")), (400, lambda: played(b"-- after unlink\r\n")),
                  (700, lambda: count.append((len(STATE["uploads"]), settings().get("token")))),
                  (800, lambda: also("link"))]))
check("unlinked while it runs: nothing is sent any more, the key does not come back", count == [(n + 1, None)])
check("said once", sum("not linked any more" in t for t in said) == 1)
check("linked again: it goes on by itself and sends all", len(STATE["uploads"]) == n + 2 and STATE["uploads"][-1]["raw"].endswith(b"-- after unlink\r\n") and settings()["token"] == TOKEN)

pack = m.upload_body                         # unlinked while a file is being packed
m.upload_body = lambda *a: (also("unlink"), pack(*a))[1]
played(b"-- not sent\r\n")
said.clear()
n = posts()
run_for(300)
m.upload_body = pack
check("unlinked while a file is being packed: it is not sent any more", posts() == n and settings()["token"] is None and sum("not linked any more" in t for t in said) == 1)
also("link")

STATE["upload_answer"] = (401, {"ok": False, "code": "revoked"})      # unlinked on the site
played(b"-- e\r\n")
said.clear()
run_for(600)
check("unlinked on the site: the key goes, it stays and waits for a new link", settings()["token"] is None and any("goes on when you link it again" in t for t in said))
STATE["upload_answer"] = None
also("link")

n = len(STATE["uploads"])
moved_to = os.path.join(TMP, "moved", "_forever_")
shutil.copytree(forever, moved_to)
with open(m.mc_file(moved_to, "ACC1"), "ab") as f:
    f.write(b"-- in the new folder\r\n")
run_for(600, at([(300, lambda: also("set-wow", moved_to))]))
check("set-wow while it runs: the new folder is used", len(STATE["uploads"]) == n + 2 and STATE["uploads"][-1]["raw"].endswith(b"-- in the new folder\r\n") and settings()["wow"] == moved_to)
also("set-wow", forever)

# the game folder goes away with its drive and comes back
said.clear()
n = len(STATE["uploads"])
run_for(900, at([(200, lambda: os.rename(forever, forever + "away")), (500, lambda: os.rename(forever + "away", forever)),
                 (600, lambda: played(b"-- back again\r\n"))]))
check("the game folder is not there: said once, and once when it is back", sum("not there right now" in t for t in said) == 1 and sum("there again" in t for t in said) == 1)
check("then it goes on", STATE["uploads"][-1]["raw"].endswith(b"-- back again\r\n"))
os.rename(forever, forever + "away")
try:
    also("sync-now")
    check("sync-now without the game folder says so", False)
except m.Stop as e:
    check("sync-now without the game folder says so", "not there right now" in str(e) and "set-wow" in str(e))
os.rename(forever + "away", forever)
real_list, m.os.listdir = m.os.listdir, lambda *a: (_ for _ in ()).throw(PermissionError(1, "Operation not permitted"))
why = m.gone(m.load())
m.os.listdir = real_list
check("a game folder without the right to read it: said too", "cannot be read" in str(why) and "not permitted" in str(why) and m.gone(m.load()) is None)

# a new link that is not finished: the older one goes on, also with an id from an older version
s = m.load()
s["device"] = "0123456789abcdef" * 2
del s["device_v"]
m.save(s)
was = settings()
real_call, m.call = m.call, lambda method, path, *a, **k: {"_status": 200, "ok": True, "st": "denied"} if path.endswith("poll") else real_call(method, path, *a, **k)
try:
    also("link")
    check("a link that was refused on the site", False)
except m.Stop as e:
    check("a link that was refused on the site", "refused" in str(e))
m.call = real_call
check("the older link stays with its id", settings() == was and was["token"] == TOKEN)
also("link")
check("a new id only with the new key", settings()["device"] != was["device"] and settings()["device_v"] == 2 and settings()["token"] == TOKEN)

# linked again during an upload: the answer to the old link changes nothing
s = m.load()
real_call, m.call = m.call, lambda *a, **k: (m.save(dict(m.load(), token="new-key")), {"_status": 401, "code": "revoked"})[1]
check("revoked for the old link, linked again meanwhile: the new link stays", m.send(s, "ACC1", force=True) is False and settings()["token"] == "new-key" == s["token"])
m.call = real_call
also("link")

# the settings folder is deleted while it runs
said.clear()
run_for(600, at([(300, lambda: shutil.rmtree(m.conf_dir())), (400, lambda: played(b"-- after the delete\r\n"))]))
check("the settings folder was deleted: nothing is sent any more, and it does not come back", len(STATE["uploads"]) == n + 3 and not os.path.exists(m.conf_dir()))
also("link")

# a full disk
real_save, trouble = m.save, [OSError(28, "No space left on device")]


def no_space(s):
    raise trouble[0]


m.save = no_space
played(b"-- full disk\r\n")
n, before = posts(), len(said)
run_for(3600)
check("a full disk: said, and the file is still sent once, not every minute", posts() - n == 1 and any("could not be saved" in t for t in said[before:]))
open(m.conf_file() + ".damaged", "w").close()
m.cmd_unlink(m.load(), [])
m.save = real_save
check("unlinked with a full disk: the key goes from the disk all the same", not glob_conf())
also("link")

# odd answers of the site
for bad_key in ("a b", "abc\n", "", "\u03ba\u03bb\u03b5\u03b9\u03b4\u03af", "x" * 5000):
    real_call, m.call = m.call, lambda method, path, *a, **k: {"_status": 200, "ok": True, "st": "approved", "token": bad_key} if path.endswith("poll") else real_call(method, path, *a, **k)
    try:
        also("link")
        check("a key that cannot go into a request is not taken", False)
    except m.Stop as e:
        check("a key that cannot go into a request is not taken", "does not understand" in str(e) and settings()["token"] == TOKEN)
    m.call = real_call
check("an address with control characters is not printed", m.own_page("http://127.0.0.1/link?r=\x1b]0;x\x07") is None and m.own_page("http://127.0.0.1/link?r=\u202e") is None)


class Odd(Other):
    def do_GET(self):
        b = b"[" * 200000
        self.send_response(503)
        self.send_header("Retry-After", "\u00b2")              # a digit for isdigit(), not for int()
        self.send_header("Content-Length", str(len(b)))
        self.end_headers()
        self.wfile.write(b)


odd = ThreadingHTTPServer(("127.0.0.1", 0), Odd)
threading.Thread(target=odd.serve_forever, daemon=True).start()
m.API = "http://127.0.0.1:%d/x" % odd.server_address[1]
r = m.call("GET", "/sync/me", m.load())
check("nested without end, and an odd Retry-After: an error, not a crash", r["_status"] == 503 and r.get("_error") and r["_wait"] == 0)
m.API = saved_api

# damaged settings: put aside, not overwritten
dev = m.load()["device"]
with open(m.conf_file(), "wb") as f:
    f.write(b"\0" * 300)
s = m.load()
check("damaged settings start empty", not s.get("token") and s["device"] != dev)
check("damaged settings are kept aside", open(m.conf_file() + ".damaged", "rb").read() == b"\0" * 300)
check("device id is random", len({m.uuid.uuid4().hex, s["device"], dev}) == 3 and not hasattr(m, "stable_device"))
m.say = real_say
s["wow"], s["token"] = forever, TOKEN
m.save(s)

# the terminal was closed, or cannot show a letter: it goes on, and the log has all of it
class NoTerminal:
    def __init__(self, error):
        self.error = error

    def write(self, t):
        if not t.isascii() or not isinstance(self.error, UnicodeError):
            raise self.error

    def flush(self):
        pass


real_out = sys.stdout
for error in (OSError(5, "Input/output error"), UnicodeEncodeError("ascii", "\u03b2", 0, 1, "ordinal not in range")):
    sys.stdout = NoTerminal(error)
    try:
        m.say("folder \u03b2\u03b2 " + type(error).__name__)
        good = True
    except (OSError, UnicodeError):
        good = False
    sys.stdout = real_out
    with open(os.path.join(m.conf_dir(), "sync.log"), encoding="utf-8") as f:
        check("no terminal for a text (" + type(error).__name__ + "): it goes on", good and "\u03b2\u03b2 " + type(error).__name__ in f.read())

# main() usage
check("help exit 0", m.main(["x", "help"]) == 0)
check("bad cmd exit 1", m.main(["x", "nope"]) == 1)

# env override can't point elsewhere
os.environ["MC_SYNC_TEST_API"] = "https://evil.example/x"
spec2 = importlib.util.spec_from_file_location("mcsync2", SCRIPT)
m2 = importlib.util.module_from_spec(spec2)
spec2.loader.exec_module(m2)
check("test override ignored for non-local", m2.API == "https://getmastercraft.com/wp-json/mastercraft/v1")

# macOS: native game folder in ~/Applications wins over Wine, CrossOver bottles found, plist is valid XML
mac_forever = os.path.join(home, "Applications", "World of Warcraft", "_forever_")
os.makedirs(os.path.join(mac_forever, "WTF", "Account", "MACACC", "SavedVariables"))
check("mac native folder found first", m.find_wow() == mac_forever)
shutil.rmtree(os.path.join(home, "Applications"))
xo = os.path.join(home, "Library", "Application Support", "CrossOver", "Bottles", "WoW", "drive_c", "Program Files (x86)",
                  "World of Warcraft", "_forever_")
shutil.rmtree(os.path.join(home, ".wine"))
os.makedirs(os.path.join(xo, "WTF", "Account", "X"))
check("CrossOver bottle found", m.find_wow() == xo)
import xml.dom.minidom
from xml.sax.saxutils import escape
xml.dom.minidom.parseString(m.PLIST.format(py=escape("/usr/bin/python3"), me=escape("/Users/a & b/mastercraft-sync.py")))
check("plist parses with & in path", True)
check("OSNAME set", m2.OSNAME in ("Linux", "macOS", "Windows"))
check("WIN matches the host", m2.WIN == (os.name == "nt") and REAL_WIN == (os.name == "nt"))

# Windows: autostart refuses cleanly (no systemctl call, no unit file written)
m.WIN = True
unit_dir = os.path.join(os.environ.get("XDG_CONFIG_HOME") or os.path.expanduser("~/.config"), "systemd", "user")
shutil.rmtree(unit_dir, ignore_errors=True)
try:
    m.cmd_autostart(m.load(), ["on"])
    check("windows autostart refused", False)
except m.Stop as e:
    check("windows autostart refused", "not available on Windows" in str(e))
check("windows autostart wrote nothing", not os.path.exists(unit_dir))
m.WIN = False

# autostart on Linux and macOS, without a real systemd or launchd: what is written, and which commands are called
ran = []
real_run, m.subprocess.call = m.subprocess.call, lambda cmd, **k: (ran.append(cmd), 0)[1]
s = m.load()
s["wow"], s["token"] = forever, TOKEN
m.save(s)
m.cmd_autostart(m.load(), ["on"])
unit = os.path.join(unit_dir, "mastercraft-sync.service")
with open(unit, encoding="utf-8") as f:
    text = f.read()
check("systemd: starts this very file", 'ExecStart="%s" "%s" run\n' % (sys.executable, os.path.abspath(m.__file__)) in text)
check("systemd: switched on and started again with the file that is there now", [c[2] for c in ran] == ["enable", "restart"])
ran.clear()
m.cmd_autostart(m.load(), ["off"])
check("systemd: off removes it", ran[0][2:4] == ["disable", "--now"] and not os.path.exists(unit))
m.MAC = True
ran.clear()
m.cmd_autostart(m.load(), ["on"])
plist = os.path.join(home, "Library", "LaunchAgents", "com.getmastercraft.sync.plist")
check("launchd: loaded again", [c[1] for c in ran] == ["unload", "load"] and os.path.isfile(plist))
real_file, m.__file__ = m.__file__, os.path.join(home, "downloads", "mastercraft-sync.py")
ran.clear()
try:
    m.cmd_autostart(m.load(), ["on"])
    check("launchd: not from Downloads", False)
except m.Stop as e:
    check("launchd: not from Downloads", "home folder" in str(e) and not ran)
m.__file__ = real_file
m.cmd_autostart(m.load(), ["off"])
check("launchd: off removes it", not os.path.exists(plist))
m.MAC, m.subprocess.call = False, real_run

srv.shutdown()
shutil.rmtree(TMP, ignore_errors=True)
print("PASS %d  FAIL %d" % (PASS, FAIL))
sys.exit(1 if FAIL else 0)
