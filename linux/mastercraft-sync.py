#!/usr/bin/env python3
# Mastercraft Sync for Linux and macOS - sends your Mastercraft data (Mastercraft.lua) to getmastercraft.com after every
# log out of WoW Forever, the same way the Windows app does. One file, Python 3.6+, nothing to install.
#
#   python3 mastercraft-sync.py link            link this PC to your getmastercraft.com account (browser)
#   python3 mastercraft-sync.py run             keep watching and send after every log out (Ctrl+C to stop)
#   python3 mastercraft-sync.py sync-now        send every account once, now
#   python3 mastercraft-sync.py status          what is linked, which folder, last send
#   python3 mastercraft-sync.py set-wow PATH    pick the WoW folder (World of Warcraft/_forever_)
#   python3 mastercraft-sync.py autostart on    start when you log in (systemd --user / macOS LaunchAgent); "off" removes it
#   python3 mastercraft-sync.py unlink          unlink this PC
#
# Rules it keeps: it only READS Mastercraft.lua, never writes anything in the game folder. The token lives in
# ~/.config/mastercraft-sync/settings.json, readable by you only (chmod 600), and is never printed or logged.
#
# Free and open source under GPL-3.0-or-later (see LICENSE). Site terms: https://getmastercraft.com/terms/#sync

import errno, glob, gzip, hashlib, http.client, io, json, os, re, socket, stat, subprocess, sys, time, uuid
import urllib.request, urllib.error, urllib.parse

VERSION = "1.3.5"                     # always the version of the Windows app (build.ps1 checks it): the site tells "a newer one is out" by it
SITE = "https://getmastercraft.com"
API = SITE + "/wp-json/mastercraft/v1"
UPDATE_PAGE = SITE + "/sync/"
SETTLE = 5                            # seconds the file must stay unchanged after the game wrote it
SCAN = 5                              # seconds between folder checks
RETRY = (2, 5, 15, 30, 60)            # minutes between tries while a send fails; a new save of the game does not wait
ME_EVERY = 6 * 3600
MAC = sys.platform == "darwin"
WIN = os.name == "nt"
OSNAME = "macOS" if MAC else ("Windows" if WIN else "Linux")
ME = ("python" if WIN else "python3") + " mastercraft-sync.py"     # how it is started, for the hints

# Tests only: a local mock site. Anything that is not 127.0.0.1 is ignored, so nobody can point it elsewhere.
_t = os.environ.get("MC_SYNC_TEST_API", "").rstrip("/")
_p = urllib.parse.urlsplit(_t) if _t else None
if _p and _p.scheme == "http" and _p.hostname == "127.0.0.1" and _p.username is None and _p.port and not _p.query and not _p.fragment:
    API = _t   # exactly http://127.0.0.1:<port>[/path]: never "http://127.0.0.1:1@other.host"


# ---------------- settings ----------------
def conf_dir():
    base = os.environ.get("XDG_CONFIG_HOME") or os.path.join(os.path.expanduser("~"), ".config")
    return os.path.join(base, "mastercraft-sync")


def conf_file():
    return os.path.join(conf_dir(), "settings.json")


def log(msg):
    try:                                  # (it makes no folder: one that the player deleted does not come back)
        p = os.path.join(conf_dir(), "sync.log")
        if os.path.exists(p) and os.path.getsize(p) > 256 * 1024:
            os.replace(p, os.path.join(conf_dir(), "sync.old.log"))   # one older part is kept
        with open(p, "a", encoding="utf-8", errors="replace") as f:
            f.write(time.strftime("%Y-%m-%d %H:%M:%S") + "  " + msg + "\n")
    except OSError:
        pass


def show(text):
    """For the terminal. One that was closed, or that cannot show every letter, does not end the program."""
    try:
        print(text, flush=True)
    except UnicodeError:
        print(text.encode("ascii", "replace").decode(), flush=True)
    except OSError:
        pass


def say(msg):
    show(msg)
    log(msg)


def clean(text, most=300):
    """A text of the site for the terminal: one line, no control characters, not endless."""
    return "".join(c if c.isprintable() else " " for c in str(text or "")).strip()[:most]


