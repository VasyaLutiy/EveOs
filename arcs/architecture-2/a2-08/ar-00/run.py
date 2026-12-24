"""Offline analysis of the two flight recordings and assembly of the AR-00 demo."""
import csv
import itertools
import json
import os
from pathlib import Path
import statistics
import subprocess
import tempfile

from extract import HERE, LOG, episode

ROOT = HERE.parents[3]
HEADINGS = list(itertools.product((-150, 0, 150), (-400, 0, 400)))
DELAYS = (2, 5, 11)
GRID = list(itertools.product((1800, 2100, 2400, 2700),
                              (1000, 1500, 2000, 3000, 4000, 5000, 6000), (3000, 6000, 9000)))


def check(ok, detail):
    if not ok:
        raise ValueError(detail)


def build(temp):
    compiler = Path(os.environ["WINDIR"]) / "Microsoft.NET/Framework64/v4.0.30319/csc.exe"
    exe = temp / "OfflineArena.exe"
    subprocess.run([compiler, "/nologo", "/warnaserror+", "/optimize+", "/define:LAB_OFFLINE",
                    "/r:System.Numerics.dll", "/r:System.Web.Extensions.dll", "/out:" + str(exe),
                    ROOT / "src/Core/Json.cs", ROOT / "src/Reflexes/Combat/CombatReflex.cs",
                    HERE / "Arena.cs"], check=True)

    def run(specs):
        data = "".join(json.dumps(spec) + "\n" for spec in specs)
        process = subprocess.run([exe], input=data, text=True, stdout=subprocess.PIPE, check=True)
        results = [json.loads(line) for line in process.stdout.splitlines()]
        check(len(specs) == len(results), "incomplete simulation batch")
        return results
    return run


def recording(log, first, last):
    rows = []
    for item in episode(log, first, last):
        # Start of capture is inferred. The observation was logged after analysis.
        lag = int(item["capture_ms"]) + int(item["analysis_ms"])
        if not rows:
            shift = lag
        ms = item["observed_ms"] + shift - lag
        check(not rows or ms > rows[-1]["ms"], "capture order")
        matches = [s.split("/") for s in item["contacts"].split() if s.split("/")[1] == "BloodHerald"]
        check(len(matches) == 1 and item["on"] == "BloodHerald", "ambiguous track")
        _, _, distance, radial = matches[0]
        rows.append(dict(ms=ms, frame=item["frame"], read=item["observed_ms"]+shift,
                         result=item["result_ms"]+shift, outcome=item["result"], mode=item["mode"],
                         distance=int(distance) if distance else None, radial=int(radial) if radial else None))
    check(rows[0]["frame"] == first and rows[-1]["frame"] == last, "incomplete fixture")
    return rows


def scenario(start, params, heading, times, commands, **extra):
    speed, tau, width = params
    npc, tangent = heading
    return dict(speed=speed, tauMs=tau, width=width, npcV=npc, tangent=tangent,
                distance=start["distance"], radial=start["radial"], mode=start["mode"],
                times=sorted(set(times)), commands=commands, **extra)


def commands(rows, end):
    return [dict(ms=r["result"], key=r["outcome"]) for r in rows
            if r["outcome"] in ("Q", "W", "E") and r["result"] <= end]


def metrics(trace, observed):
    predicted = {r["ms"]: r for r in trace}
    stats = {}
    for key in ("distance", "radial"):
        errors = [abs(predicted[r["ms"]][key]-r[key]) for r in observed if r[key] is not None]
        stats[key] = round(statistics.mean(errors), 2)
        stats[key+"_n"] = len(errors)
    return stats


def linear(start, observed):
    return [dict(ms=r["ms"], distance=max(0, start["distance"]+start["radial"]*r["ms"]/1000),
                 radial=start["radial"]) for r in observed]


def fit(run, train):
    # One shared fit across all hidden headings. Never tune to the withheld outcomes.
    times = [r["ms"] for r in train]
    actions = commands(train, times[-1])
    check([a["key"] for a in actions] == ["W", "Q"], "training includes the fork")
    specs = [scenario(train[0], p, h, times, actions) for p in GRID for h in HEADINGS]
    scores = []
    iterator = iter(run(specs))
    for p in GRID:
        errors = [metrics(next(iterator)["trace"], train[1:]) for _ in HEADINGS]
        loss = statistics.mean(e["distance"]/1000 + e["radial"]/500 for e in errors)
        scores.append((loss, p))
    return min(scores)[1]


