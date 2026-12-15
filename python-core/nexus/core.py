import os
import time
from dataclasses import dataclass, field

from .db import connect
from .learning import Learner
from .memory import MemoryStore
from .security import Audit, Guard, Mode


def rss_mb():
    try:
        import psutil
        return psutil.Process().memory_info().rss / 1048576
    except Exception:
        pass
    try:
        with open("/proc/self/status") as f:
            for line in f:
                if line.startswith("VmRSS:"):
                    return int(line.split()[1]) / 1024
    except Exception:
        pass
    return None


@dataclass
class RunResult:
    ok: bool
    executed: int = 0
    reason: str = ""
    log: list = field(default_factory=list)


class RecordingExecutor:
    """Executor de teste. No Windows, será substituído pelo executor de UI Automation (fase C#)."""
    def __init__(self):
        self.steps = []

    def execute(self, step):
        self.steps.append(step)


class Nexus:
    def __init__(self, data_dir=None, clock=time.time):
        self.data_dir = data_dir
        path = ":memory:"
        if data_dir:
            os.makedirs(data_dir, exist_ok=True)
            path = os.path.join(data_dir, "nexus.db")
        self.db_path = path
        self.conn = connect(path)
        self.audit = Audit(self.conn, clock)
        self.guard = Guard(self.conn, self.audit)
        self.memory = MemoryStore(self.conn, clock)
        self.learner = Learner(self.conn, clock)

    def observe(self, app, title, text):
        r = self.guard.filter_screen_text(app, title, text)
        if r is None:
            return None
        self.memory.add("short_term", f"[{app}] {r.text[:500]}", tags=["observado"], ttl=3600)
        self.audit.log("nexus", "observe", f"{app}: {len(r.text)} caracteres (injeção suspeita={r.injection_suspected})")
        return r

    def teach(self, task, steps):
        if self.guard.mode < Mode.LEARNER:
            raise PermissionError("modo Observador não aprende; use Aprendiz ou superior")
        if self.guard.stopped:
            raise PermissionError("parada de emergência ativa")
        for s in steps:
            if not self.guard.can_observe(s.get("app", "")):
                raise PermissionError(f"app não autorizado para aprendizado: {s.get('app')}")
        routine = self.learner.record_demo(task, steps)
        self.audit.log("user", "demo", f"{task} ({len(steps)} passos)")
        if routine:
            self.memory.add("episodic", f"Rotina aprendida: {task} ({routine['support']} demonstrações)",
                            tags=["rotina"], importance=0.7)
        return routine

    def suggest(self, history):
        if self.guard.mode < Mode.ASSISTANT or self.guard.stopped:
            return None
        return self.learner.predict_next(history)

    def approve_routine(self, name):
        ok = self.learner.approve_routine(name)
        self.audit.log("user", "approve_routine", name)
        return ok

    def run_routine(self, name, executor, confirm=None):
        r = self.learner.get_routine(name)
        if not r:
            return RunResult(False, reason="rotina inexistente")
        if not r["approved"]:
            return RunResult(False, reason="rotina não aprovada pelo usuário")
        res = RunResult(True)
        for step in r["steps"]:
            ok, why = self.guard.authorize_step(step, confirm)
            if not ok:
                res.ok, res.reason = False, why
                self.audit.log("nexus", "run_blocked", f"{name}: {why}")
                return res
            executor.execute(step)
            res.executed += 1
            self.audit.log("nexus", "run_step", f"{name}: {step['app']}.{step['action']}")
        return res

    def forget(self, **kw):
        n = self.memory.forget(**kw)
        self.audit.log("user", "forget", f"{kw} -> {n}")
        return n

    def stats(self):
        size = os.path.getsize(self.db_path) / 1048576 if self.db_path != ":memory:" and os.path.exists(self.db_path) else 0.0
        m = self.learner.metrics()
        return {"mode": self.guard.mode.name, "model_loaded": None, "ram_mb": rss_mb(),
                "storage_mb": round(size, 3), "knowledge": self.memory.count("semantic") + self.memory.count("long_term"),
                "memories": self.memory.count(), **m, "audit_ok": self.audit.verify()}