def new_device(s):
    """A random id, kept in the settings: no hardware or system id is read."""
    s["device"], s["device_v"] = uuid.uuid4().hex, 2


def load():
    s = None
    try:
        with open(conf_file(), encoding="utf-8") as f:
            s = json.load(f)
    except FileNotFoundError:
        pass
    except ValueError:                    # damaged (a power cut): put aside, never silently overwritten
        try:
            os.replace(conf_file(), conf_file() + ".damaged")
        except OSError:
            pass
        say("The settings file was damaged and starts empty again. Link this computer again.")
    except OSError as e:
        raise Stop("The settings file cannot be read: " + str(e))
    if not isinstance(s, dict):
        s = {}
    if not isinstance(s.get("accounts"), dict):
        s["accounts"] = {}
    if not isinstance(s.get("device"), str) or len(s["device"]) < 32:
        new_device(s)
        save(s)
    return s


def save(s):
    d = conf_dir()
    os.makedirs(d, mode=0o700, exist_ok=True)
    try:
        os.chmod(d, 0o700)
    except OSError:
        pass
    tmp = conf_file() + "." + str(os.getpid()) + ".tmp"                # "run" and another command can save at the same time
    fd = os.open(tmp, os.O_WRONLY | os.O_CREAT | os.O_TRUNC, 0o600)   # created private: the token is inside
    with os.fdopen(fd, "w", encoding="utf-8") as f:
        json.dump(s, f, indent=1)
        f.flush()
        os.fsync(f.fileno())              # really on the disk before it takes the place of the old file
    try:
        os.chmod(tmp, stat.S_IRUSR | stat.S_IWUSR)
    except OSError:
        pass
    os.replace(tmp, conf_file())


def follow(s):
    """Other commands (link, unlink, set-wow) can be used while "run" is going: what they wrote into the settings counts.
    False: this PC is not linked (any more)."""
    try:
        with open(conf_file(), encoding="utf-8") as f:
            n = json.load(f)
        if isinstance(n, dict):
            if n.get("token") != s.get("token"):      # what was sent over the old link says nothing about the new one
                s["accounts"] = n["accounts"] if isinstance(n.get("accounts"), dict) else {}
            s["wow"] = n.get("wow") or s.get("wow")
            for k in ("token", "name", "device", "device_v"):
                s[k] = n.get(k)
    except FileNotFoundError:
        s["token"] = None                 # the player deleted the settings
    except (OSError, ValueError):
        pass                              # not readable right now: as before
    return bool(s.get("token"))


def keep(s, **new):
    """Saves what an upload or a check found out, but never an old link: a key that was unlinked meanwhile does not come back.
    A full disk is said, it does not stop the program (it would start again and send everything again)."""
    follow(s)
    s.update(new)
    try:
        if os.path.isdir(conf_dir()):
            save(s)
    except OSError as e:
        say("The settings could not be saved: " + str(e))


def forget(s):
    """Unlinked: the key goes from the disk, also out of what a power cut left behind."""
    s["token"] = None
    try:
        save(s)
    except OSError:
        os.remove(conf_file())            # a full disk: the file goes as a whole
    for p in glob.glob(glob.escape(conf_file()) + ".*"):
        try:
            os.remove(p)
        except OSError:
            pass


# ---------------- the WoW folder ----------------
def ci_path(base, *parts):
    """Join parts case-insensitively (Wine folders can be WTF or wtf). None if a part is missing."""
    cur = base
    for part in parts:
        if not os.path.isdir(cur):
            return None
        exact = os.path.join(cur, part)
        if os.path.exists(exact):
            cur = exact
            continue
        hit = None
        try:
            for n in os.listdir(cur):
                if n.lower() == part.lower():
                    hit = os.path.join(cur, n)
                    break
        except OSError:
            return None
        if hit is None:
            return None
        cur = hit
    return cur


def forever_in(game):
    """The _forever_ folder in a World of Warcraft folder, if the game has been started once."""
    f = ci_path(game, "_forever_")
    return os.path.abspath(f) if f and ci_path(f, "WTF", "Account") else None


def other_game(p):
    """_retail_, _classic_...: another game of the same family."""
    n = os.path.basename(p).lower()
    return n.startswith("_") and n.endswith("_") and not n.startswith("_forever")