def test_physics(run, params):
    zero = dict(distance=15000, radial=0, mode="E")
    times = list(range(0, 10001, 100))
    cases = [scenario(dict(zero, mode=k), params, (0, 0), times, []) for k in "QWE"]
    cases += [scenario(dict(zero, distance=30000), params, (0, 0), times, []),
              scenario(zero, params, (0, 0), times, [dict(ms=1000, key="Q")]),
              scenario(dict(zero, mode="W"), params, (0, 0), times, [], step=10)]
    q, w, e, rest, turn, fine = [r["trace"] for r in run(cases)]
    check(q[5]["radial"] < 0 < e[5]["radial"] and w[5]["y"] > 0, "direction")
    check(all(r["distance"] == 30000 and r["speed"] == 0 for r in rest), "keep equilibrium")
    check(turn[10]["radial"] == e[10]["radial"] and 0 < turn[11]["radial"] < turn[10]["radial"],
          "instantaneous reversal")
    check(all(0 <= r["speed"] <= params[0] for t in [q, w, e, turn] for r in t), "speed bound")
    delta = max(abs(a["distance"]-b["distance"]) for a, b in zip(w, fine))
    check(delta < 100, "integration step too coarse")
    return round(delta, 2)


def analyze(run):
    rows = recording(LOG, 39, 131)
    train = [r for r in rows if r["frame"] <= 74]
    params = fit(run, train)
    delta = test_physics(run, params)
    fork = train[-1]["result"]
    check(fork == 8316, "unexpected fork")
    horizon = fork + 12000
    observed = [r for r in rows if r["ms"] <= horizon]
    follow = [r for r in observed if r["ms"] > fork]
    actions = commands(observed, horizon)
    check(actions == [{"ms":1274,"key":"W"},{"ms":6173,"key":"Q"},{"ms":8316,"key":"W"}],
          "unexpected command sequence")
    # Keep sample clocks identical even when one branch has no action at the fork.
    times = sorted(set([r["ms"] for r in observed] + list(range(0, horizon, 100))
                       + [a["ms"] for a in actions] + [fork+i*1000 for i in range(13)]))
    specs = [scenario(rows[0], params, h, times, cmds) for h in HEADINGS
             for cmds in (actions, actions[:-1])]
    runs = run(specs)
    delayed = iter(run([scenario(rows[0], params, h, times,
                                 actions[:-1] + [dict(ms=fork+delay*1000, key="W")])
                        for h in HEADINGS for delay in DELAYS]))
    center = HEADINGS.index((0, 0))
    check(runs[2*center] == run([specs[2*center]])[0], "non-deterministic replay")
    branches = []
    for i, heading in enumerate(HEADINGS):
        w, q = (r["trace"] for r in runs[2*i:2*i+2])
        check(all(a == b for a, b in zip(w, q) if a["ms"] < fork), "future command leaked")
        j = times.index(fork)
        check(all(w[j][k] == q[j][k] for k in ("x","y","radial","speed")), "fork state")
        check(w[j]["mode"] == "W" and q[j]["mode"] == "Q", "fork command")
        check(w[j+1]["radial"] != q[j+1]["radial"], "no response")
        waits = {}
        for delay in DELAYS:
            lagged = next(delayed)["trace"]
            cutoff = times.index(fork + delay*1000)
            check(lagged[:cutoff] == q[:cutoff] and lagged[cutoff]["mode"] == "W"
                  and lagged[cutoff]["distance"] == q[cutoff]["distance"], "late command")
            waits[str(delay)] = lagged
        branches.append(dict(npcV=heading[0], tangent=heading[1], W=w, Q=q, waits=waits,
                             train=metrics(w, train[1:]), continuation=metrics(w, follow)))
    # Validate another flight from one initial state, no position resets.
    other = [r for r in recording(LOG.with_name("live-44.log"), 16, 57) if r["ms"] <= 12000]
    check(all(r["mode"] == "E" for r in other) and not commands(other, other[-1]["ms"]), "validation mode")
    eval_specs = [scenario(other[0], params, h, [r["ms"] for r in other], []) for h in HEADINGS]
    validation = run(eval_specs)
    for branch, result in zip(branches, validation):
        branch["independent"] = metrics(result["trace"], other[1:])
    shadow = run([scenario(rows[0], params, (0, 0), times, [], reflex=True)])[0]
    check(len(shadow["decisions"]) > 0 and any(r["reason"] == "confirmed" for r in shadow["decisions"]),
          "no controller feedback")
    by_ms = {r["ms"]: r for r in shadow["trace"]}
    for d in shadow["decisions"]:
        if d["captured"] in by_ms:
            check(abs(by_ms[d["captured"]]["distance"] - d["distance"]) <= .51, "stale sensor")
    return dict(params=dict(speed=params[0], tauMs=params[1], width=params[2]), stepError=delta,
                fork=fork, end=horizon, observed=observed, commands=actions, branches=branches, shadow=shadow,
                center=center, validation=other, validationTrace=validation[center]["trace"],
                baseline=metrics(linear(other[0], other), other[1:]))


