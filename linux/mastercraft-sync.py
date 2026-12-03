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

import gzip, hashlib, json, os, platform, socket, stat, sys, time, uuid, glob, subprocess
import urllib.request, urllib.error, urllib.parse

VERSION = "1.3.1"                     # same feature level as the Windows app
SITE = "https://getmastercraft.com"
API = SITE + "/wp-json/mastercraft/v1"
UPDATE_PAGE = SITE + "/sync/"
SETTLE = 5                            # seconds the file must stay unchanged after the game wrote it
SCAN = 5                              # seconds between folder checks
RETRY = 120                           # seconds before trying a failed send again
ME_EVERY = 6 * 3600
MAC = sys.platform == "darwin"
WIN = os.name == "nt"
OSNAME = "macOS" if MAC else ("Windows" if WIN else "Linux")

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
    try:
        d = conf_dir()
        os.makedirs(d, mode=0o700, exist_ok=True)
        p = os.path.join(d, "sync.log")
        if os.path.exists(p) and os.path.getsize(p) > 256 * 1024:
            os.remove(p)
        with open(p, "a", encoding="utf-8") as f:
            f.write(time.strftime("%Y-%m-%d %H:%M:%S") + "  " + msg + "\n")
    except OSError:
        pass


def say(msg):
    print(msg, flush=True)
    log(msg)


def load():
    s = {}
    try:
        with open(conf_file(), encoding="utf-8") as f:
            s = json.load(f)
    except (OSError, ValueError):
        s = {}
    if not isinstance(s, dict):
        s = {}
    s.setdefault("accounts", {})
    if not isinstance(s.get("device"), str) or len(s["device"]) < 32:
        s["device"] = stable_device()
        save(s)
    return s


def save(s):
    d = conf_dir()
    os.makedirs(d, mode=0o700, exist_ok=True)
    try:
        os.chmod(d, 0o700)
    except OSError:
        pass
    tmp = conf_file() + ".tmp"
    fd = os.open(tmp, os.O_WRONLY | os.O_CREAT | os.O_TRUNC, 0o600)   # created private: the token is inside
    with os.fdopen(fd, "w", encoding="utf-8") as f:
        json.dump(s, f, indent=1)
    try:
        os.chmod(tmp, stat.S_IRUSR | stat.S_IWUSR)
    except OSError:
        pass
    os.replace(tmp, conf_file())


def stable_device():
    """The same id for this user on this machine, even after a reinstall (the site sees the same PC)."""
    mid = ""
    if MAC:
        try:
            out = subprocess.check_output(["ioreg", "-rd1", "-c", "IOPlatformExpertDevice"], timeout=10).decode("utf-8", "replace")
            for line in out.splitlines():
                if "IOPlatformUUID" in line:
                    mid = line.split("=")[-1].strip().strip('"')
                    break
        except (OSError, subprocess.SubprocessError):
            mid = ""
    for p in (() if mid else ("/etc/machine-id", "/var/lib/dbus/machine-id")):
        try:
            with open(p) as f:
                mid = f.read().strip()
            if mid:
                break
        except OSError:
            pass
    if not mid:
        return uuid.uuid4().hex
    user = os.environ.get("USER") or os.environ.get("USERNAME") or ""
    return hashlib.sha256(("Mastercraft Sync device|" + mid + "|" + user).encode()).hexdigest()[:32]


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


def normalize(p):
    """Whatever folder was picked -> the _forever_ folder (the one holding WTF/Account)."""
    if not p:
        return None
    p = os.path.abspath(os.path.expanduser(p.rstrip("/\\")))
    for _ in range(5):
        if ci_path(p, "WTF", "Account"):
            return p
        f = ci_path(p, "_forever_")
        if f and ci_path(f, "WTF", "Account"):
            return f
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
                n = normalize(root) if os.path.isdir(root) else None
                if n:
                    return n
        return None
    # the native Mac game first: /Applications/World of Warcraft/_forever_
    for root in ("/Applications/World of Warcraft", os.path.join(home, "Applications", "World of Warcraft"),
                 "/Users/Shared/World of Warcraft"):
        n = normalize(root) if os.path.isdir(root) else None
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
                n = normalize(w)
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
def call(method, path, s=None, data=None, ctype=None, token=True):
    headers = {"User-Agent": "MastercraftSync/" + VERSION + " (" + OSNAME + ")", "X-MC-App": VERSION}
    if s is not None:
        headers["X-MC-Device"] = s["device"]
        if token and s.get("token"):
            headers["Authorization"] = "Bearer " + s["token"]
            headers["X-MC-Token"] = s["token"]
    if ctype:
        headers["Content-Type"] = ctype
    req = urllib.request.Request(API + path, data=data, headers=headers, method=method)
    try:
        with urllib.request.urlopen(req, timeout=120) as r:
            status, body = r.status, r.read(8 * 1024 * 1024 + 1)
    except urllib.error.HTTPError as e:
        status, body = e.code, e.read(8 * 1024 * 1024 + 1)
    except (urllib.error.URLError, OSError) as e:
        if "CERTIFICATE_VERIFY_FAILED" in str(e):
            # python.org Python on a Mac ships without certificates until its "Install Certificates" step runs
            return {"_status": 0, "_error": "Python could not check the site's certificate. On a Mac open "
                    "Applications > Python 3.x > Install Certificates.command once, then try again."}
        return {"_status": 0, "_error": "No connection to getmastercraft.com."}
    j = None
    if len(body) <= 8 * 1024 * 1024:
        try:
            j = json.loads(body.decode("utf-8"))
        except ValueError:
            j = None
    if not isinstance(j, dict):
        return {"_status": status, "_error": "The site answered " + str(status) + "."}
    j["_status"] = status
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