def normalize(p):
    """Whatever folder was picked -> the _forever_ folder (the one holding WTF/Account)."""
    if not p:
        return None
    p = os.path.abspath(os.path.expanduser(p.rstrip("/\\")))
    for _ in range(5):
        f = forever_in(p)
        if f:
            return f
        if not other_game(p) and ci_path(p, "WTF", "Account"):
            return p
        parent = os.path.dirname(p)
        if parent == p:
            break
        p = parent
    return None


def find_wow():
    home = os.path.expanduser("~")
    if WIN:   # the normal Windows install places, every drive letter
        for drive in "CDEFGHIJ":
            for sub in (r"Program Files (x86)\World of Warcraft", r"Program Files\World of Warcraft",
                        r"Games\World of Warcraft", "World of Warcraft", r"Battle.net\World of Warcraft"):
                root = drive + ":\\" + sub
                n = forever_in(root)
                if n:
                    return n
        return None
    # the native Mac game first: /Applications/World of Warcraft/_forever_
    for root in ("/Applications/World of Warcraft", os.path.join(home, "Applications", "World of Warcraft"),
                 "/Users/Shared/World of Warcraft"):
        n = forever_in(root)
        if n:
            return n
    prefixes = [os.path.join(home, ".wine")]
    # CrossOver / Whisky / Wineskin bottles on a Mac
    for pat in ("Library/Application Support/CrossOver/Bottles/*", "Library/Containers/com.isaacmarovitz.Whisky/Bottles/*",
                "Applications/Wineskin/*.app/Contents/SharedSupport/prefix"):
        prefixes += glob.glob(os.path.join(home, pat))
    for pat in ("Games/*", "Games/Heroic/Prefixes/*", "Games/Heroic/Prefixes/default/*",
                ".local/share/lutris/prefixes/*", ".local/share/bottles/bottles/*",
                ".var/app/com.usebottles.bottles/data/bottles/bottles/*",
                ".steam/steam/steamapps/compatdata/*/pfx", ".local/share/Steam/steamapps/compatdata/*/pfx",
                ".var/app/com.valvesoftware.Steam/data/Steam/steamapps/compatdata/*/pfx",
                ".local/share/faugus-launcher/prefixes/*", "Games/faugus-launcher/*"):
        prefixes += glob.glob(os.path.join(home, pat))
    for pre in prefixes:
        c = ci_path(pre, "drive_c")
        if not c:
            continue
        for sub in (("Program Files (x86)", "World of Warcraft"), ("Program Files", "World of Warcraft"),
                    ("Games", "World of Warcraft"), ("World of Warcraft",), ("Battle.net", "World of Warcraft")):
            w = ci_path(c, *sub)
            if w:
                n = forever_in(w)
                if n:
                    return n
    return None


def accounts(forever):
    out = []
    acc_dir = ci_path(forever, "WTF", "Account") if forever else None
    if not acc_dir:
        return out
    try:
        for n in sorted(os.listdir(acc_dir), key=str.lower):
            if mc_file(forever, n):
                out.append(n)
    except OSError:
        pass
    return out


def mc_file(forever, acc):
    # PRIVACY RULE: only the ACCOUNT-level SavedVariables\Mastercraft.lua is ever read or sent. Never scan or
    # upload per-character files (WTF/Account/<acc>/<server>/<char>/SavedVariables/*): the addon keeps
    # local-only data there that must never leave the computer.
    p = ci_path(forever, "WTF", "Account", acc, "SavedVariables", "Mastercraft.lua")
    return p if p and os.path.isfile(p) else None


# ---------------- the site ----------------
class NoRedirect(urllib.request.HTTPRedirectHandler):
    """The link key goes to getmastercraft.com only. urllib would send it on to wherever a redirect points."""
    def redirect_request(self, *a, **k):
        return None


opener = urllib.request.build_opener(NoRedirect)


def own_page(url):
    """The address if it is a page of our own site, else None: nothing else is ever opened in the browser."""
    try:
        u, site = urllib.parse.urlsplit(str(url)), urllib.parse.urlsplit(API)
        same = u.scheme == site.scheme and u.hostname == site.hostname and u.username is None and u.port in (None, 443)
    except ValueError:
        return None
    # plain characters only: the address is printed, and a terminal obeys control characters
    return u.geturl() if same and re.match(r"[\x21-\x7e]+\Z", u.geturl()) else None


