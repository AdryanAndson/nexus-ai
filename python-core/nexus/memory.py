import json
import time

from .embed import cosine, embed

KINDS = ("short_term", "long_term", "episodic", "semantic")


class MemoryStore:
    def __init__(self, conn, clock=time.time):
        self.conn, self.clock = conn, clock

    @staticmethod
    def _row(r, score=None):
        d = {"id": r["id"], "kind": r["kind"], "content": r["content"], "tags": json.loads(r["tags"]),
             "importance": r["importance"], "created": r["created"], "updated": r["updated"],
             "expires": r["expires"]}
        if score is not None:
            d["score"] = round(score, 4)
        return d

    def add(self, kind, content, tags=(), importance=0.5, ttl=None):
        if kind not in KINDS:
            raise ValueError(f"tipo inválido: {kind}")
        content = (content or "").strip()
        if not content:
            raise ValueError("conteúdo vazio")
        now = self.clock()
        expires = now + (ttl if ttl is not None else 86400) if kind == "short_term" else None
        cur = self.conn.execute(
            "INSERT INTO memories(kind,content,tags,importance,created,updated,expires,vec) VALUES(?,?,?,?,?,?,?,?)",
            (kind, content, json.dumps(list(tags)), float(importance), now, now, expires,
             json.dumps(embed(content))))
        self.conn.commit()
        return cur.lastrowid

    def get(self, mid):
        r = self.conn.execute("SELECT * FROM memories WHERE id=?", (mid,)).fetchone()
        return self._row(r) if r else None

    def update(self, mid, content=None, tags=None, importance=None):
        cur = self.get(mid)
        if not cur:
            return False
        content = cur["content"] if content is None else content.strip()
        if not content:
            raise ValueError("conteúdo vazio")
        tags = cur["tags"] if tags is None else list(tags)
        imp = cur["importance"] if importance is None else float(importance)
        self.conn.execute("UPDATE memories SET content=?,tags=?,importance=?,updated=?,vec=? WHERE id=?",
                          (content, json.dumps(tags), imp, self.clock(), json.dumps(embed(content)), mid))
        self.conn.commit()
        return True

    def delete(self, mid):
        n = self.conn.execute("DELETE FROM memories WHERE id=?", (mid,)).rowcount
        self.conn.commit()
        return n > 0

    def _live(self, kind=None):
        q, a = "SELECT * FROM memories WHERE (expires IS NULL OR expires>?)", [self.clock()]
        if kind:
            q += " AND kind=?"
            a.append(kind)
        return self.conn.execute(q, a).fetchall()

    def list(self, kind=None, limit=100):
        return [self._row(r) for r in self._live(kind)][:limit]

    def count(self, kind=None):
        return len(self._live(kind))

    def search(self, query, kind=None, k=5, min_score=0.15):
        qv = embed(query)
        scored = []
        for r in self._live(kind):
            s = cosine(qv, {int(i): w for i, w in json.loads(r["vec"]).items()})
            if s >= min_score:
                scored.append((s, r))
        scored.sort(key=lambda x: (-x[0], -x[1]["importance"]))
        return [self._row(r, s) for s, r in scored[:k]]

    def forget(self, query=None, tag=None, kind=None, threshold=0.3):
        """Exclui memórias por busca semântica, tag e/ou tipo. Exige ao menos um critério."""
        if not (query or tag or kind):
            raise ValueError("informe query, tag ou kind")
        ids = []
        qv = embed(query) if query else None
        for r in self.conn.execute("SELECT * FROM memories" + (" WHERE kind=?" if kind else ""),
                                   (kind,) if kind else ()).fetchall():
            if tag and tag not in json.loads(r["tags"]):
                continue
            if qv is not None and cosine(qv, {int(i): w for i, w in json.loads(r["vec"]).items()}) < threshold:
                continue
            ids.append(r["id"])
        self.conn.executemany("DELETE FROM memories WHERE id=?", [(i,) for i in ids])
        self.conn.commit()
        return len(ids)

    def export(self, path=None):
        data = [self._row(r) for r in self._live()]
        if path:
            with open(path, "w", encoding="utf-8") as f:
                json.dump(data, f, ensure_ascii=False, indent=2)
        return data

    def consolidate(self, dup_threshold=0.95):
        """Remove expiradas e funde duplicatas quase idênticas (mantém a mais importante)."""
        expired = self.conn.execute("DELETE FROM memories WHERE expires IS NOT NULL AND expires<=?",
                                    (self.clock(),)).rowcount
        rows = self.conn.execute("SELECT * FROM memories ORDER BY importance DESC, id").fetchall()
        vecs = {r["id"]: {int(i): w for i, w in json.loads(r["vec"]).items()} for r in rows}
        removed, kept = set(), []
        for r in rows:
            dup = next((k for k in kept if k["kind"] == r["kind"]
                        and cosine(vecs[k["id"]], vecs[r["id"]]) >= dup_threshold), None)
            if dup:
                removed.add(r["id"])
                self.conn.execute("UPDATE memories SET importance=MIN(1.0, importance+0.05) WHERE id=?", (dup["id"],))
            else:
                kept.append(r)
        self.conn.executemany("DELETE FROM memories WHERE id=?", [(i,) for i in removed])
        self.conn.commit()
        return {"expired": expired, "merged": len(removed)}
