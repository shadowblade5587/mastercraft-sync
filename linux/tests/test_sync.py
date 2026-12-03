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
            return self.out(200, {"ok": True, "name": "Adventurer", "latest": "1.3.2", "accounts": {}})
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
m.WIN, m.OSNAME = False, "Linux"               # the Linux/Wine paths are tested on every host (also on Windows)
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
check("accounts only with Mastercraft.lua", m.accounts(forever) == ["ACC1", "ACC2"])
check("ci_path case-insensitive", m.ci_path(forever, "wtf", "account") is not None)

# not linked yet
s = m.load()
check("device id 32 hex", len(s["device"]) == 32)
try:
    m.cmd_sync_now(s, [])
    check("sync-now refuses unlinked", False)
except m.Stop:
    check("sync-now refuses unlinked", True)

# link
m.cmd_link(s, [])
s = m.load()
check("token saved", s.get("token") == TOKEN)
check("name saved", s.get("name") == "Adventurer")
check("wow saved", s.get("wow") == forever)
check("polled until approved", STATE["polls"] == 2)
if os.name == "posix":
    check("settings chmod 600", (os.stat(m.conf_file()).st_mode & 0o777) == 0o600)

# headers
h = STATE["seen_headers"][0]
check("User-Agent Linux", h.get("user-agent", "").startswith("MastercraftSync/" + m.VERSION + " (Linux)"))
check("X-MC-App", h.get("x-mc-app") == m.VERSION)

# sync-now uploads both
m.cmd_sync_now(s, [])
check("two uploads", len(STATE["uploads"]) == 2)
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

srv.shutdown()
shutil.rmtree(TMP, ignore_errors=True)
print("PASS %d  FAIL %d" % (PASS, FAIL))
sys.exit(1 if FAIL else 0)