def call(method, path, s=None, data=None, ctype=None, token=True):
    headers = {"User-Agent": "MastercraftSync/" + VERSION + " (" + OSNAME + ")", "X-MC-App": VERSION}
    if s is not None:
        headers["X-MC-Device"] = s["device"]
        if token and s.get("token"):
            headers["Authorization"] = "Bearer " + s["token"]
            headers["X-MC-Token"] = s["token"]
    if ctype:
        headers["Content-Type"] = ctype
    if data is not None:                  # goes out in blocks of 8 KB: the 120 seconds are for each of them, not for a big file on a slow line
        headers["Content-Length"], data = str(len(data)), io.BytesIO(data)
    req = urllib.request.Request(API + path, data=data, headers=headers, method=method)
    wait = None
    try:
        try:
            with opener.open(req, timeout=120) as r:
                status, body = r.status, r.read(8 * 1024 * 1024 + 1)
        except urllib.error.HTTPError as e:
            status, body, wait = e.code, e.read(8 * 1024 * 1024 + 1), e.headers.get("Retry-After")
    except (OSError, http.client.HTTPException) as e:
        if "CERTIFICATE_VERIFY_FAILED" in str(e):
            # python.org Python on a Mac ships without certificates until its "Install Certificates" step runs
            return {"_status": 0, "_error": "Python could not check the site's certificate. On a Mac open "
                    "Applications > Python 3.x > Install Certificates.command once, then try again."}
        why = getattr(e, "reason", None)      # no connection could be made: nothing was sent
        off = isinstance(why, socket.gaierror) or getattr(why, "errno", 0) in (errno.ECONNREFUSED, errno.ENETUNREACH, errno.EHOSTUNREACH)
        return {"_status": 0, "_error": "No connection to getmastercraft.com.", "_wait": -1 if off else 0}
    j = None
    if len(body) <= 8 * 1024 * 1024:
        try:
            j = json.loads(body.decode("utf-8"))
        except (ValueError, RecursionError):   # not JSON, or nested without end
            j = None
    if not isinstance(j, dict):
        j = {"_error": "The site answered " + str(status) + "."}
    j["_status"] = status
    j["_wait"] = int(wait) if re.match(r"[0-9]{1,9}\Z", str(wait or "")) else 0   # the site asks for this many seconds
    return j


def ok(r):
    return r.get("_status") == 200 and r.get("ok") is True


def form(d):
    return urllib.parse.urlencode(d).encode()


def upload_body(account, gz):
    b = "----MastercraftSync" + uuid.uuid4().hex
    parts = [
        ("--" + b + "\r\nContent-Disposition: form-data; name=\"account\"\r\n\r\n" + account + "\r\n").encode(),
        ("--" + b + "\r\nContent-Disposition: form-data; name=\"gz\"\r\n\r\n1\r\n").encode(),
        ("--" + b + "\r\nContent-Disposition: form-data; name=\"file\"; filename=\"Mastercraft.lua.gz\"\r\n"
         "Content-Type: application/gzip\r\n\r\n").encode(),
        gz,
        ("\r\n--" + b + "--\r\n").encode(),
    ]
    return b"".join(parts), "multipart/form-data; boundary=" + b


# ---------------- actions ----------------
class Stop(Exception):
    pass


class Unlinked(Stop):
    """The site says that this PC is not linked any more."""


def revoked(s):
    """The site does not know the key any more. False: the answer was to an older link, this PC was linked again meanwhile."""
    used = s.get("token")
    if follow(s) and s["token"] != used:
        return False
    forget(s)
    raise Unlinked("This PC was unlinked from your account. Run: " + ME + " link")


WAIT = {}                                 # account -> the seconds the site asked for with its last answer, -1 = no connection


def retry_after(fails, asked):
    """Seconds until the next try: 2, 5, 15, 30, then every 60 minutes, or what the site asks for (at most 6 hours).
    Without a connection every 2 minutes."""
    return RETRY[0] * 60 if asked < 0 else max(RETRY[min(fails, len(RETRY) - 1)] * 60, min(asked, 6 * 3600))


