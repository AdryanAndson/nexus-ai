"""Embeddings esparsos por hashing (palavras + trigramas de caracteres). Sem dependências, baixo uso de RAM."""
import math
import re
import unicodedata
import zlib

DIM = 2048
_word = re.compile(r"\w+", re.UNICODE)


def _norm(t):
    t = unicodedata.normalize("NFKD", t.lower())
    return "".join(c for c in t if not unicodedata.combining(c))


def words(text):
    return _word.findall(_norm(text))


def features(text):
    out = []
    for w in words(text):
        out.append("w:" + w)
        p = f"^{w}$"
        out.extend("c:" + p[i:i + 3] for i in range(max(1, len(p) - 2)))
    return out


def embed(text):
    v = {}
    for f in features(text):
        h = zlib.crc32(f.encode())
        sign = 1.0 if (h >> 16) & 1 else -1.0
        idx = h % DIM
        v[idx] = v.get(idx, 0.0) + sign
    n = math.sqrt(sum(x * x for x in v.values()))
    return {k: x / n for k, x in v.items()} if n else {}


def cosine(a, b):
    if len(a) > len(b):
        a, b = b, a
    return sum(x * b.get(k, 0.0) for k, x in a.items())
