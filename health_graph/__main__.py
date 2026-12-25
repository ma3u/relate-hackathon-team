"""CLI: python -m health_graph {import,query,list} ...

  python -m health_graph import --db health.rl fixtures/fhir/*.json
  python -m health_graph query --db health.rl trend --param loinc=4548-4
  python -m health_graph list
  python -m health_graph receive --db health.rl      # pair Klarbefund by QR code
  python -m health_graph knowledge --db health.rl    # seed risks, scores, markers, reference ranges, lab names
  python -m health_graph match-name --db health.rl "Chol. ges."   # printed lab name -> LOINC (vector search)
  python -m health_graph scores --db health.rl       # compute risk scores, store them with their inputs
  python -m health_graph anamnesis --db health.rl --plan      # findings in the data, the questions they raise
  python -m health_graph anamnesis --db health.rl --answers answers.json   # store answers (- = stdin)
  python -m health_graph anamnesis --questions       # every question and its answer codes
  python -m health_graph protocols --db health.rl --plan      # LE8, FINDRISC, AUDIT-C, ... prefilled from the data
  python -m health_graph protocols --db health.rl --protocol findrisc --answers a.json   # store one protocol
  python -m health_graph sync --db health.rl       # anamnesis answers both ways with Klarbefund for Mac
"""
import argparse
import sys

from . import bounds, fhir, store
from .queries import QUERIES


def _table(rows: list[dict]) -> str:
    if not rows:
        return "(no rows)"
    cols = list(rows[0])
    cells = [[("" if r[c] is None else str(r[c])) for c in cols] for r in rows]
    widths = [max(len(c), *(len(row[i]) for row in cells)) for i, c in enumerate(cols)]
    line = "+" + "+".join("-" * (w + 2) for w in widths) + "+"
    fmt = lambda vals: "| " + " | ".join(v.ljust(w) for v, w in zip(vals, widths)) + " |"
    return "\n".join([line, fmt(cols), line, *map(fmt, cells), line])