def send(s, acc, force=False):
    """Send one account's Mastercraft.lua. Returns True when the site took it (or nothing changed)."""
    WAIT[acc] = 0
    path = mc_file(s.get("wow"), acc)
    if not path:
        return True
    raw = None
    for _ in range(8):
        try:
            with open(path, "rb") as f:
                raw = f.read()
            break
        except OSError:
            time.sleep(1.5)
    if raw is None:
        say(acc + ": Mastercraft.lua is in use right now, trying again soon")
        return False
    h = hashlib.sha1(raw).hexdigest()
    st = s["accounts"].setdefault(acc, {})
    if not force and st.get("hash") == h and not st.get("msg"):
        log(acc + ": unchanged, not sent")
        return True
    gz = gzip.compress(raw)
    body, ctype = upload_body(acc, gz)
    used = s.get("token")                 # looked at only now: after an "unlink" while the file was read and packed nothing is sent
    if not follow(s):
        raise Unlinked("This PC is not linked any more, nothing was sent.")
    if s["token"] != used:
        return False                      # linked again meanwhile: all of it starts afresh
    say("Sending " + acc + " (" + str(len(raw)) + " bytes, " + str(len(gz)) + " gzipped)")
    r = call("POST", "/sync/upload", s, body, ctype)
    WAIT[acc] = r.get("_wait") or 0
    if ok(r):
        chars = clean(r.get("chars"), 8) or "?"
        st.update({"hash": h, "at": int(time.time()), "msg": None, "chars": chars})
        keep(s)
        say(acc + ": sent, " + chars + " characters")
        return True
    if r.get("code") in ("import", "bad") or r["_status"] == 413:   # the site will never take this file: wait for the next save
        st["hash"] = h
        st["msg"] = "The file is too big for the site." if r["_status"] == 413 else clean(r.get("msg")) or "The site cannot read this file."
        keep(s)
        say(acc + ": not sent - " + st["msg"])
        return True
    if r.get("_error") and not r.get("code"):
        st["msg"] = r["_error"]
        keep(s)
        say(acc + ": " + r["_error"])
        return False
    code = r.get("code")
    if code == "revoked":
        return revoked(s)
    if code in ("plan_ended", "not_open"):
        st["msg"] = "The site does not take uploads from this account right now."
        WAIT[acc] = max(WAIT[acc], 3600)
        keep(s)
        say(acc + ": " + st["msg"] + " Your files stay safe on this PC.")
        return False
    st["msg"] = clean(r.get("msg")) or "The site answered " + str(r.get("_status")) + "."
    keep(s)
    say(acc + ": not sent - " + st["msg"])
    return False


def need_link(s):
    if not s.get("token"):
        raise Stop("This PC is not linked yet. Run: " + ME + " link")
    if not s.get("wow"):
        w = find_wow()
        if not w:
            raise Stop("WoW Forever was not found. Run: " + ME + " set-wow \"/path/to/World of Warcraft/_forever_\"")
        s["wow"] = w
        save(s)
        say("Found WoW Forever: " + w)


def check_me(s):
    r = call("GET", "/sync/me", s)
    if ok(r):
        name = clean(r.get("name"), 48)
        if name and name != s.get("name"):
            keep(s, name=name)
        latest = clean(r.get("latest"), 20)
        if latest and newer(latest, VERSION):
            say("Mastercraft Sync " + latest + " is out. Get it from " + UPDATE_PAGE)
    elif r.get("code") == "revoked":
        revoked(s)


def newer(a, b):
    def v(x):
        return [int(p) if p.isdigit() else 0 for p in x.split(".")]
    try:
        return v(a) > v(b)
    except ValueError:
        return False


