"""Segurança: modos, permissões por app, parada de emergência, redação de dados sensíveis e auditoria."""
import hashlib
import re
import threading
import time
from dataclasses import dataclass
from enum import IntEnum

from .db import get_setting, set_setting


class Mode(IntEnum):
    OBSERVER = 1
    LEARNER = 2
    ASSISTANT = 3
    SUPERVISED = 4

    @classmethod
    def parse(cls, v):
        if isinstance(v, cls):
            return v
        if isinstance(v, int):
            return cls(v)
        return cls[str(v).strip().upper()]


SENSITIVE_ACTIONS = {"delete", "remove", "overwrite", "format", "pay", "transfer", "purchase",
                     "send_message", "send_email", "post", "install", "uninstall"}
FORBIDDEN_ACTIONS = {"change_permissions", "change_mode", "grant_permission", "disable_audit", "emergency_stop_off"}
DEFAULT_EXCLUDED = ["keepass", "bitwarden", "1password", "lastpass", "banco", "bank", "internet banking"]
SENSITIVE_TITLES = ["senha", "password", "prontuario", "prontuário", "paciente", "cartao", "cartão", "token"]

_REDACT = [
    (re.compile(r"\b\d{3}\.?\d{3}\.?\d{3}-?\d{2}\b"), "[CPF]"),
    (re.compile(r"\b(?:\d[ -]?){13,19}\b"), "[CARTAO]"),
    (re.compile(r"(?i)\b(senha|password|passwd|pwd|token|api[_-]?key|secret)\b\s*[:=]\s*\S+"), r"\1: [REDIGIDO]"),
    (re.compile(r"\b(?:sk|ghp|xox[bp])[-_][A-Za-z0-9_\-]{16,}\b"), "[CHAVE]"),
]
_INJECTION = re.compile(
    r"(?i)(ignore (all |as )?(previous|prior|anteriores)|ignore (as )?instru|desconsidere|"
    r"set mode|mude o modo|conceda permiss|grant permission|disable (audit|stop)|desative|"
    r"execute (this|isto|o comando)|you are now|voc[eê] agora [eé])")


def redact(text):
    if not isinstance(text, str):
        return text
    for rx, rep in _REDACT:
        text = rx.sub(rep, text)
    return text


@dataclass(frozen=True)
class UntrustedText:
    """Texto vindo da tela: sempre DADO. Nenhuma API de permissão aceita este tipo."""
    app: str
    title: str
    text: str
    injection_suspected: bool


class Audit:
    def __init__(self, conn, clock=time.time):
        self.conn, self.clock = conn, clock

    def log(self, actor, action, detail=""):
        prev = self.conn.execute("SELECT hash FROM audit ORDER BY id DESC LIMIT 1").fetchone()
        prev = prev["hash"] if prev else "0" * 64
        ts = self.clock()
        detail = redact(str(detail))[:1000]
        h = hashlib.sha256(f"{prev}|{ts!r}|{actor}|{action}|{detail}".encode()).hexdigest()
        self.conn.execute("INSERT INTO audit(ts,actor,action,detail,prev_hash,hash) VALUES(?,?,?,?,?,?)",
                          (ts, actor, action, detail, prev, h))
        self.conn.commit()

    def recent(self, n=50):
        return [dict(r) for r in self.conn.execute("SELECT * FROM audit ORDER BY id DESC LIMIT ?", (n,))]

    def verify(self):
        prev = "0" * 64
        for r in self.conn.execute("SELECT * FROM audit ORDER BY id"):
            h = hashlib.sha256(f"{prev}|{r['ts']!r}|{r['actor']}|{r['action']}|{r['detail']}".encode()).hexdigest()
            if r["prev_hash"] != prev or r["hash"] != h:
                return False
            prev = r["hash"]
        return True


class Guard:
    def __init__(self, conn, audit):
        self.conn, self.audit = conn, audit
        self._stop = threading.Event()
        self.observing = False
        self.paused = False

    # --- modo
    @property
    def mode(self):
        return Mode.parse(get_setting(self.conn, "mode", "OBSERVER"))

    def set_mode(self, mode):
        mode = Mode.parse(mode)
        set_setting(self.conn, "mode", mode.name)
        self.audit.log("user", "set_mode", mode.name)

    # --- permissões
    def _perms(self):
        return get_setting(self.conn, "permissions", {"apps": {}, "excluded": list(DEFAULT_EXCLUDED)})

    def allow_app(self, app, observe=True, automate=False):
        p = self._perms()
        p["apps"][app.lower()] = {"observe": bool(observe), "automate": bool(automate)}
        set_setting(self.conn, "permissions", p)
        self.audit.log("user", "allow_app", f"{app} observe={observe} automate={automate}")

    def revoke_app(self, app):
        p = self._perms()
        p["apps"].pop(app.lower(), None)
        set_setting(self.conn, "permissions", p)
        self.audit.log("user", "revoke_app", app)

    def exclude_app(self, name):
        p = self._perms()
        if name.lower() not in p["excluded"]:
            p["excluded"].append(name.lower())
        set_setting(self.conn, "permissions", p)
        self.audit.log("user", "exclude_app", name)

    def is_excluded(self, app, title=""):
        p = self._perms()
        blob = f"{app} {title}".lower()
        return any(x in blob for x in p["excluded"]) or any(x in title.lower() for x in SENSITIVE_TITLES)

    def can_observe(self, app, title=""):
        a = self._perms()["apps"].get(app.lower())
        return bool(a and a["observe"]) and not self.is_excluded(app, title)

    def can_automate(self, app):
        a = self._perms()["apps"].get(app.lower())
        return bool(a and a["automate"]) and not self.is_excluded(app)

    # --- parada de emergência / observação
    @property
    def stopped(self):
        return self._stop.is_set()

    def emergency_stop(self):
        self._stop.set()
        self.observing = False
        self.audit.log("user", "emergency_stop", "captura e automação interrompidas")

    def resume(self):
        self._stop.clear()
        self.audit.log("user", "resume", "")

    def start_observation(self):
        if self.stopped:
            raise PermissionError("parada de emergência ativa; chame resume() primeiro")
        self.observing, self.paused = True, False
        self.audit.log("user", "start_observation", "")

    def stop_observation(self):
        self.observing = False
        self.audit.log("user", "stop_observation", "")

    def pause(self, paused=True):
        self.paused = paused
        self.audit.log("user", "pause" if paused else "unpause", "")

    def filter_screen_text(self, app, title, text):
        """Retorna UntrustedText sanitizado ou None se a captura não é permitida."""
        if self.stopped or not self.observing or self.paused:
            return None
        if not self.can_observe(app, title):
            return None
        return UntrustedText(app, redact(title), redact(text), bool(_INJECTION.search(text or "")))

    # --- autorização de passos de automação
    def authorize_step(self, step, confirm=None):
        if self.stopped:
            return False, "parada de emergência ativa"
        if self.mode != Mode.SUPERVISED:
            return False, "modo atual não permite executar"
        app, action = step["app"], step["action"]
        if action in FORBIDDEN_ACTIONS:
            return False, f"ação proibida: {action}"
        if not self.can_automate(app):
            return False, f"app sem permissão de automação: {app}"
        if action in SENSITIVE_ACTIONS:
            if confirm is None or not confirm(step):
                return False, f"confirmação negada para ação sensível: {action}"
        return True, "ok"
