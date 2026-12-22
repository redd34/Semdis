"""Builds site/index.html, site/assets/verdicts.js and report.md from results.json. Run: python3 build.py"""
import html, json, pathlib

here = pathlib.Path(__file__).parent
results = json.loads((here / "results.json").read_text())
entries = {e["id"]: e for t in results["teams"] for e in t["entries"]}
verdicts = [{v["id"]: v for v in j["verdicts"]} for j in results["judges"]]
KEYS = [("evidence", "Evidence"), ("userValue", "User value"), ("goalFit", "Fit with the goal"), ("valueForEffort", "Value for effort")]

# id: (short title, final call, group, my check)
FINAL = {
 "t3-e3": ("README quickstart does not compile", "Fix now", "fix", "Built it from an empty project against preview.2: CS0234, as reported. With the missing file and using directive it prints the expected line."),
 "t3-e1": ("Observe never shows which cached question matched", "Fix now", "fix", "Confirmed on preview.2 and on main. The 17-line patch reports the matched question, and nothing when CaptureText is off."),
 "t1-e1": ("A wrong chat answer cannot be removed", "Fix now, you choose how", "fix", "Confirmed, and I tried the fix: with the scope on the outcome, RemoveAsync works and the next request gets the corrected answer. But the source says the scope is left out of the outcome deliberately, which neither the team nor the judges mentioned. So this needs your decision. Team 5 found the same defect (t5-e3)."),
 "t3-e2": ("One-line setup throws with OpenAI and Ollama", "Fix now", "fix", "Confirmed with both real adapters, with no request sent. Create(name, configure) already accepts the vector size, so a better message and a README line fix most of it."),
 "t4-e1": ("Conformance kit passes stores that serve purged answers", "Fix now", "fix", "Confirmed: four broken stores pass all 53 tests, and each new test catches one. Worth doing before the next database store is written."),
 "t6-e1": ("Name the request field that splits the chat cache", "Idea 2", "build", "The spike works: a clock in the system prompt takes hits from 49 of 49 to 0 of 49, and the counter names system.text. The warning itself is not built yet."),
 "t5-e1": ("Semantic Kernel calls never hit the cache", "Fix next", "fix", "Confirmed for all three ways of passing a Kernel. Start with the one-line warning; the adapter can follow."),
 "t6-e2": ("Say why a lookup missed", "Idea 3, redesigned", "build", "The team's benchmark was wrong: its probe hit, so the second search never ran. With a real miss, the cost doubles, from 11 to 24 ms at 100,000 entries. Explaining a sample of misses keeps most of the value for little cost."),
 "t1-e2": ("Code that differs only in indentation is an exact hit", "Fix, needs your yes", "fix", "Confirmed, even with the strictest Serve threshold. Collapsing white space was chosen in ADR 0006, so changing it is your decision."),
 "t6-e3": ("Record traffic, replay it at other thresholds", "Later", "later", "The spike works, and replay matches the live hit count (112). Fixing t3-e1 first gives teams the matched pairs without a new package."),
 "t2-e2": ("PostgreSQL: keep vectors in the row", "Idea 1, build first", "build", "I measured it after judging: about 3 to 5 times faster lookups in all four setups, and no visible change in write time. Judge 1 feared a slowdown at 1,536 dimensions; it was 3.1 times faster."),
 "t4-e2": ("Docs sample eviction policy leaks removed answers", "Fix the docs only", "fix", "The leak is real: 200 MB held for a 1 MB cache. The proposed new API is not needed: judge 1's version with WeakReference uses today's public API and leaks nothing. I ran it."),
 "t2-e1": ("An exact hit can wait for another caller's scan", "Correct the docs now", "fix", "Measured: with a writer active, p99 was 0.4 and 6.9 ms in two runs, and under 0.01 ms with the patch. The patch changes the frozen engine and an eviction rule, so it should wait for the redesign."),
 "t4-e3": ("Conformance kit for vector indexes", "Later", "later", "The spike works. Few people write an index today, and the interface is still experimental."),
 "t5-e2": ("OpenAI-compatible gateway", "Not now", "later", "The demo works, but fields it does not translate are dropped, and most SDK calls leave out temperature, which Semdis bypasses by default. In practice this is a large, permanent commitment."),
 "t1-e3": ("Paid answer lost when the caller cancels", "Rejected", "rejected", "The behaviour is real, but it is documented and tested: your own cancellation token cancels the request. Both judges rejected it."),
}
TWIN = {"t1-e1": "t5-e3"}  # judge 1 kept t1-e1 and judge 2 kept t5-e3; each score comes from the copy that judge kept