def cmd_link(s, args):
    if not s.get("wow"):
        s["wow"] = find_wow()
        save(s)
    new = {"device": s["device"], "device_v": 2}
    if s.get("device_v") != 2:            # 1.3.1 and older made the id from a system id: a new one, saved only together with the new key
        new_device(new)                   # (the site knows the older link by the older id: it goes on when this one is not finished)
    r = call("POST", "/sync/start", None, form({"device": new["device"], "name": socket.gethostname()}),
             "application/x-www-form-urlencoded")
    if not ok(r):
        raise Stop(clean(r.get("msg") or r.get("_error")) or "The site did not answer. Try again.")
    req, secret, code, url = r.get("req"), r.get("secret"), clean(r.get("code"), 12), own_page(r.get("url"))
    if not (req and code and url):
        raise Stop("The site sent an answer this version does not understand. Try again later.")
    show("\nOpen this link in the browser where you are signed in to getmastercraft.com:\n\n  " + str(url) +
         "\n\nCheck that the site shows this seal:  " + str(code) + "\nthen press Link this PC there.\n")
    log("Link page opened")
    try:
        import webbrowser
        webbrowser.open(url)
    except Exception:
        pass
    until = time.time() + 590
    while time.time() < until:
        time.sleep(3)
        p = call("POST", "/sync/poll", None, form({"req": req, "secret": secret}), "application/x-www-form-urlencoded")
        st = p.get("st")
        if p["_status"] == 429:               # asked too often: slower
            time.sleep(12)
        if st == "pending" or (not st and (p.get("_error") or p["_status"] == 429 or p["_status"] >= 500)):
            continue                          # not answered there yet, or the site is busy: ask again
        if st == "approved":
            key = p.get("token")
            if not isinstance(key, str) or not re.match(r"[\x21-\x7e]{1,4096}\Z", key):   # one plain word: it goes into a header of every request
                raise Stop("The site sent an answer this version does not understand. Try again later.")
            follow(s)
            # (what was sent over an older link says nothing about the account this PC is linked to now)
            s.update(new, token=key, name=clean(p.get("name"), 48), accounts={})
            save(s)
            say("Linked to " + (s["name"] or "your account") + ".")
            if s.get("wow"):
                say("WoW Forever folder: " + s["wow"])
            else:
                say("WoW Forever was not found. Run: " + ME + " set-wow \"/path/to/_forever_\"")
            say("Next: " + ME + " autostart on   (or run it by hand: " + ME + " run)")
            return
        if st == "full":
            raise Stop("No more PCs can be linked to this account. Remove one of them on " + SITE + "/ledger/#sync first, then run link again.")
        if p.get("code") in ("plan_ended", "not_open"):
            raise Stop("The site cannot link this account right now. Try again later.")
        if st == "denied":
            raise Stop("Not linked: the request was refused on the site.")
        raise Stop("The link ran out of time. Run link again.")
    raise Stop("The link ran out of time. Run link again.")


def gone(s):
    """What to say when the game folder cannot be read (moved, its drive is not connected, no right to read it), else None."""
    if not os.path.isdir(s["wow"]):
        return ("The WoW folder is not there right now: " + s["wow"] + ". Is its drive connected? If you moved the game, run: " +
                ME + " set-wow \"/path/to/World of Warcraft/_forever_\"")
    try:
        os.listdir(ci_path(s["wow"], "WTF", "Account") or s["wow"])
    except OSError as e:
        return "The WoW folder cannot be read: " + s["wow"] + " (" + str(e.strerror) + ")"
    return None


def cmd_sync_now(s, args):
    need_link(s)
    accs = accounts(s["wow"])
    if not accs:
        raise Stop(gone(s) or "No Mastercraft.lua yet. Is the Mastercraft addon on? Log in to a character once with it, then log out.")
    for a in accs:
        send(s, a, force=True)


