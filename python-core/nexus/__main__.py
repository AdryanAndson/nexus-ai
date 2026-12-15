import argparse
import json
import sys

from . import Nexus


def main(argv=None):
    p = argparse.ArgumentParser("nexus", description="NEXUS AI - núcleo local")
    p.add_argument("--data", default="nexus_data")
    sub = p.add_subparsers(dest="cmd", required=True)
    sub.add_parser("stats")
    a = sub.add_parser("remember"); a.add_argument("kind"); a.add_argument("text")
    a = sub.add_parser("search"); a.add_argument("query")
    a = sub.add_parser("forget"); a.add_argument("query")
    a = sub.add_parser("export"); a.add_argument("path")
    a = sub.add_parser("mode"); a.add_argument("name")
    a = sub.add_parser("allow"); a.add_argument("app"); a.add_argument("--automate", action="store_true")
    a = sub.add_parser("teach"); a.add_argument("task"); a.add_argument("steps_json")
    sub.add_parser("routines")
    a = sub.add_parser("approve"); a.add_argument("name")
    sub.add_parser("audit")
    args = p.parse_args(argv)
    n = Nexus(args.data)
    out = None
    if args.cmd == "stats": out = n.stats()
    elif args.cmd == "remember": out = {"id": n.memory.add(args.kind, args.text)}
    elif args.cmd == "search": out = n.memory.search(args.query)
    elif args.cmd == "forget": out = {"removidas": n.forget(query=args.query)}
    elif args.cmd == "export": out = {"exportadas": len(n.memory.export(args.path))}
    elif args.cmd == "mode": n.guard.set_mode(args.name); out = {"mode": n.guard.mode.name}
    elif args.cmd == "allow": n.guard.allow_app(args.app, True, args.automate); out = {"ok": True}
    elif args.cmd == "teach": out = n.teach(args.task, json.loads(args.steps_json)) or {"rotina": "ainda não (mínimo 3 demonstrações iguais)"}
    elif args.cmd == "routines": out = n.learner.list_routines()
    elif args.cmd == "approve": out = {"aprovada": n.approve_routine(args.name)}
    elif args.cmd == "audit": out = n.audit.recent(20)
    print(json.dumps(out, ensure_ascii=False, indent=2, default=str))


if __name__ == "__main__":
    sys.exit(main())