rows = []
for id_, (title, call, group, check) in FINAL.items():
    pair = [verdicts[0][id_], verdicts[1][TWIN.get(id_, id_)]]
    avg = [sum(v[k] for k, _ in KEYS) / 4 for v in pair]
    rows.append(dict(id=id_, title=title, call=call, group=group, check=check, kind=entries[id_]["kind"], size=entries[id_]["size"], engine=entries[id_]["needsEngineDecision"],
                     team=entries[id_]["teamName"], j1=avg[0], j2=avg[1], avg=sum(avg) / 2, gap=abs(avg[0] - avg[1]),
                     scores=[[v[k] for k, _ in KEYS] for v in pair], lines=[v["reasoning"] for v in pair]))
rows.sort(key=lambda r: (r["group"] == "rejected", -r["avg"], r["gap"]))
for n, r in enumerate(rows, 1):
    r["rank"] = n

two = lambda x: f"{x:.2f}"
esc = html.escape

# Banners on the entry pages
banner = {r["id"]: {"headline": f"{r['call']}. Judges: {two(r['j1'])} and {two(r['j2'])} out of 10", "detail": r["check"]} for r in rows}
banner["t5-e3"] = {"headline": "Same defect as t1-e1, counted once", "detail": "Judge 1 kept t1-e1 and judge 2 kept this one. See t1-e1 for the final call. New here: letting the app set tags and expiry per request."}
(here / "site/assets/verdicts.js").write_text("window.VERDICTS = " + json.dumps(banner, indent=1) + ";\n")

tr = "\n".join(f"<tr><td>{r['rank']}</td><td><a href=\"{r['id']}.html\">{esc(r['title'])}</a>{' (also <a href=\"t5-e3.html\">t5-e3</a>)' if r['id'] in TWIN else ''}</td><td>{r['kind'].title()}</td><td>{r['size']}</td>"
               f"<td class=num>{two(r['j1'])}</td><td class=num>{two(r['j2'])}</td><td class=num><strong>{two(r['avg'])}</strong></td><td>{esc(r['call'])}</td></tr>" for r in rows)
page = (here / "index.template.html").read_text().replace("/*ROWS*/", json.dumps(rows)).replace("/*KEYS*/", json.dumps([k for _, k in KEYS])).replace("<!--TABLE-->", tr)
(here / "site/index.html").write_text(page)

md = "\n".join(f"| {r['rank']} | {r['id']}{' + ' + TWIN[r['id']] if r['id'] in TWIN else ''} | {r['title']} | {r['kind']} | {r['size']} | {two(r['j1'])} | {two(r['j2'])} | {two(r['avg'])} | {r['call']} |" for r in rows)
checks = "\n".join(f"- **{r['id']} {r['title']}** ({r['call']}): {r['check']}" for r in rows)
lines = "\n".join(f"- **{r['id']}** J1 {r['scores'][0]}: {r['lines'][0]}\n  J2 {r['scores'][1]}: {r['lines'][1]}" for r in rows)
dropped = "\n".join(f"\n**Team {t['team']}, {t['name']}**\n" + "\n".join("- " + d for d in t["dropped"]) for t in results["teams"])
(here / "report.md").write_text((here / "report.template.md").read_text().replace("<!--TABLE-->", md).replace("<!--CHECKS-->", checks).replace("<!--LINES-->", lines).replace("<!--DROPPED-->", dropped))
for r in rows:
    print(r["rank"], r["id"], two(r["j1"]), two(r["j2"]), two(r["avg"]), two(r["gap"]), r["call"])
