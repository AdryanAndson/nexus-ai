"""Aprendizado real: demonstrações, rotinas, padrões, previsão com confiança, classificador incremental e métricas.

Três coisas distintas (não confundir):
  1. MEMÓRIA: fatos guardados (memory.py). Não altera nenhum modelo.
  2. CLASSIFICADORES: Naive Bayes incremental e contagens de sequência treinados aqui.
  3. LLM: parâmetros do modelo de linguagem NÃO são treinados por este módulo.
"""
import json
import math
import time
from collections import Counter

from .db import bump, counter
from .embed import words
from .security import redact

SEP = "\x1f"
MIN_DEMOS = 3


def step_sig(step):
    return " ".join(f"{step['app']}|{step['action']}|{step.get('target', '')}".split())


def _clean_steps(steps):
    out = []
    for s in steps:
        if not isinstance(s, dict) or not s.get("app") or not s.get("action"):
            raise ValueError("cada passo precisa de 'app' e 'action'")
        c = {k: (redact(v) if isinstance(v, str) else v) for k, v in s.items()}
        out.append(c)
    if not out:
        raise ValueError("demonstração vazia")
    return out


class NaiveBayes:
    def __init__(self, conn, name):
        self.conn, self.name = conn, name
        r = conn.execute("SELECT data FROM classifier_state WHERE name=?", (name,)).fetchone()
        self.s = json.loads(r["data"]) if r else {"labels": {}, "tok": {}}

    def partial_fit(self, text, label):
        self.s["labels"][label] = self.s["labels"].get(label, 0) + 1
        t = self.s["tok"].setdefault(label, {})
        for w in words(text):
            t[w] = t.get(w, 0) + 1
        self.conn.execute("INSERT INTO classifier_state(name,data) VALUES(?,?) "
                          "ON CONFLICT(name) DO UPDATE SET data=excluded.data", (self.name, json.dumps(self.s)))
        self.conn.commit()

    def predict(self, text):
        if not self.s["labels"]:
            return None
        ws = words(text)
        vocab = {w for t in self.s["tok"].values() for w in t}
        n = sum(self.s["labels"].values())
        logp = {}
        for lab, c in self.s["labels"].items():
            tot = sum(self.s["tok"].get(lab, {}).values())
            lp = math.log(c / n)
            for w in ws:
                lp += math.log((self.s["tok"].get(lab, {}).get(w, 0) + 1) / (tot + len(vocab) + 1))
            logp[lab] = lp
        m = max(logp.values())
        ex = {k: math.exp(v - m) for k, v in logp.items()}
        z = sum(ex.values())
        best = max(ex, key=ex.get)
        return best, ex[best] / z

    def examples(self):
        return sum(self.s["labels"].values())