def save_csv(name, records):
    with (HERE / name).open("w", encoding="utf-8", newline="") as target:
        writer = csv.DictWriter(target, list(records[0]), lineterminator="\n")
        writer.writeheader()
        writer.writerows(records)


def export(data):
    print("Fitted parameters", data["params"], "step sensitivity (m)", data["stepError"])
    comparisons = []
    for b in data["branches"]:
        record = dict(npcV=b["npcV"], tangent=b["tangent"])
        for k in ("train", "continuation", "independent"):
            for field in ("distance", "radial"):
                record[k+"_"+field+"_mae"] = b[k][field]
        for delay in (2, 5, 10, 12):
            for mode in ("W", "Q"):
                row = next(r for r in b[mode] if r["ms"] == data["fork"] + delay*1000)
                record[mode+"_"+str(delay)+"s_m"] = row["distance"]
        comparisons.append(record)
    save_csv("comparison.csv", comparisons)
    delays = []
    for b in data["branches"]:
        for delay, trace in [("0", b["W"]), *b["waits"].items(), ("never", b["Q"])]:
            segment = [r for r in trace if r["ms"] >= data["fork"]]
            in_band = sum(end["ms"]-start["ms"] for start, end in zip(segment, segment[1:])
                          if 13000 <= start["distance"] <= 18000)
            delays.append(dict(npcV=b["npcV"], tangent=b["tangent"], delay_s=delay,
                               min_m=min(r["distance"] for r in segment), final_m=segment[-1]["distance"],
                               in_band_ms=in_band))
    save_csv("delays.csv", delays)
    save_csv("controller.csv", data["shadow"]["decisions"])
    save_csv("timeline.csv", data["observed"])
    center = data["center"]
    print("Central case", comparisons[center])
    print("Independent linear baseline", data["baseline"])
    print("Control sample counts", data["branches"][center]["independent"])
    print("Virtual commands", [(r["apply"],r["proposed"]) for r in data["shadow"]["decisions"] if r["apply"]])
    validation_rows = []
    for actual, sim, base in zip(data["validation"], data["validationTrace"],
                                 linear(data["validation"][0], data["validation"])):
        validation_rows.append(dict(frame=actual["frame"], ms=actual["ms"], observed_m=actual["distance"],
                                    model_m=sim["distance"], linear_m=round(base["distance"], 2),
                                    observed_mps=actual["radial"], model_mps=sim["radial"]))
    save_csv("validation.csv", validation_rows)
    for k in ("comparison", "delays", "controller", "timeline", "validation"):
        print("wrote", k+".csv")
    template = HERE / "viewer.html.in"
    page = template.read_text(encoding="utf-8")
    encoded = json.dumps(data, ensure_ascii=True, separators=(",", ":")).replace("<", r"\u003c")
    check(page.count("__LAB_DATA__") == 1, "viewer placeholder")
    (HERE / "laboratory.html").write_text(page.replace("__LAB_DATA__", encoded), encoding="utf-8")
    print("wrote laboratory.html")


if __name__ == "__main__":
    with tempfile.TemporaryDirectory(prefix="EveOS-AR00-") as temp:
        export(analyze(build(Path(temp))))