def send(s, acc, force=False):
    """Send one account's Mastercraft.lua. Returns True when the site took it (or nothing changed)."""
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
        say(acc + ": the game is still writing the file, trying again soon")
        return False
    h = hashlib.sha1(raw).hexdigest()
    st = s["accounts"].setdefault(acc, {})
    if not force and st.get("hash") == h and not st.get("msg"):
        log(acc + ": unchanged, not sent")
        return True
    gz = gzip.compress(raw)
    say("Sending " + acc + " (" + str(len(raw)) + " bytes, " + str(len(gz)) + " gzipped)")
    body, ctype = upload_body(acc, gz)
    r = call("POST", "/sync/upload", s, body, ctype)
    if ok(r):
        st.update({"hash": h, "at": int(time.time()), "msg": None, "chars": r.get("chars")})
        save(s)
        say(acc + ": sent, " + str(r.get("chars", "?")) + " characters")
        return True
    if r.get("_error") and not r.get("code"):
        st["msg"] = r["_error"]
        save(s)
        say(acc + ": " + r["_error"] + " Trying again in 2 minutes.")
        return False
    code = r.get("code")
    if code == "revoked":
        s["token"] = None
        save(s)
        raise Stop("This PC was unlinked from your account. Run: python3 mastercraft-sync.py link")
    if code in ("plan_ended", "not_open"):
        st["msg"] = "The site does not take uploads from this account right now."
        save(s)
        say(acc + ": " + st["msg"] + " Your files stay safe on this PC.")
        return False
    if code == "import":                      # this exact file cannot be read by the site: wait for the next save
        st["hash"] = h
    st["msg"] = str(r.get("msg") or ("The site answered " + str(r.get("_status")) + "."))
    save(s)
    say(acc + ": not sent - " + st["msg"])
    return code == "import"


def need_link(s):
    if not s.get("token"):
        raise Stop("This PC is not linked yet. Run: python3 mastercraft-sync.py link")
    if not s.get("wow"):
        w = find_wow()
        if not w:
            raise Stop("WoW Forever was not found. Run: python3 mastercraft-sync.py set-wow \"/path/to/World of Warcraft/_forever_\"")
        s["wow"] = w
        save(s)
        say("Found WoW Forever: " + w)


def check_me(s):
    r = call("GET", "/sync/me", s)
    if ok(r):
        if r.get("name"):
            s["name"] = r.get("name")
            save(s)
        latest = str(r.get("latest") or "")
        if latest and newer(latest, VERSION):
            say("Mastercraft Sync " + latest + " is out. Get it from " + UPDATE_PAGE)
    elif r.get("code") == "revoked":
        s["token"] = None
        save(s)
        raise Stop("This PC was unlinked from your account. Run: python3 mastercraft-sync.py link")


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
    r = call("POST", "/sync/start", None, form({"device": s["device"], "name": socket.gethostname()}),
             "application/x-www-form-urlencoded")
    if not ok(r):
        raise Stop(str(r.get("msg") or r.get("_error") or "The site did not answer. Try again."))
    req, secret, code, url = r.get("req"), r.get("secret"), r.get("code"), r.get("url")
    print("\nOpen this link in the browser where you are signed in to getmastercraft.com:\n\n  " + str(url) +
          "\n\nCheck that the site shows this seal:  " + str(code) + "\nthen press Link this PC there.\n", flush=True)
    log("Link page opened, seal " + str(code))
    try:
        import webbrowser
        webbrowser.open(url)
    except Exception:
        pass
    until = time.time() + 590
    while time.time() < until:
        time.sleep(3)
        p = call("POST", "/sync/poll", None, form({"req": req, "secret": secret}), "application/x-www-form-urlencoded")
        if p.get("_error") and not p.get("st"):
            continue
        st = p.get("st")
        if st == "pending":
            continue
        if st == "approved" and p.get("token"):
            s["token"] = p.get("token")
            s["name"] = p.get("name")
            save(s)
            say("Linked to " + str(p.get("name") or "your account") + ".")
            if s.get("wow"):
                say("WoW Forever folder: " + s["wow"])
            else:
                say("WoW Forever was not found. Run: python3 mastercraft-sync.py set-wow \"/path/to/_forever_\"")
            say("Next: python3 mastercraft-sync.py autostart on   (or run it by hand: python3 mastercraft-sync.py run)")
            return
        if st == "full":
            raise Stop(str(p.get("msg") or "Two PCs are already linked to this account. Unlink one of them first."))
        if p.get("code") in ("plan_ended", "not_open"):
            raise Stop("The site cannot link this account right now. Try again later.")
        if st == "denied":
            raise Stop("Not linked: it was turned down on the site.")
        raise Stop("The link ran out of time. Run link again.")
    raise Stop("The link ran out of time. Run link again.")