class Learner:
    def __init__(self, conn, clock=time.time):
        self.conn, self.clock = conn, clock
        self.commands = NaiveBayes(conn, "commands")

    # ---- demonstrações e rotinas
    def record_demo(self, task, steps, ok=True):
        steps = _clean_steps(steps)
        sig = SEP.join(step_sig(s) for s in steps)
        self.conn.execute("INSERT INTO episodes(task,steps,sig,ok,created) VALUES(?,?,?,?,?)",
                          (task, json.dumps(steps), sig, int(ok), self.clock()))
        self.conn.commit()
        return self._update_routine(task)

    def _update_routine(self, task):
        rows = self.conn.execute("SELECT * FROM episodes WHERE task=?", (task,)).fetchall()
        good = [r for r in rows if r["ok"]]
        if not good:
            return None
        sig, count = Counter(r["sig"] for r in good).most_common(1)[0]
        if count < MIN_DEMOS:
            return None
        steps = next(r["steps"] for r in reversed(good) if r["sig"] == sig)
        old = self.conn.execute("SELECT * FROM routines WHERE name=?", (task,)).fetchone()
        approved = old["approved"] if old and old["sig"] == sig else 0  # mudou o padrão => precisa reaprovar
        self.conn.execute(
            "INSERT INTO routines(name,sig,steps,support,confidence,approved,created) VALUES(?,?,?,?,?,?,?) "
            "ON CONFLICT(name) DO UPDATE SET sig=excluded.sig,steps=excluded.steps,support=excluded.support,"
            "confidence=excluded.confidence,approved=excluded.approved",
            (task, sig, steps, count, count / len(rows), approved, self.clock()))
        self.conn.commit()
        return self.get_routine(task)

    def get_routine(self, name):
        r = self.conn.execute("SELECT * FROM routines WHERE name=?", (name,)).fetchone()
        if not r:
            return None
        d = dict(r)
        d["steps"] = json.loads(d["steps"])
        return d

    def list_routines(self):
        return [self.get_routine(r["name"]) for r in self.conn.execute("SELECT name FROM routines")]

    def approve_routine(self, name, approved=True):
        n = self.conn.execute("UPDATE routines SET approved=? WHERE name=?", (int(approved), name)).rowcount
        self.conn.commit()
        return n > 0

    # ---- descoberta de padrões
    def _sequences(self):
        return [r["sig"].split(SEP) for r in self.conn.execute("SELECT sig FROM episodes WHERE ok=1")]

    def mine_patterns(self, min_support=3, min_len=2, max_len=5):
        cnt = Counter()
        for seq in self._sequences():
            seen = set()
            for n in range(min_len, max_len + 1):
                for i in range(len(seq) - n + 1):
                    seen.add(tuple(seq[i:i + n]))
            cnt.update(seen)
        cand = {p: c for p, c in cnt.items() if c >= min_support}

        def contained(p, q):
            return len(q) > len(p) and any(q[i:i + len(p)] == p for i in range(len(q) - len(p) + 1))
        res = [{"pattern": list(p), "support": c} for p, c in cand.items()
               if not any(contained(p, q) and cand[q] == c for q in cand)]
        return sorted(res, key=lambda x: (-x["support"], -len(x["pattern"])))

    # ---- previsão
    def predict_next(self, history, min_confidence=0.5):
        history = list(history)
        for order in (2, 1):
            if len(history) < order:
                continue
            ctx = history[-order:]
            nxt = Counter()
            for seq in self._sequences():
                for i in range(order, len(seq)):
                    if seq[i - order:i] == ctx:
                        nxt[seq[i]] += 1
            if nxt:
                total = sum(nxt.values())
                pred, c = nxt.most_common(1)[0]
                conf = c / (total + 1)  # penaliza pouca evidência
                cur = self.conn.execute(
                    "INSERT INTO predictions(context,predicted,confidence,created) VALUES(?,?,?,?)",
                    (json.dumps(ctx), pred, conf, self.clock()))
                self.conn.commit()
                return {"id": cur.lastrowid, "prediction": pred, "confidence": round(conf, 4),
                        "evidence": total, "order": order, "suggest": conf >= min_confidence}
        return None

    def resolve_prediction(self, pid, actual):
        r = self.conn.execute("SELECT predicted FROM predictions WHERE id=?", (pid,)).fetchone()
        if not r:
            raise KeyError(pid)
        hit = int(r["predicted"] == actual)
        self.conn.execute("UPDATE predictions SET outcome=? WHERE id=?", (hit, pid))
        self.conn.commit()
        return bool(hit)

    def feedback(self, pid, positive):
        self.conn.execute("UPDATE predictions SET feedback=?, outcome=COALESCE(outcome,?) WHERE id=?",
                          (int(positive), int(positive), pid))
        self.conn.commit()

    # ---- classificador de comandos (aprendizado supervisionado incremental)
    def train_command(self, text, action):
        pred = self.commands.predict(text)  # avaliação prequential: testa antes de treinar
        if pred is not None:
            bump(self.conn, "cmd_seen")
            if pred[0] == action:
                bump(self.conn, "cmd_hit")
        self.commands.partial_fit(text, action)

    def classify_command(self, text, min_prob=0.6):
        p = self.commands.predict(text)
        if not p:
            return None
        return {"action": p[0], "probability": round(p[1], 4), "accepted": p[1] >= min_prob}

    # ---- métricas reais (None quando não há dados; nunca inventadas)
    def metrics(self):
        r = self.conn.execute("SELECT COUNT(outcome) n, COALESCE(SUM(outcome),0) h FROM predictions").fetchone()
        seen, hit = counter(self.conn, "cmd_seen"), counter(self.conn, "cmd_hit")
        return {
            "episodes": self.conn.execute("SELECT COUNT(*) FROM episodes").fetchone()[0],
            "routines": self.conn.execute("SELECT COUNT(*) FROM routines").fetchone()[0],
            "predictions_resolved": r["n"],
            "prediction_accuracy": (r["h"] / r["n"]) if r["n"] else None,
            "command_examples": self.commands.examples(),
            "command_accuracy_prequential": (hit / seen) if seen else None,
        }