def cmd_run(s, args):
    need_link(s)
    say("Mastercraft Sync " + VERSION + " is watching " + s["wow"] + " (Ctrl+C to stop)")
    key, next_me = None, 0                       # key: the link that all of this belongs to
    away = None                                  # what was said about a game folder that cannot be read
    seen, changed_at, due, fails = {}, {}, {}, {}
    while True:
        now = time.time()
        if not follow(s):
            if key != "":                        # said once. It stays: after a new link it goes on, also when it runs in the background
                say("This PC is not linked any more, nothing is sent. It goes on when you link it again: " + ME + " link")
                key = ""
            time.sleep(SCAN)
            continue
        if s["token"] != key:                    # the start, or a new link: every file is looked at afresh
            if key is not None:
                say("This PC is linked again, watching " + str(s["wow"]))
            key, next_me = s["token"], now
            seen, changed_at, due, fails = {}, {}, {}, {}
        why = gone(s)
        if why != away:                          # said once. It stays: the folder may come back with its drive
            say(why or "The WoW folder is there again: " + s["wow"])
            away = why
        try:
            if now >= next_me:
                next_me = now + ME_EVERY
                check_me(s)
            for a in accounts(s["wow"]):
                p = mc_file(s["wow"], a)
                try:
                    stt = os.stat(p)
                    sig = (stt.st_mtime_ns, stt.st_size)
                except (OSError, TypeError):
                    continue
                if seen.get(a) != sig:
                    changed_at[a] = now          # also a new account that turns up while this runs
                    seen[a] = sig
                    due.pop(a, None)             # a new save of the game does not wait for the next try
                    fails.pop(a, None)
                if a in changed_at and now - changed_at[a] >= SETTLE and now >= due.get(a, 0):
                    del changed_at[a]
                    if send(s, a):
                        fails.pop(a, None)
                    elif s.get("token") == key:
                        wait = retry_after(fails.get(a, 0), WAIT.get(a, 0))
                        if WAIT.get(a, 0) >= 0:
                            fails[a] = fails.get(a, 0) + 1
                        changed_at[a], due[a] = now, now + wait
                        say(a + ": next try in " + str(round(wait / 60)) + " minutes")
                if s.get("token") != key:
                    break                        # unlinked or linked again during the upload
        except Unlinked:
            continue
        time.sleep(SCAN)


def cmd_status(s, args):
    show("Mastercraft Sync " + VERSION + " for " + OSNAME)
    show("Linked:   " + ("yes, to " + str(s.get("name") or "your account") if s.get("token") else "no (run: link)"))
    w = s.get("wow") or find_wow()
    show("WoW:      " + (w or "not found (run: set-wow PATH)") + (" (not there right now)" if w and not os.path.isdir(w) else ""))
    for a in accounts(w) if w else []:
        st = s["accounts"].get(a, {})
        when = "sent " + time.strftime("%d %b %H:%M", time.localtime(st["at"])) if st.get("at") else "not sent yet"
        show("  " + a + ": " + (st.get("msg") or when))
    show("Settings: " + conf_file())


def cmd_set_wow(s, args):
    if not args:
        raise Stop("Usage: " + ME + " set-wow \"/path/to/World of Warcraft/_forever_\"")
    n = normalize(" ".join(args))
    if not n:
        raise Stop("That folder has no WTF/Account inside. Pick your World of Warcraft/_forever_ folder.")
    s["wow"] = n
    save(s)
    say("Watching " + n)


def cmd_unlink(s, args):
    old, told = dict(s), True
    forget(s)                             # first here: from now on nothing is sent, also when the site cannot be told
    if old.get("token"):
        r = call("POST", "/sync/unlink", old, b"", "application/x-www-form-urlencoded")
        told = ok(r) or r.get("code") == "revoked"
        if follow(s) and s["token"] == old["token"]:
            forget(s)                     # "run" was just saving its settings
    say("This PC is unlinked." if told else
        "This PC is unlinked here, but the site could not be told. Remove this PC on " + SITE + "/ledger/#sync too.")


UNIT = """[Unit]
Description=Mastercraft Sync (sends Mastercraft.lua to getmastercraft.com after every log out)
After=network-online.target

[Service]
ExecStart="{py}" "{me}" run
Restart=on-failure
RestartSec=60
RestartPreventExitStatus=2

[Install]
WantedBy=default.target
"""


PLIST = """<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0">
<dict>
  <key>Label</key><string>com.getmastercraft.sync</string>
  <key>ProgramArguments</key>
  <array><string>{py}</string><string>{me}</string><string>run</string></array>
  <key>RunAtLoad</key><true/>
  <key>StandardOutPath</key><string>/dev/null</string>
  <key>StandardErrorPath</key><string>/dev/null</string>
</dict>
</plist>
"""