def main(argv=None) -> int:
    ap = argparse.ArgumentParser(prog="health_graph", description=__doc__,
                                 formatter_class=argparse.RawDescriptionHelpFormatter)
    sub = ap.add_subparsers(dest="cmd", required=True)

    imp = sub.add_parser("import", help="import FHIR Bundles into a local .rl store")
    imp.add_argument("--db", required=True)
    imp.add_argument("bundles", nargs="+")

    q = sub.add_parser("query", help="run a named read-only query")
    q.add_argument("--db", required=True)
    q.add_argument("name", choices=sorted(QUERIES))
    q.add_argument("--param", action="append", default=[], metavar="KEY=VALUE")

    rc = sub.add_parser("receive", help="receive reports + Apple Health from Klarbefund (QR pairing)")
    rc.add_argument("--db", required=True)
    rc.add_argument("--port", type=int, default=8787)
    rc.add_argument("--host", help="address to put in the QR code (default: this Mac's Wi-Fi address)")
    rc.add_argument("--rotate", action="store_true", help="new token: phones paired before must scan again")
    rc.add_argument("--qr-png", help="also save the QR code as a PNG (contains the token)")
    rc.add_argument("--print-link", action="store_true", help="also print the pairing link (contains the token)")
    rc.add_argument("--require-mount", action="store_true",
                    help="refuse to start unless the store's folder is a mounted volume (encrypted vault)")

    kn = sub.add_parser("knowledge", help="seed the knowledge layer (idempotent)")
    kn.add_argument("--db", required=True)
    kn.add_argument("--force", action="store_true")

    mn = sub.add_parser("match-name", help="the LOINC codes nearest to a printed lab name (vector search, offline)")
    mn.add_argument("--db", required=True)
    mn.add_argument("name", nargs="+", help="the name as printed, e.g. 'Chol. ges.' or 'GPT (ALAT)'")
    mn.add_argument("-k", type=int, default=5, help="how many codes (default 5)")
    mn.add_argument("--unit", help="the unit printed with it: picks the code for that unit (mmol/L LDL: 22748-8)")
    mn.add_argument("--json", action="store_true")

    sc = sub.add_parser("scores", help="compute risk scores and store them in the graph with their inputs")
    sc.add_argument("--db", required=True)
    sc.add_argument("--smoker", choices=["yes", "no"],
                    help="default: the latest anamnesis answer, else no")
    sc.add_argument("--region", choices=["low", "moderate", "high", "very high"], default="moderate")

    an = sub.add_parser("anamnesis", help="anamnesis from the data: findings, questions, store the answers")
    an.add_argument("--db")
    an.add_argument("--plan", action="store_true", help="the findings, what the data answers, the questions to ask")
    an.add_argument("--json", action="store_true", help="with --plan: print the plan as JSON")
    an.add_argument("--answers", help='JSON {key: code | [codes] | {"codes", "text", "basedOn", "findings"}}, '
                                      'key = question or question@date from the plan, - = stdin')
    an.add_argument("--questions", action="store_true", help="print the questions and answer codes")
    an.add_argument("--show", action="store_true", help="print the latest stored answers")

    pr = sub.add_parser("protocols", help="anamnesis protocols (LE8, FINDRISC, AUDIT-C, ...): prefilled, stored")
    pr.add_argument("--db")
    pr.add_argument("--plan", action="store_true", help="the protocols prefilled from the data, ranked for this person")
    pr.add_argument("--json", action="store_true", help="with --plan: print it as JSON")
    pr.add_argument("--protocol", help="with --answers: the protocol answered (le8, findrisc, audit-c, ...)")
    pr.add_argument("--answers", help='JSON {linkId: code | [codes] | {"codes", "text", "observation"}}, - = stdin')
    pr.add_argument("--seed", action="store_true", help="write the protocols, items and SNOMED codes into the graph")

    sy = sub.add_parser("sync", help="anamnesis answers both ways between the vault and Klarbefund for Mac")
    sy.add_argument("--db", required=True, help="the vault's store")
    sy.add_argument("--helper", help="Klarbefund for Mac's MCP helper (default: in /Applications, or $KLARBEFUND_MCP)")
    sy.add_argument("--dry-run", action="store_true", help="say what would move, move nothing")
    sy.add_argument("--pull-only", action="store_true", help="only from the app into the vault")

    ck = sub.add_parser("check", help="numbers in a paper that must fit each other (p and CI, GRIM, SD, percent)")
    ck.add_argument("--ci", nargs=3, type=float, metavar=("ESTIMATE", "LOW", "HIGH"),
                    help="an effect and its 95%% confidence interval")
    ck.add_argument("--difference", action="store_true", help="the effect is a difference, not a ratio")
    ck.add_argument("--p", type=float, help="the p-value the paper reports for it")
    ck.add_argument("--mean", type=float, help="a mean (GRIM with --n and --decimals; dispersion with --sd)")
    ck.add_argument("--sd", type=float, help="its standard deviation, for a quantity that cannot be negative")
    ck.add_argument("--n", type=int, help="number of people (or values)")
    ck.add_argument("--items", type=int, default=1, help="whole-number items per person, for GRIM")
    ck.add_argument("--decimals", type=int, help="decimals the mean or percentage is printed with")
    ck.add_argument("--count", type=int, help="a count, with --n and --percent")
    ck.add_argument("--percent", type=float, help="the percentage printed for --count of --n")

    sub.add_parser("registry", help="check the graph's trial facts (type, phase, dates) against ClinicalTrials.gov")

    sub.add_parser("list", help="list the named queries")
    args = ap.parse_args(argv)

    if args.cmd == "registry":
        from . import registry
        text, code = registry.report(registry.check())
        print(text)
        return code

    if args.cmd == "check":
        from . import integrity
        findings, done = [], []
        if args.ci:
            est, lo, hi = args.ci
            ratio = not args.difference
            done.append(f"{integrity.format_p(integrity.p_from_ci(est, lo, hi, ratio))} from the interval "
                        "(Altman & Bland)")
            findings += integrity.p_fits(args.p, est, lo, hi, ratio) if args.p is not None else \
                ([] if integrity.ci_centred(est, lo, hi, ratio) else ["the estimate is not in the middle of its interval"])
        if args.mean is not None and args.n and args.decimals is not None and args.sd is None:
            ok = integrity.grim(args.mean, args.n, args.decimals, args.items)
            done.append(f"GRIM: a mean of {args.mean:g} from {args.n} x {args.items} whole numbers is "
                        + ("possible" if ok else "not possible"))
            findings += [] if ok else [f"GRIM: no {args.n} x {args.items} whole numbers have a mean of {args.mean:g}"]
        if args.mean is not None and args.sd is not None:
            findings += integrity.dispersion(args.mean, args.sd, args.n)
            done.append("dispersion checked")
        if args.count is not None and args.n and args.percent is not None:
            ok = integrity.percent_fits(args.count, args.n, args.percent, args.decimals if args.decimals is not None else 1)
            done.append(f"{args.count} of {args.n} is {args.count * 100 / args.n:.2f}%")
            findings += [] if ok else [f"{args.percent:g}% does not fit {args.count} of {args.n}"]
        if not done:
            ap.error("check needs --ci, --mean with --n and --decimals, --mean with --sd, or --count with --n and --percent")
        for line in done:
            print(line)
        print("\n".join(f"LOOK CLOSER: {f}" for f in findings) or "Nothing found.")
        return 1 if findings else 0

    if args.cmd == "sync":
        from . import sync
        helper = sync.AppHelper(args.helper or sync.HELPER)
        try:
            in_app = helper.responses()
            conn = store.connect(args.db, read_only=args.dry_run)
            in_vault = sync.responses([dict(r) for r in conn.execute(sync.RESPONSES)])
            todo = sync.plan(in_app, in_vault)
            to_vault, to_app = todo.to_vault, [] if args.pull_only else todo.to_app
            print(f"app {len(in_app)} responses, vault {len(in_vault)}: "
                  f"{len(to_vault)} to the vault, {len(to_app)} to the app")
            for rid in todo.differ:
                print(f"differs   {rid.split('|')[-2]:22} {rid.split('|')[-1]}  same response, an answer differs; left as is")
            if args.dry_run:
                for r in to_vault:
                    print(f"would     to vault {r.questionnaire:22} {r.authored}  {len(r.own_answers())} answers")
                for r in to_app:
                    print(f"would     to app   {r.questionnaire:22} {r.authored}  {len(r.own_answers())} answers")
            else:
                for line in sync.store_in_vault(conn, store.single_patient(conn), to_vault):
                    print(line)
                for line in sync.send_to_app(helper, to_app):
                    print(line)
            conn.close()
        finally:
            helper.close()
        return 0

    if args.cmd == "list":
        for name, (desc, _) in sorted(QUERIES.items()):
            print(f"{name:11} {desc}")
        return 0

    if args.cmd == "receive":
        from .receiver import serve
        serve(args.db, port=args.port, rotate=args.rotate, host=args.host, qr_png=args.qr_png,
              print_link=args.print_link, require_mount=args.require_mount)
        return 0

    if args.cmd == "knowledge":
        from . import knowledge
        conn = store.connect(args.db)
        store.init_schema(conn)
        counts = knowledge.seed(conn, force=args.force)
        print("knowledge:", ", ".join(f"{k}={v}" for k, v in counts.items()) or "already current")
        from . import labnames
        print("lab names:", ", ".join(f"{k}={v}" for k, v in labnames.seed(conn).items()))
        conn.close()
        return 0

    if args.cmd == "match-name":
        import json
        from . import labnames
        conn = store.connect(args.db, read_only=True)
        name = " ".join(args.name)
        try:
            found = labnames.match(conn, name, k=args.k, unit=args.unit)
        except Exception as e:  # a store from before the lab names: no vector index yet
            conn.close()
            print(f"no lab names in {args.db} ({e}); run: python -m health_graph knowledge --db {args.db}")
            return 1
        conn.close()
        if args.json:
            print(json.dumps({"name": name, "normalized": labnames.normalize(name), "matches": found},
                             ensure_ascii=False, indent=1))
        else:
            print(f"{name!r} (normalized {labnames.normalize(name)!r}), confident from {labnames.CONFIDENT}:")
            print(_table([{"loinc": r["loinc"], "score": f"{r['score']:.3f}" + ("" if r["confident"] else " ?"),
                           "nearest name": r["nearestName"], "display": r["display"],
                           "ranges": r["ranges"], "risks": ", ".join(r["risks"]), "your values": r["values"]}
                          for r in found]))
            for r in found:
                if "unitCodeFor" in r:
                    print(f"{r['loinc']}: the code for {args.unit}, in place of {r['unitCodeFor']} "
                          "(same analyteKey in the reference ranges)")
        return 0 if found and found[0]["confident"] else 1

    if args.cmd == "protocols":
        import json
        from . import protocols
        if not args.db:
            for p in protocols.PROTOCOLS:
                print(f"{p['id']:14} {p['name']} ({p.get('year')}): {len(p['items'])} items, "
                      f"risks {', '.join(p['risks'])}")
            return 0
        conn = store.connect(args.db)
        store.init_schema(conn)
        try:
            if args.seed:
                print("protocols:", ", ".join(f"{k}={v}" for k, v in protocols.seed(conn).items()))
            if args.answers:
                if not args.protocol:
                    print("--answers needs --protocol")
                    return 2
                raw = sys.stdin.read() if args.answers == "-" else open(args.answers, encoding="utf-8").read()
                pid = conn.execute("MATCH (p:Patient) RETURN p.id AS id").single()["id"]
                counts = protocols.store_response(conn, pid, args.protocol, json.loads(raw), source="cli")
                print(f"{args.protocol}: {counts['answers']} answers stored"
                      + (f", score {counts['score']:g} ({counts['band']})" if counts["score"] is not None else
                         f" ({counts['band']})" if counts["band"] else ""))
            if args.plan:
                plan = protocols.plan(conn)
                if args.json:
                    print(json.dumps(plan, indent=2, ensure_ascii=False))
                else:
                    for p in plan["protocols"]:
                        sc = p["score"] or {}
                        state = (f"score {sc['value']:g}" + (f" ({sc['band']})" if sc.get("band") else
                                 f", {len(sc.get('missing', []))} to answer") if sc.get("value") is not None
                                 else sc.get("band") or "")
                        print(f"{p['name']}: {p['prefilled']} of {len(p['items'])} prefilled; {state}")
                        for why in p["forYou"]:
                            print(f"  for you: {why}")
                        for it in p["items"]:
                            if it["prefilled"]:
                                print(f"  {it['linkId']}: {it['prefilled']['code']} ({it['prefilled']['text']})")
        finally:
            conn.close()
        return 0

    if args.cmd == "anamnesis":
        import json
        from . import anamnesis
        if args.questions or not args.db:
            for it in anamnesis.ITEMS:
                opts = ", ".join(f"{c}{'*' if f else ''}" for c, _, f in it["options"])
                print(f"{it['linkId']:17} {it['text']}\n{'':17} [{opts}]{' (several)' if it['multiple'] else ''}"
                      f"  risks: {', '.join(it['risks'])}")
            print("* = a known risk factor")
            return 0
        if args.plan:
            conn = store.connect(args.db, read_only=True)
            plan = anamnesis.plan(conn)
            conn.close()
            if args.json:
                print(json.dumps(plan, ensure_ascii=False, indent=1))
                return 0
            for f in plan["findings"]:
                vals = "; ".join(f"{v['name']} {v['comparator'] or ''}{v['value']} {v['unit']} ({v['date']}, {v['trigger']})"
                                 for v in f["values"]) or json.dumps(f["detail"], ensure_ascii=False)
                print(f"finding  {f['id']:16} {vals}")
                for test in f["tests"]:
                    print(f"test     {f['id']:16} {test}")
            for k in plan["known"]:
                print(f"known    {k['fact']:16} {k['detail']}")
            for r in plan["rechecks"]:
                print(f"recheck  {r['name']:16} {r['date']} ({r['flag']}, {r['ageDays']} days old)")
            for u in plan["unjudged"]:
                print(f"unjudged {u['name']:16} {u['comparator']}{u['value']:g} {u['unit']} ({u['date']}): "
                      f"{bounds.CANNOT}")
            for s in plan["skipped"]:
                print(f"skip     {s['key']:16} {s['reason'][:100]}")
            for q in plan["questions"]:
                print(f"ask      {q['key']:16} {q['text']}  [{', '.join(o['code'] for o in q['options'])}]")
            return 0
        conn = store.connect(args.db)
        store.init_schema(conn)
        found = list(conn.execute("MATCH (p:Patient) RETURN p.id AS id"))
        if len(found) != 1:
            print(f"expected one patient in the graph, found {len(found)}")
            return 1
        pid = found[0]["id"]
        if args.answers:
            raw = sys.stdin.read() if args.answers == "-" else open(args.answers, encoding="utf-8").read()
            counts = anamnesis.store_response(conn, pid, json.loads(raw))
            print(f"anamnesis: {counts['answers']} answers stored, {counts['riskFactors']} of them risk factors")
        else:
            n = anamnesis.seed(conn)
            print(f"anamnesis: questionnaire seeded ({n} question-risk links)")
        if args.show:
            for link_id, a in anamnesis.latest_answers(conn, pid).items():
                print(f"{link_id:22} {', '.join(a['labels'] or [])}{' / ' + a['text'] if a['text'] else ''}"
                      f"{'  (risk factor)' if a['riskFactor'] else ''}")
        conn.close()
        return 0

    if args.cmd == "scores":
        import datetime as dt
        from . import knowledge, risk
        conn = store.connect(args.db)
        store.init_schema(conn)
        knowledge.seed(conn)
        found = list(conn.execute("MATCH (p:Patient) RETURN p.id AS id, p.birthYear AS y, p.gender AS g"))
        p = found[0] if len(found) == 1 else None
        if not p:
            print("no patient in the graph")
            return 1
        age = dt.date.today().year - p["y"] if p["y"] else None
        said = None
        if args.smoker is None:
            from . import anamnesis
            said = anamnesis.latest_answers(conn, p["id"]).get("smoking")
            args.smoker = "yes" if said and "current" in (said["codes"] or []) else "no"
            print(f"smoking: {args.smoker} ({'from the anamnesis' if said else 'no anamnesis answer, assumed'})")
        for old in knowledge.drop_scores_from_limits(conn, p["id"]):
            print(f"{old}: the stored result took a limit for an exact value, removed")
        stored = 0
        for s in risk.compute_scores(conn, age, p["g"], args.smoker == "yes", args.region):
            if s.id and s.comparator:  # the graph stores numbers, and this one is only a limit
                print(f"{s.name}: {s.comparator}{s.value:.2f}, only a limit, not stored")
            elif s.id and s.value is not None:
                n = knowledge.store_score(conn, p["id"], s.id, s.value, s.band, s.light, s.observations,
                                          f"age {age}, {p['g']}, smoking {args.smoker}", s.note,
                                          dt.datetime.now(dt.timezone.utc).isoformat(timespec="seconds"))
                if said and s.id == "score2":  # SCORE2 used the smoking answer: link it as an input
                    conn.execute(anamnesis.LINK_SCORE_ANSWER, {"scoreId": f"{p['id']}-score2", "answerId": said["id"]})
                print(f"{s.name}: stored, from {n} values")
                stored += 1
        conn.close()
        print(f"{stored} scores stored")
        return 0

    if args.cmd == "import":
        conn = store.connect(args.db)
        store.init_schema(conn)
        for path in args.bundles:
            parsed = fhir.parse_bundle(fhir.load_bundle(path))
            n = store.import_report(conn, parsed)
            ready = sum(o["hubEligible"] for o in parsed.observations)
            print(f"{path}: report {parsed.report_id}, {n} values ({ready} Hub-ready)")
        counts = store.omop_transform(conn)
        print("OMOP:", ", ".join(f"{k}={v}" for k, v in counts.items()))
        conn.close()
        return 0

    params = dict(p.split("=", 1) for p in args.param)
    conn = store.connect(args.db, read_only=True)
    rows = [dict(r) for r in conn.execute(QUERIES[args.name][1], params)]
    conn.close()
    print(_table(rows))
    return 0


if __name__ == "__main__":
    sys.exit(main())
