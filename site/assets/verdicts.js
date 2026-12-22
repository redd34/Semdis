window.VERDICTS = {
 "t3-e3": {
  "headline": "Fix now. Judges: 8.25 and 9.00 out of 10",
  "detail": "Built it from an empty project against preview.2: CS0234, as reported. With the missing file and using directive it prints the expected line."
 },
 "t3-e1": {
  "headline": "Fix now. Judges: 8.50 and 8.50 out of 10",
  "detail": "Confirmed on preview.2 and on main. The 17-line patch reports the matched question, and nothing when CaptureText is off."
 },
 "t1-e1": {
  "headline": "Fix now, you choose how. Judges: 8.50 and 8.25 out of 10",
  "detail": "Confirmed, and I tried the fix: with the scope on the outcome, RemoveAsync works and the next request gets the corrected answer. But the source says the scope is left out of the outcome deliberately, which neither the team nor the judges mentioned. So this needs your decision. Team 5 found the same defect (t5-e3)."
 },
 "t3-e2": {
  "headline": "Fix now. Judges: 8.00 and 8.50 out of 10",
  "detail": "Confirmed with both real adapters, with no request sent. Create(name, configure) already accepts the vector size, so a better message and a README line fix most of it."
 },
 "t4-e1": {
  "headline": "Fix now. Judges: 8.50 and 7.25 out of 10",
  "detail": "Confirmed: four broken stores pass all 53 tests, and each new test catches one. Worth doing before the next database store is written."
 },
 "t6-e1": {
  "headline": "Idea 2. Judges: 7.25 and 8.25 out of 10",
  "detail": "The spike works: a clock in the system prompt takes hits from 49 of 49 to 0 of 49, and the counter names system.text. The warning itself is not built yet."
 },
 "t5-e1": {
  "headline": "Fix next. Judges: 7.00 and 7.75 out of 10",
  "detail": "Confirmed for all three ways of passing a Kernel. Start with the one-line warning; the adapter can follow."
 },
 "t6-e2": {
  "headline": "Idea 3, redesigned. Judges: 6.50 and 7.50 out of 10",
  "detail": "The team's benchmark was wrong: its probe hit, so the second search never ran. With a real miss, the cost doubles, from 11 to 24 ms at 100,000 entries. Explaining a sample of misses keeps most of the value for little cost."
 },
 "t1-e2": {
  "headline": "Fix, needs your yes. Judges: 7.00 and 6.50 out of 10",
  "detail": "Confirmed, even with the strictest Serve threshold. Collapsing white space was chosen in ADR 0006, so changing it is your decision."
 },
 "t6-e3": {
  "headline": "Later. Judges: 6.00 and 7.50 out of 10",
  "detail": "The spike works, and replay matches the live hit count (112). Fixing t3-e1 first gives teams the matched pairs without a new package."
 },
 "t2-e2": {
  "headline": "Idea 1, build first. Judges: 5.75 and 7.00 out of 10",
  "detail": "I measured it after judging: about 3 to 5 times faster lookups in all four setups, and no visible change in write time. Judge 1 feared a slowdown at 1,536 dimensions; it was 3.1 times faster."
 },
 "t2-e1": {
  "headline": "Correct the docs now. Judges: 6.25 and 6.25 out of 10",
  "detail": "Measured: with a writer active, p99 was 0.4 and 6.9 ms in two runs, and under 0.01 ms with the patch. The patch changes the frozen engine and an eviction rule, so it should wait for the redesign."
 },
 "t4-e2": {
  "headline": "Fix the docs only. Judges: 6.50 and 6.00 out of 10",
  "detail": "The leak is real: 200 MB held for a 1 MB cache. The proposed new API is not needed: judge 1's version with WeakReference uses today's public API and leaks nothing. I ran it."
 },
 "t4-e3": {
  "headline": "Later. Judges: 6.25 and 5.75 out of 10",
  "detail": "The spike works. Few people write an index today, and the interface is still experimental."
 },
 "t5-e2": {
  "headline": "Not now. Judges: 6.00 and 5.25 out of 10",
  "detail": "The demo works, but fields it does not translate are dropped, and most SDK calls leave out temperature, which Semdis bypasses by default. In practice this is a large, permanent commitment."
 },
 "t1-e3": {
  "headline": "Rejected. Judges: 5.00 and 4.50 out of 10",
  "detail": "The behaviour is real, but it is documented and tested: your own cancellation token cancels the request. Both judges rejected it."
 },
 "t5-e3": {
  "headline": "Same defect as t1-e1, counted once",
  "detail": "Judge 1 kept t1-e1 and judge 2 kept this one. See t1-e1 for the final call. New here: letting the app set tags and expiry per request."
 }
};