def autostart_mac(s, on):
    from xml.sax.saxutils import escape
    home = os.path.expanduser("~")
    plist = os.path.join(home, "Library", "LaunchAgents", "com.getmastercraft.sync.plist")
    if on:
        need_link(s)
        me = os.path.realpath(__file__).lower()    # (Mac disks do not tell upper from lower case)
        if any(me.startswith(os.path.join(os.path.realpath(home), d, "").lower()) for d in ("Downloads", "Desktop", "Documents")):
            raise Stop("macOS can keep a program that starts by itself out of your Downloads, Desktop and Documents folders. "
                       "Move mastercraft-sync.py to your home folder, then run autostart on from there.")
    subprocess.call(["launchctl", "unload", plist], stderr=subprocess.DEVNULL)
    if on:
        os.makedirs(os.path.dirname(plist), exist_ok=True)
        with open(plist, "w", encoding="utf-8") as f:
            f.write(PLIST.format(py=escape(sys.executable), me=escape(os.path.abspath(__file__))))
        if subprocess.call(["launchctl", "load", plist]) != 0:
            raise Stop("Could not start it at login. You can run it by hand: " + ME + " run")
        say("Mastercraft Sync now starts when you log in to your Mac. Its log: " + os.path.join(conf_dir(), "sync.log"))
    else:
        try:
            os.remove(plist)
        except OSError:
            pass
        say("Autostart removed.")


def cmd_autostart(s, args):
    on = not args or args[0].lower() in ("on", "yes", "1")
    if MAC:
        return autostart_mac(s, on)
    if WIN:
        raise Stop("Autostart is not available on Windows in this script. Keep a window open with: "
                   "python mastercraft-sync.py run  (or use the Windows app from getmastercraft.com/sync/)")
    unit_dir = os.path.join(os.environ.get("XDG_CONFIG_HOME") or os.path.expanduser("~/.config"), "systemd", "user")
    unit = os.path.join(unit_dir, "mastercraft-sync.service")
    if on:
        need_link(s)
        os.makedirs(unit_dir, exist_ok=True)
        with open(unit, "w", encoding="utf-8") as f:
            f.write(UNIT.format(py=sys.executable.replace("%", "%%"), me=os.path.abspath(__file__).replace("%", "%%")))
        # restart, not only start: after an update the new file runs
        if any(subprocess.call(["systemctl", "--user", do, "mastercraft-sync.service"]) != 0 for do in ("enable", "restart")):
            raise Stop("Could not start it with systemd. You can run it by hand: " + ME + " run")
        say("Mastercraft Sync now starts with your session. Check it: systemctl --user status mastercraft-sync")
    else:
        subprocess.call(["systemctl", "--user", "disable", "--now", "mastercraft-sync.service"])
        try:
            os.remove(unit)
        except OSError:
            pass
        say("Autostart removed.")


USAGE = """Mastercraft Sync """ + VERSION + """ for """ + OSNAME + """ - free to use

  python3 mastercraft-sync.py link            link this PC to your getmastercraft.com account
  python3 mastercraft-sync.py run             watch and send after every log out (Ctrl+C stops)
  python3 mastercraft-sync.py sync-now        send every account once, now
  python3 mastercraft-sync.py status          what is linked, which folder, last send
  python3 mastercraft-sync.py set-wow PATH    pick your World of Warcraft/_forever_ folder
  python3 mastercraft-sync.py autostart on    start when you log in to your computer; off removes it
  python3 mastercraft-sync.py unlink          unlink this PC""".replace("python3 mastercraft-sync.py", ME)

COMMANDS = {"link": cmd_link, "run": cmd_run, "sync-now": cmd_sync_now, "status": cmd_status,
            "set-wow": cmd_set_wow, "unlink": cmd_unlink, "autostart": cmd_autostart}


def main(argv):
    if sys.version_info < (3, 6):
        print("Mastercraft Sync needs Python 3.6 or newer.")
        return 1
    cmd = argv[1] if len(argv) > 1 else "help"
    if cmd not in COMMANDS:
        print(USAGE)
        return 0 if cmd in ("help", "-h", "--help") else 1
    try:
        s = load()
        COMMANDS[cmd](s, argv[2:])
    except Stop as e:
        say(str(e))
        return 2
    except OSError as e:                  # a full disk, no right to write there
        say("Problem: " + str(e))
        return 1
    except KeyboardInterrupt:
        print("\nStopped.")
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv))