def cmd_sync_now(s, args):
    need_link(s)
    accs = accounts(s["wow"])
    if not accs:
        raise Stop("No Mastercraft.lua yet. Log in to a character once, then log out.")
    for a in accs:
        send(s, a, force=True)


def cmd_run(s, args):
    need_link(s)
    say("Mastercraft Sync " + VERSION + " is watching " + s["wow"] + " (Ctrl+C to stop)")
    check_me(s)
    seen, changed_at, due = {}, {}, {}
    last_me = time.time()
    first = True
    while True:
        now = time.time()
        for a in accounts(s["wow"]):
            p = mc_file(s["wow"], a)
            try:
                stt = os.stat(p)
                sig = (stt.st_mtime_ns, stt.st_size)
            except (OSError, TypeError):
                continue
            if seen.get(a) != sig:
                if a in seen or first:
                    changed_at[a] = now
                seen[a] = sig
            if a in changed_at and now - changed_at[a] >= SETTLE and now >= due.get(a, 0):
                del changed_at[a]
                if not send(s, a):
                    changed_at[a] = now          # try again later
                    due[a] = now + RETRY
        first = False
        if now - last_me > ME_EVERY:
            last_me = now
            check_me(s)
        time.sleep(SCAN)


def cmd_status(s, args):
    print("Mastercraft Sync " + VERSION + " for " + OSNAME)
    print("Linked:   " + ("yes, to " + str(s.get("name") or "your account") if s.get("token") else "no (run: link)"))
    w = s.get("wow") or find_wow()
    print("WoW:      " + (w or "not found (run: set-wow PATH)"))
    for a in accounts(w) if w else []:
        st = s["accounts"].get(a, {})
        when = time.strftime("%d %b %H:%M", time.localtime(st["at"])) if st.get("at") else "not sent yet"
        print("  " + a + ": " + (st.get("msg") or "synced " + when))
    print("Settings: " + conf_file())


def cmd_set_wow(s, args):
    if not args:
        raise Stop("Usage: python3 mastercraft-sync.py set-wow \"/path/to/World of Warcraft/_forever_\"")
    n = normalize(" ".join(args))
    if not n:
        raise Stop("That folder has no WTF/Account inside. Pick your World of Warcraft/_forever_ folder.")
    s["wow"] = n
    save(s)
    say("Watching " + n)


def cmd_unlink(s, args):
    if s.get("token"):
        call("POST", "/sync/unlink", s, b"", "application/x-www-form-urlencoded")
    s["token"] = None
    save(s)
    say("This PC is unlinked.")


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
    plist = os.path.join(os.path.expanduser("~"), "Library", "LaunchAgents", "com.getmastercraft.sync.plist")
    subprocess.call(["launchctl", "unload", plist], stderr=subprocess.DEVNULL)
    if on:
        need_link(s)
        os.makedirs(os.path.dirname(plist), exist_ok=True)
        with open(plist, "w", encoding="utf-8") as f:
            f.write(PLIST.format(py=escape(sys.executable), me=escape(os.path.abspath(__file__))))
        if subprocess.call(["launchctl", "load", plist]) != 0:
            raise Stop("Could not start it at login. You can run it by hand: python3 mastercraft-sync.py run")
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
            f.write(UNIT.format(py=sys.executable, me=os.path.abspath(__file__)))
        r = subprocess.call(["systemctl", "--user", "enable", "--now", "mastercraft-sync.service"])
        if r != 0:
            raise Stop("Could not start it with systemd. You can run it by hand: python3 mastercraft-sync.py run")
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
  python3 mastercraft-sync.py unlink          unlink this PC"""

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
    s = load()
    try:
        COMMANDS[cmd](s, argv[2:])
    except Stop as e:
        say(str(e))
        return 2
    except KeyboardInterrupt:
        print("\nStopped.")
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv))
