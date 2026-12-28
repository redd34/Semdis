// Semdis dashboard. It reads GET <page>/feed every two seconds and draws what it finds. No framework, no build step.
//
//   1. Settings and names      5. Panels: THE list to extend      9. Metrics view
//   2. Small helpers           6. Panel widgets                  10. Notices and status
//   3. Store (history)         7. Overview view                  11. Polling
//   4. Queries over a window   8. Caches view                    12. Controls and start
//
// Rules this file keeps: text from the feed is only ever set with textContent, never parsed as HTML. The history is a fixed number
// of points for a bounded number of series. Elements are created once and then updated in place.

// ---------------------------------------------------------------- 1. Settings and names

const POLL_MS = 2000;
const TIMEOUT_MS = 5000;
const MAX_BACKOFF_MS = 30000;
const POINTS = 450; // 15 minutes of readings, two seconds apart
const GAP_SECONDS = 7; // readings further apart than this are not joined by a line
const MAX_SERIES = 2000; // same limit as the collector
const SCHEMA = 1;
const RESTART_NOTICE_MS = 60000;
const ROWS_PER_GROUP = 40;
const TABLE_ROWS = 10;

// The time axis starts short and grows with the history, so a page that was just opened is not nine tenths empty.
const AXIS_STEPS = {
  1: { wide: 15000, narrow: 30000 },
  2: { wide: 30000, narrow: 60000 },
  5: { wide: 60000, narrow: 150000 },
  10: { wide: 120000, narrow: 300000 },
  15: { wide: 180000, narrow: 300000 },
};
const HOVER_REACH = 24; // pixels between the pointer and the nearest reading before the readout goes away

// Each point on a line covers this many readings, so that a few lookups per second do not draw a comb.
const SMOOTHING = { 1: 3, 5: 5, 15: 10 };

const CACHE = 'semdis.cache.name';
const STAGE = 'semdis.stage';
const RESULT = 'semdis.result';
const REASON = 'semdis.reason';
const OPERATION = 'semdis.operation';
const ERROR_TYPE = 'error.type';
const OUTCOME = 'semdis.outcome';
const BYPASS = 'semdis.bypass.reason';
const TOKEN_TYPE = 'gen_ai.token.type';

const LOOKUPS = 'semdis.cache.lookups';
const LOOKUP_TIME = 'semdis.cache.lookup.duration';
const WRITES = 'semdis.cache.writes';
const REMOVALS = 'semdis.cache.removals';
const ERRORS = 'semdis.cache.errors';
const ENTRIES = 'semdis.cache.entries';
const ENTRIES_LIMIT = 'semdis.cache.entries.limit';
const SIZE = 'semdis.cache.size';
const SIZE_LIMIT = 'semdis.cache.size.limit';
const CHAT_REQUESTS = 'semdis.chat.requests';
const CHAT_FALLBACKS = 'semdis.chat.fallbacks';
const CHAT_SAVED = 'semdis.chat.saved.tokens';
const CHAT_PREFIX = 'semdis.chat.';

// The feed keeps process memory outside "metrics". The page stores it as two more gauges so that charts and the explorer treat it alike.
const HEAP = 'process.heap';
const WORKING_SET = 'process.working_set';

const FINISHED = ['hit', 'miss'];
const REJECTED = ['rejected_too_large', 'rejected_stale_scope', 'rejected_by_policy'];

// ---------------------------------------------------------------- 2. Small helpers

const $ = (id) => document.getElementById(id);
const SVG = 'http://www.w3.org/2000/svg';

/** Creates an element. Strings become text nodes, never HTML. */
function h(tag, props, ...children) {
  const el = document.createElement(tag);
  for (const [name, value] of Object.entries(props ?? {})) {
    if (value === undefined || value === false) continue;
    if (name.startsWith('on')) el.addEventListener(name.slice(2), value);
    else el.setAttribute(name, value === true ? '' : value);
  }
  el.append(...children.filter((c) => c !== null && c !== undefined));
  return el;
}

function s(tag, attributes, ...children) {
  const el = document.createElementNS(SVG, tag);
  for (const [name, value] of Object.entries(attributes ?? {})) el.setAttribute(name, value);
  el.append(...children);
  return el;
}

/** Sets text only when it changed, so an idle tick costs no layout. */
function setText(el, text) {
  if (el.textContent !== text) el.textContent = text;
}

function setAttr(el, name, value) {
  if (el.getAttribute(name) !== value) el.setAttribute(name, value);
}

/** Keeps `parent` in step with `items`, reusing one element per key. */
function reconcile(parent, items, keyOf, create, update) {
  const known = (parent.semdisRows ??= new Map());
  const keep = new Set();
  const focused = parent.contains(document.activeElement) ? document.activeElement : null;
  let cursor = parent.firstChild;
  for (const item of items) {
    const key = keyOf(item);
    keep.add(key);
    let row = known.get(key);
    if (!row) {
      row = create(item);
      known.set(key, row);
    }
    if (row.el === cursor) cursor = cursor.nextSibling;
    else parent.insertBefore(row.el, cursor);
    update(row, item);
  }
  for (const [key, row] of known) {
    if (keep.has(key)) continue;
    row.el.remove();
    known.delete(key);
  }
  // Moving a row takes the keyboard focus away from whatever is inside it.
  if (focused?.isConnected && document.activeElement !== focused) focused.focus({ preventScroll: true });
}

const saved = {
  get(name) {
    try { return localStorage.getItem('semdis.' + name); } catch { return null; }
  },
  set(name, value) {
    try { localStorage.setItem('semdis.' + name, value); } catch { /* private mode: the choice lasts for this tab only */ }
  },
};

// Formatting. Every function accepts NaN and answers with a dash.
const NONE = '–';
const compactNumber = new Intl.NumberFormat('en', { notation: 'compact', maximumFractionDigits: 1 });
const plainNumber = new Intl.NumberFormat('en', { maximumFractionDigits: 0 });
const clock = new Intl.DateTimeFormat(undefined, { hour: '2-digit', minute: '2-digit', second: '2-digit' });

/** Three significant digits without trailing zeros. */
const short = (value) => String(Number(value.toPrecision(3)));

function count(value) {
  if (!Number.isFinite(value)) return NONE;
  if (Math.abs(value) >= 10000) return compactNumber.format(value);
  return Number.isInteger(value) ? plainNumber.format(value) : short(value);
}

function rate(value) {
  if (!Number.isFinite(value)) return NONE;
  if (value > 0 && value < 0.01) return '<0.01/s';
  return (value >= 1000 ? count(Math.round(value)) : short(value)) + '/s';
}

function percent(value) {
  if (!Number.isFinite(value)) return NONE;
  const p = value * 100;
  if (p === 0 || p === 100) return p + '%';
  // 99.97 must not read as 100, nor 0.04 as 0.
  return Math.min(99.9, Math.max(0.1, p)).toFixed(1) + '%';
}

function seconds(value) {
  if (!Number.isFinite(value)) return NONE;
  if (value === 0) return '0 s';
  if (value < 1e-6) return short(value * 1e9) + ' ns';
  if (value < 1e-3) return short(value * 1e6) + ' µs';
  if (value < 1) return short(value * 1e3) + ' ms';
  return short(value) + ' s';
}

const BYTE_UNITS = ['B', 'KB', 'MB', 'GB', 'TB', 'PB'];
function byteUnit(value) {
  let i = 0;
  while (Math.abs(value) >= 1024 ** (i + 1) && i < BYTE_UNITS.length - 1) i++;
  return i;
}
function bytes(value) {
  if (!Number.isFinite(value)) return NONE;
  const i = byteUnit(value);
  const scaled = value / 1024 ** i;
  return (scaled >= 1000 ? plainNumber.format(scaled) : short(scaled)) + ' ' + BYTE_UNITS[i];
}

function duration(ms) {
  const total = Math.max(0, Math.round(ms / 1000));
  if (total < 60) return total + ' s';
  if (total < 3600) return Math.floor(total / 60) + ' min';
  if (total < 86400) return Math.floor(total / 3600) + ' h ' + Math.floor((total % 3600) / 60) + ' min';
  return Math.floor(total / 86400) + ' d ' + Math.floor((total % 86400) / 3600) + ' h';
}

/** A formatter for an instrument's unit, as written in the feed. */
function formatFor(unit) {
  if (unit === 's') return seconds;
  if (unit === 'By') return bytes;
  return count;
}

/** "rejected_too_large" becomes "Rejected too large". */
function words(value) {
  const text = String(value ?? '').replaceAll('_', ' ');
  return text.charAt(0).toUpperCase() + text.slice(1);
}

const plural = (n, one, many = one + 's') => `${count(n)} ${n === 1 ? one : many}`;

// ---------------------------------------------------------------- 3. Store
//
// One ring of POINTS slots, shared by all series: reading number t lives in slot t % POINTS. Counters and histograms keep the increase
// since the previous reading, gauges keep the value. Increases make every sum over a window a plain addition.

const store = {
  tick: 0,
  at: new Float64Array(POINTS), // the feed's own clock, never the browser's
  dt: new Float64Array(POINTS), // seconds since the previous reading; 0 for the first
  gap: new Uint8Array(POINTS), // 1 when the line must not be joined to the previous reading
  series: new Map(),
  byName: new Map(),
  caches: new Set(),
  notKept: 0,
  instance: null,
  dropped: 0,
};

function resetStore() {
  store.tick = 0;
  store.series.clear();
  store.byName.clear();
  store.caches.clear();
  store.notKept = 0;
}

const latestAt = () => (store.tick ? store.at[(store.tick - 1) % POINTS] : NaN);

function seriesKey(name, tags) {
  return JSON.stringify([name, ...Object.keys(tags).sort().map((k) => [k, tags[k]])]);
}

function createSeries(key, metric, reading) {
  const kind = Array.isArray(reading.counts) ? 'histogram' : metric.kind === 'counter' ? 'counter' : 'gauge';
  const series = {
    key, kind,
    label: metric.kind === 'updowncounter' ? 'up-down counter' : kind, // it goes both ways, so it is kept and drawn like a gauge
    name: metric.name,
    unit: metric.unit ?? '',
    tags: reading.tags ?? {},
    seen: 0,
    latest: 0, // the running total of a counter or histogram, or the last gauge value
  };
  if (kind === 'gauge') {
    series.values = new Float64Array(POINTS).fill(NaN);
  } else {
    series.added = new Float32Array(POINTS);
  }
  if (kind === 'histogram') {
    series.bounds = reading.bounds ?? [];
    series.width = reading.counts.length;
    series.sum = 0;
    series.counts = new Float64Array(series.width);
    series.addedCounts = new Float32Array(POINTS * series.width);
  }
  store.series.set(key, series);
  if (!store.byName.has(series.name)) store.byName.set(series.name, []);
  store.byName.get(series.name).push(series);
  return series;
}

function dropSeries(series) {
  store.series.delete(series.key);
  const siblings = store.byName.get(series.name).filter((other) => other !== series);
  if (siblings.length) store.byName.set(series.name, siblings);
  else store.byName.delete(series.name);
}

function writeSeries(series, reading, slot, first) {
  if (series.kind === 'gauge') {
    series.latest = Number(reading.value);
    series.values[slot] = series.latest;
    return;
  }

  const histogram = series.kind === 'histogram';
  const total = Number(histogram ? reading.count : reading.value) || 0;
  // A total that went down started again from zero, so all of it is new. The first reading has nothing to compare with.
  const restarted = total < series.latest;
  series.added[slot] = first ? 0 : total - (restarted ? 0 : series.latest);
  series.latest = total;
  if (!histogram) return;

  series.sum = Number(reading.sum) || 0;
  for (let i = 0; i < series.width; i++) {
    const value = Number(reading.counts[i]) || 0;
    series.addedCounts[slot * series.width + i] = first ? 0 : Math.max(0, value - (restarted ? 0 : series.counts[i]));
    series.counts[i] = value;
  }
}

function blankSlot(series, slot) {
  if (series.kind === 'gauge') series.values[slot] = NaN;
  else series.added[slot] = 0;
  if (series.kind === 'histogram') series.addedCounts.fill(0, slot * series.width, (slot + 1) * series.width);
}

/** Adds one reading to the history. Returns false when it is not newer than the last one. */
function record(feed) {
  const at = Date.parse(feed.at);
  if (!Number.isFinite(at)) throw new Error('The feed has no valid time.');
  if (at === latestAt()) return false;
  if (at < latestAt()) resetStore(); // the app's clock was set back: old points would lie in the future

  const first = store.tick === 0;
  const elapsed = first ? 0 : (at - latestAt()) / 1000;
  const slot = store.tick % POINTS;
  store.at[slot] = at;
  store.dt[slot] = elapsed;
  store.gap[slot] = first || elapsed > GAP_SECONDS ? 1 : 0;
  store.tick++;
  store.dropped = Number(feed.droppedSeries) || 0;
  store.notKept = 0;

  const process = feed.process ?? {};
  const metrics = [
    ...(Array.isArray(feed.metrics) ? feed.metrics : []),
    { name: HEAP, kind: 'gauge', unit: 'By', series: Number.isFinite(process.heapBytes) ? [{ value: process.heapBytes }] : [] },
    { name: WORKING_SET, kind: 'gauge', unit: 'By', series: Number.isFinite(process.workingSetBytes) ? [{ value: process.workingSetBytes }] : [] },
  ];
  for (const metric of metrics) {
    for (const reading of metric.series ?? []) {
      const key = seriesKey(metric.name, reading.tags ?? {});
      let series = store.series.get(key);
      if (series?.kind === 'histogram' && series.width !== reading.counts?.length) {
        dropSeries(series);
        series = undefined;
      }
      if (!series) {
        if (store.series.size >= MAX_SERIES + 2) { store.notKept++; continue; }
        series = createSeries(key, metric, reading);
      }
      series.seen = store.tick;
      writeSeries(series, reading, slot, first);
    }
  }

  store.caches.clear();
  for (const series of store.series.values()) {
    if (series.seen !== store.tick) {
      blankSlot(series, slot);
      if (store.tick - series.seen >= POINTS) { dropSeries(series); continue; }
    }
    if (CACHE in series.tags) store.caches.add(series.tags[CACHE]);
  }
  return true;
}

// ---------------------------------------------------------------- 4. Queries over a window

/** The readings inside the last `minutes`, oldest first. Every chart of one render shares one frame. */
function createFrame(minutes) {
  const end = latestAt();
  const start = end - minutes * 60000;
  let from = store.tick;
  const oldest = Math.max(0, store.tick - POINTS);
  while (from > oldest && store.at[(from - 1) % POINTS] >= start - 500) from--;
  const n = store.tick - from;
  const history = n ? (end - store.at[from % POINTS]) / 60000 : 0;
  const span = Object.keys(AXIS_STEPS).map(Number).find((length) => length >= Math.min(history, minutes)) ?? minutes;
  const frame = { minutes, span, start: end - span * 60000, end, from, n, smooth: SMOOTHING[minutes], slots: new Int32Array(n), at: new Float64Array(n), dt: new Float64Array(n), gap: new Uint8Array(n), long: new Uint8Array(n), counted: new Uint8Array(n), seen: 0 };
  for (let i = 0; i < n; i++) {
    const slot = (from + i) % POINTS;
    frame.slots[i] = slot;
    frame.at[i] = store.at[slot];
    frame.dt[i] = store.dt[slot];
    frame.gap[i] = i === 0 ? 1 : store.gap[slot];
    frame.long[i] = store.gap[slot] && store.dt[slot] > 0 ? 1 : 0;
    // An increase counts towards the window's totals when its whole interval lies inside the window.
    frame.counted[i] = store.at[slot] - store.dt[slot] * 1000 >= start - 500 ? 1 : 0;
    if (frame.counted[i]) frame.seen += store.dt[slot] * 1000;
  }
  return frame;
}

/** How much of the window the page has really seen: "5 min", or "36 s" when it was opened 36 seconds ago. */
const seenText = (frame) => (frame.seen >= frame.minutes * 60000 - GAP_SECONDS * 1000 ? `${frame.minutes} min` : duration(frame.seen));

/**
 * Sums over the last `frame.smooth` readings, never across a gap. A reading after a gap stands alone, as the average of that long interval:
 * a browser may slow a hidden tab down to one reading a minute, and those minutes must not come out blank.
 */
function trailing(frame, perReading) {
  const out = new Float64Array(frame.n);
  let sum = 0;
  let begin = 0;
  for (let i = 0; i < frame.n; i++) {
    if (frame.gap[i]) { out[i] = frame.long[i] ? perReading[i] : 0; sum = 0; begin = i + 1; continue; }
    sum += perReading[i];
    if (i - begin >= frame.smooth) sum -= perReading[begin++];
    out[i] = sum;
  }
  return out;
}

/** Reads the store for one cache (or all of them, when `cache` is null) inside one frame. */
class Query {
  constructor(frame, cache) {
    this.frame = frame;
    this.cache = cache;
    this.elapsed = trailing(frame, frame.dt);
  }

  /** The series of an instrument whose tags match. A tag may be given one value or a list. */
  pick(name, tags = {}) {
    const wanted = Object.entries(tags);
    return (store.byName.get(name) ?? []).filter((series) =>
      (this.cache === null || !(CACHE in series.tags) || series.tags[CACHE] === this.cache)
      && wanted.every(([tag, value]) => (Array.isArray(value) ? value.includes(series.tags[tag]) : series.tags[tag] === value)));
  }

  // --- totals

  /** The increase over the window. */
  sum(list) {
    let total = 0;
    for (const { added } of list) {
      for (let i = 0; i < this.frame.n; i++) if (this.frame.counted[i]) total += added[this.frame.slots[i]];
    }
    return total;
  }

  /** The total since the app started collecting. */
  ever(list) {
    return list.reduce((total, series) => total + series.latest, 0);
  }

  // --- lines: one value per reading, NaN where there is nothing to show

  increases(list) {
    const out = new Float64Array(this.frame.n);
    for (const { added } of list) for (let i = 0; i < out.length; i++) out[i] += added[this.frame.slots[i]];
    return out;
  }

  rate(list) {
    const increase = trailing(this.frame, this.increases(list));
    return increase.map((value, i) => (this.elapsed[i] > 0 ? value / this.elapsed[i] : NaN));
  }

  ratio(part, whole) {
    const top = trailing(this.frame, this.increases(part));
    const bottom = trailing(this.frame, this.increases(whole));
    return top.map((value, i) => (bottom[i] > 0 ? value / bottom[i] : NaN));
  }

  /** The sum of the gauges that reported. */
  gauge(list) {
    const out = new Float64Array(this.frame.n).fill(NaN);
    for (const { values } of list) {
      for (let i = 0; i < out.length; i++) {
        const value = values[this.frame.slots[i]];
        if (Number.isFinite(value)) out[i] = (Number.isFinite(out[i]) ? out[i] : 0) + value;
      }
    }
    return out;
  }

  /** Percentile lines, one per entry of `quantiles`. */
  quantiles(list, quantiles) {
    const same = sameBounds(list);
    const lines = quantiles.map(() => new Float64Array(this.frame.n).fill(NaN));
    if (!same.length) return lines;
    const { width, bounds } = same[0];
    const buckets = [];
    const one = new Float64Array(this.frame.n);
    for (let b = 0; b < width; b++) {
      one.fill(0);
      for (const { addedCounts } of same) for (let i = 0; i < one.length; i++) one[i] += addedCounts[this.frame.slots[i] * width + b];
      buckets.push(trailing(this.frame, one));
    }
    const counts = new Float64Array(width);
    for (let i = 0; i < this.frame.n; i++) {
      for (let b = 0; b < width; b++) counts[b] = buckets[b][i];
      quantiles.forEach((q, k) => { lines[k][i] = quantileOf(counts, bounds, q).value; });
    }
    return lines;
  }

  /** One percentile over the whole window; `ever` uses the totals since start instead. */
  quantile(list, q, ever = false) {
    const same = sameBounds(list);
    if (!same.length) return { value: NaN, beyond: false };
    const { width, bounds } = same[0];
    const counts = new Float64Array(width);
    for (const series of same) {
      if (ever) {
        for (let b = 0; b < width; b++) counts[b] += series.counts[b];
        continue;
      }
      for (let i = 0; i < this.frame.n; i++) {
        if (!this.frame.counted[i]) continue;
        const offset = this.frame.slots[i] * width;
        for (let b = 0; b < width; b++) counts[b] += series.addedCounts[offset + b];
      }
    }
    return quantileOf(counts, bounds, q);
  }
}

/** Histograms can only be added up when their buckets are the same. */
function sameBounds(list) {
  return list.filter((series) => series.width === list[0].width && series.bounds.every((bound, i) => bound === list[0].bounds[i]));
}

/** Estimates a percentile by assuming the values of a bucket are spread evenly inside it. */
function quantileOf(counts, bounds, q) {
  let total = 0;
  for (const value of counts) total += value;
  if (!(total > 0) || !bounds.length) return { value: NaN, beyond: false };
  const target = q * total;
  let below = 0;
  for (let b = 0; b < bounds.length; b++) {
    if (counts[b] > 0 && below + counts[b] >= target) {
      const low = b === 0 ? Math.min(0, bounds[0]) : bounds[b - 1];
      return { value: low + (bounds[b] - low) * ((target - below) / counts[b]), beyond: false };
    }
    below += counts[b];
  }
  return { value: bounds[bounds.length - 1], beyond: true }; // in the last, open bucket: all we know is "more than this"
}

const latestOf = (values) => (values.length ? values[values.length - 1] : NaN);
const describe = (estimate, format) => (estimate.beyond ? 'over ' : '') + format(estimate.value);

/**
 * Hit rate: all hits divided by the exact lookups that finished. The cache tries the exact lookup first on every request, so finished
 * exact lookups stand for requests. Falls back to the totals since start when the window is empty.
 */
function hitRate(q) {
  const exact = q.pick(LOOKUPS, { [STAGE]: 'exact', [RESULT]: FINISHED });
  const exactHits = q.pick(LOOKUPS, { [STAGE]: 'exact', [RESULT]: 'hit' });
  const semanticHits = q.pick(LOOKUPS, { [STAGE]: 'semantic', [RESULT]: 'hit' });
  const read = (total) => {
    const [requests, fromExact, fromSemantic] = [total(exact), total(exactHits), total(semanticHits)];
    const hits = fromExact + fromSemantic;
    return { requests, fromExact, fromSemantic, missed: Math.max(0, requests - hits), value: requests > 0 ? Math.min(1, hits / requests) : NaN, uneven: hits > requests };
  };
  const inWindow = read((list) => q.sum(list));
  const ever = read((list) => q.ever(list));
  return { ...(inWindow.requests > 0 ? inWindow : ever), sinceStart: inWindow.requests === 0, ever };
}

/** A limit counts only when every cache that reports the value also reports a limit. */
function limitOf(q, valueName, limitName) {
  const reporting = q.pick(valueName).filter((x) => x.seen === store.tick);
  const limits = q.pick(limitName).filter((x) => x.seen === store.tick);
  return reporting.length > 0 && limits.length === reporting.length ? limits.reduce((sum, x) => sum + x.latest, 0) : NaN;
}

const currentGauge = (q, name) => {
  const now = q.pick(name).filter((x) => x.seen === store.tick);
  return now.length ? now.reduce((sum, x) => sum + x.latest, 0) : NaN;
};

const hasChat = (q) => [...store.byName.keys()].some((name) => name.startsWith(CHAT_PREFIX) && q.pick(name).length > 0);

// ---------------------------------------------------------------- 5. Panels
//
// Everything on the Overview page is an entry in this list. To add a panel, add an entry.
//
//   kind   'tile'       a number in the top strip:  read(q) -> { value, note, parts?, meter? }
//          'chart'      lines over time:            lines(q) -> [{ name, style, values }], limit?(q) -> { name, value }
//          'breakdown'  counts by name:             rows(q) -> [{ name, detail?, list }]
//   when   optional: the panel is shown only while this returns true
//   empty  what to say when there is nothing to draw
//   style  1, 2, 3 set colour, dash and marker together, so colour never carries the meaning alone. Add "thin" for a companion line.

const NO_SIZE = 'Not available for this store. Only stores that track their own size report it, like the in-memory one.';
const NO_LOOKUPS = 'No lookups in this time window.';

const PANELS = [
  {
    id: 'hit-rate', kind: 'tile', title: 'Hit rate', wide: true,
    read: (q) => {
      const rate = hitRate(q);
      const asked = plural(rate.requests, 'request');
      return {
        value: percent(rate.value),
        note: !(rate.requests > 0) ? 'No lookups yet.'
          : rate.sinceStart ? `Since start, ${asked}.${q.frame.seen > 0 ? ` None in the last ${seenText(q.frame)}.` : ''}`
          : `${asked} in the last ${seenText(q.frame)}. Since start: ${percent(rate.ever.value)}.`,
        extra: rate.uneven ? 'Some semantic lookups ran without an exact one first, so read each stage on its own.' : 'A hit means an answer was found, not that it was served.',
        parts: [
          { name: 'Exact hit', style: 1, value: rate.fromExact },
          { name: 'Semantic hit', style: 2, value: rate.fromSemantic },
          { name: 'Not found', style: 0, value: rate.missed },
        ],
      };
    },
  },
  {
    id: 'lookup-rate-now', kind: 'tile', title: 'Lookups',
    read: (q) => {
      const now = (stage) => latestOf(q.rate(q.pick(LOOKUPS, { [STAGE]: stage })));
      const [exact, semantic] = [now('exact'), now('semantic')];
      return { value: rate(exact + semantic), note: `Exact ${rate(exact)}`, extra: `Semantic ${rate(semantic)}` };
    },
  },
  {
    id: 'lookup-p95-now', kind: 'tile', title: 'Lookup p95, estimated',
    read: (q) => {
      const list = (stage) => q.pick(LOOKUP_TIME, { ...(stage && { [STAGE]: stage }), [RESULT]: FINISHED });
      const ever = q.sum(list()) === 0;
      const p95 = (stage) => describe(q.quantile(list(stage), 0.95, ever), seconds);
      const past = ever && q.ever(q.pick(LOOKUPS, { [RESULT]: FINISHED })) > 0;
      return { value: p95(), note: `${past ? 'Since start. ' : ''}Exact ${p95('exact')}`, extra: `Semantic ${p95('semantic')}` };
    },
  },
  {
    id: 'size-now', kind: 'tile', title: 'Size',
    read: (q) => {
      const size = currentGauge(q, SIZE);
      const limit = limitOf(q, SIZE, SIZE_LIMIT);
      const caches = new Set(q.pick(SIZE).filter((x) => x.seen === store.tick).map((x) => x.tags[CACHE])).size;
      const some = q.cache === null && caches < store.caches.size ? `, in the ${caches} of ${store.caches.size} caches that report it` : '';
      if (!Number.isFinite(size)) return { value: NONE, note: store.caches.size ? 'Not available for this store.' : 'No cache yet.' };
      return {
        value: bytes(size),
        note: Number.isFinite(limit) ? `${percent(size / limit)} of ${bytes(limit)}` : 'No size limit',
        extra: plural(currentGauge(q, ENTRIES), 'entry', 'entries') + some,
        meter: Number.isFinite(limit) && limit > 0 ? size / limit : undefined,
      };
    },
  },
  {
    id: 'tokens-saved', kind: 'tile', title: 'Tokens saved',
    when: (q) => q.ever(q.pick(CHAT_SAVED)) > 0,
    read: (q) => {
      const saved = (type) => q.ever(q.pick(CHAT_SAVED, { [TOKEN_TYPE]: type }));
      const [input, output] = [saved('input'), saved('output')];
      return { value: count(input + output), note: `Since start. Input ${count(input)}`, extra: `Output ${count(output)}` };
    },
  },
  {
    id: 'hit-rate-over-time', kind: 'chart', title: 'Hit rate', format: percent, scale: 'percent',
    hint: 'Each stage counts its own hits and misses. Overall is all hits per request.',
    empty: () => NO_LOOKUPS,
    lines: (q) => {
      const stage = (name, result) => q.pick(LOOKUPS, { [STAGE]: name, [RESULT]: result });
      const overall = q.ratio([...stage('exact', 'hit'), ...stage('semantic', 'hit')], stage('exact', FINISHED));
      return [
        { name: 'Exact', style: 1, values: q.ratio(stage('exact', 'hit'), stage('exact', FINISHED)) },
        { name: 'Semantic', style: 2, values: q.ratio(stage('semantic', 'hit'), stage('semantic', FINISHED)) },
        { name: 'Overall', style: 3, values: overall.map((value) => Math.min(1, value)) },
      ];
    },
  },
  {
    id: 'lookup-time', kind: 'chart', title: 'Lookup time', format: seconds, scale: 'log',
    hint: 'Percentiles are estimated from histogram buckets. The axis is logarithmic.',
    empty: () => NO_LOOKUPS,
    lines: (q) => {
      const stage = (name) => q.quantiles(q.pick(LOOKUP_TIME, { [STAGE]: name, [RESULT]: FINISHED }), [0.5, 0.95]);
      const [exact50, exact95] = stage('exact');
      const [semantic50, semantic95] = stage('semantic');
      return [
        { name: 'Exact p95', style: 1, values: exact95 },
        { name: 'Exact p50', style: 1, thin: true, values: exact50 },
        { name: 'Semantic p95', style: 2, values: semantic95 },
        { name: 'Semantic p50', style: 2, thin: true, values: semantic50 },
      ];
    },
  },
  {
    id: 'lookup-rate', kind: 'chart', title: 'Lookups per second', format: rate,
    empty: () => NO_LOOKUPS,
    lines: (q) => ['exact', 'semantic'].map((stage, i) => ({ name: words(stage), style: i + 1, values: activity(q, q.pick(LOOKUPS, { [STAGE]: stage })) })),
  },
  {
    id: 'writes', kind: 'chart', title: 'Writes and errors per second', format: rate,
    empty: () => 'No writes or errors in this time window.',
    lines: (q) => [
      { name: 'Written', style: 1, values: activity(q, q.pick(WRITES, { [RESULT]: ['stored', 'replaced'] })) },
      { name: 'Errors', style: 2, values: activity(q, q.pick(ERRORS)) },
      { name: 'Rejected', style: 3, values: activity(q, q.pick(WRITES, { [RESULT]: REJECTED })) },
    ],
  },
  {
    id: 'errors', kind: 'breakdown', title: 'Errors by operation',
    when: (q) => q.ever(q.pick(ERRORS)) > 0,
    hint: 'Failed store calls. Cancelled calls are not errors.',
    rows: (q) => grouped(q.pick(ERRORS), (x) => [words(x.tags[OPERATION]), x.tags[ERROR_TYPE]]),
  },
  {
    id: 'entries', kind: 'chart', title: 'Entries', format: count, whole: true,
    empty: () => NO_SIZE,
    limit: (q) => ({ name: 'Limit', value: limitOf(q, ENTRIES, ENTRIES_LIMIT) }),
    lines: (q) => [{ name: 'Entries', style: 1, values: q.gauge(q.pick(ENTRIES)) }],
  },
  {
    id: 'size', kind: 'chart', title: 'Size', format: bytes, scale: 'bytes',
    empty: () => NO_SIZE,
    limit: (q) => ({ name: 'Limit', value: limitOf(q, SIZE, SIZE_LIMIT) }),
    lines: (q) => [{ name: 'Size', style: 1, values: q.gauge(q.pick(SIZE)) }],
  },
  {
    id: 'write-totals', kind: 'breakdown', title: 'Writes and removals',
    when: (q) => q.ever([...q.pick(WRITES), ...q.pick(REMOVALS)]) > 0,
    hint: 'Expired counts what compaction removes. Evicted entries are not counted yet.',
    rows: (q) => [
      ...grouped(q.pick(WRITES), (x) => [words(x.tags[RESULT]), 'write']),
      ...grouped(q.pick(REMOVALS), (x) => [`Removed by ${words(x.tags[REASON]).toLowerCase()}`, 'removal']).map((row) => (row.name === 'Removed by expired' ? { ...row, name: 'Removed as expired' } : row)),
    ],
  },
  {
    id: 'memory', kind: 'chart', title: 'Process memory', format: bytes, scale: 'bytes', always: true,
    hint: 'The whole app, not only Semdis.',
    empty: () => 'The feed has no memory numbers.',
    lines: (q) => [
      { name: 'Working set', style: 3, values: q.gauge(q.pick(WORKING_SET)) },
      { name: 'Live heap', style: 1, values: q.gauge(q.pick(HEAP)) },
    ],
  },
  {
    id: 'chat', kind: 'chart', title: 'Chat requests per second', format: rate,
    when: hasChat,
    hint: 'Served came from the cache. Would hit means Observe mode found an answer but did not use it.',
    empty: () => 'No chat requests in this time window.',
    lines: (q) => [
      { name: 'Served', style: 1, values: activity(q, q.pick(CHAT_REQUESTS, { [OUTCOME]: 'served' })) },
      { name: 'Fallbacks', style: 2, values: activity(q, q.pick(CHAT_FALLBACKS)) },
      { name: 'Would hit', style: 3, values: activity(q, q.pick(CHAT_REQUESTS, { [OUTCOME]: 'would_hit' })) },
    ],
  },
  {
    id: 'chat-outcomes', kind: 'breakdown', title: 'Chat outcomes',
    when: (q) => q.ever(q.pick(CHAT_REQUESTS)) > 0,
    hint: 'What happened to each request, and why some were not looked up.',
    rows: (q) => grouped(q.pick(CHAT_REQUESTS), (x) => [words(x.tags[OUTCOME]), x.tags[BYPASS] && words(x.tags[BYPASS])]),
  },
  {
    id: 'chat-fallbacks', kind: 'breakdown', title: 'Chat fallbacks',
    when: (q) => q.ever(q.pick(CHAT_FALLBACKS)) > 0,
    hint: 'Cache steps that gave up, so the provider answered.',
    rows: (q) => grouped(q.pick(CHAT_FALLBACKS), (x) => [words(x.tags[STAGE]), words(x.tags[REASON])]),
  },
];

/** A rate line, or an empty one when nothing at all happened, so that the panel can say so instead of drawing zeros. */
function activity(q, list) {
  return q.sum(list) > 0 ? q.rate(list) : Object.assign(q.rate(list), { idle: true });
}

/** Groups series by the name and detail that `label` returns. */
function grouped(list, label) {
  const groups = new Map();
  for (const series of list) {
    const [name, detail = ''] = label(series);
    const key = name + '\n' + detail;
    if (!groups.has(key)) groups.set(key, { key, name, detail, list: [] });
    groups.get(key).list.push(series);
  }
  return [...groups.values()];
}

// ---------------------------------------------------------------- 6. Panel widgets

// One reading is highlighted in every chart at once. `tick` is a reading number, so it stays on its moment while the charts move on.
const cursor = { tick: null, chart: null, pointerX: null };
const charts = new Set();

function moveCursor(chart, tick) {
  cursor.chart = chart;
  cursor.tick = tick;
  if (tick === null) cursor.pointerX = null;
  for (const each of charts) each.drawCursor();
  drawTooltip();
}

const MARKERS = {
  1: 'M-4 0a4 4 0 1 0 8 0a4 4 0 1 0 -8 0z', // circle
  2: 'M0 -5L5 0L0 5L-5 0z', // diamond
  3: 'M-3.6 -3.6h7.2v7.2h-7.2z', // square
};

const lineClass = (line) => `line s${line.style}${line.thin ? ' thin' : ''}`;

/** The small sample of a line used in legends and in the tooltip. */
function lineKey(line) {
  const key = s('svg', { class: 'key', viewBox: '0 0 26 12', 'aria-hidden': 'true' }, s('path', { class: lineClass(line), d: 'M1 6H25' }));
  if (!line.thin) key.append(s('path', { class: `marker s${line.style}`, d: MARKERS[line.style], transform: 'translate(13 6)' }));
  return key;
}

const PLOT = { height: 168, left: 52, right: 10, top: 8, bottom: 22 };

class Chart {
  constructor(panel) {
    this.panel = panel;
    this.width = 0;
    this.lines = [];
    this.paths = [];

    this.grid = s('g', { class: 'grid' });
    this.limitLine = s('path', { class: 'limit' });
    this.limitText = s('text', { class: 'limit-text', 'text-anchor': 'end' });
    this.lineLayer = s('g');
    this.hair = s('path', { class: 'hair' });
    this.dots = s('g');
    this.svg = s('svg', { class: 'plot-svg', 'aria-hidden': 'true' }, this.grid, this.limitLine, this.lineLayer, this.limitText, this.hair, this.dots);
    this.emptyText = h('p', { class: 'plot-empty', hidden: true });
    this.plot = h('div', {
      class: 'plot', tabindex: '0', role: 'slider', 'aria-label': `${panel.title} over time`, 'aria-orientation': 'horizontal',
      'aria-valuemin': '0', 'aria-valuemax': '0', 'aria-valuenow': '0', 'aria-valuetext': 'Use the arrow keys to read values',
      onpointermove: (e) => this.pointAt(e), onpointerdown: (e) => this.pointAt(e), onpointerleave: () => moveCursor(null, null),
      onkeydown: (e) => this.key(e), onblur: () => moveCursor(null, null),
    }, this.svg, this.emptyText);

    this.legend = h('ul', { class: 'legend' });
    this.tableButton = h('button', { type: 'button', class: 'quiet', 'aria-pressed': 'false', 'aria-label': `Show ${panel.title} as a table`, onclick: () => this.toggleTable() }, 'Table');
    this.tableHead = h('tr');
    this.tableBody = h('tbody');
    this.tableBox = h('div', { class: 'scroll chart-table', hidden: true, tabindex: '0', role: 'region', 'aria-label': `${panel.title}, table` }, h('table', null, h('thead', null, this.tableHead), this.tableBody));
    this.el = h('section', { class: 'panel', id: 'panel-' + panel.id, 'aria-labelledby': `title-${panel.id}` },
      h('div', { class: 'panel-head' }, h('h2', { id: `title-${panel.id}` }, panel.title), this.tableButton),
      panel.hint ? h('p', { class: 'hint' }, panel.hint) : null,
      this.legend, this.plot, this.tableBox);

    new ResizeObserver(([entry]) => {
      const width = Math.round(entry.contentRect.width);
      if (width && width !== this.width) { this.width = width; if (this.frame) this.draw(); }
    }).observe(this.plot);
    charts.add(this);
  }

  update(q) {
    this.frame = q.frame;
    this.lines = this.panel.lines(q);
    this.limit = this.panel.limit?.(q);
    // Idle rate lines are flat zeros. They are worth drawing only next to a line that is not.
    this.empty = this.lines.every((line) => line.values.idle || !line.values.some(Number.isFinite));
    if (this.empty) setText(this.emptyText, q.frame.n < 2 ? 'Waiting for the next reading.' : this.panel.empty(q));
    this.emptyText.hidden = !this.empty;
    this.plot.classList.toggle('is-empty', this.empty);
    this.drawLegend();
    this.draw();
    // While the chart has the focus its spoken value stays put, or a screen reader would read a new one out every two seconds.
    if (q.frame.n && document.activeElement !== this.plot) this.speak(q.frame.n - 1);
    if (!this.tableBox.hidden) this.drawTable();
  }

  // --- scales

  x(at) {
    const { start, end } = this.frame;
    return PLOT.left + ((at - start) / (end - start)) * (this.width - PLOT.left - PLOT.right);
  }

  y(value) {
    const { low, high, log } = this.scale;
    const part = log ? (Math.log10(Math.max(value, low)) - Math.log10(low)) / (Math.log10(high) - Math.log10(low)) : (value - low) / (high - low);
    return PLOT.top + (1 - Math.min(1, Math.max(0, part))) * (PLOT.height - PLOT.top - PLOT.bottom);
  }

  makeScale() {
    if (this.panel.scale === 'percent') return { low: 0, high: 1, ticks: [0, 0.25, 0.5, 0.75, 1] };
    let min = Infinity;
    let max = -Infinity;
    for (const { values } of this.lines) {
      for (const value of values) {
        if (!Number.isFinite(value)) continue;
        if (value > max) max = value;
        if (value > 0 && value < min) min = value;
      }
    }
    if (this.panel.scale === 'log') {
      if (!(max > 0)) return { low: 1e-6, high: 1e-3, log: true, ticks: [1e-6, 1e-5, 1e-4, 1e-3] };
      // The small margins keep a value of exactly 10 or 0.1 from opening another decade through rounding.
      const from = Math.floor(Math.log10(min) + 1e-9);
      const to = Math.max(from + 1, Math.ceil(Math.log10(max) - 1e-9));
      return { low: 10 ** from, high: 10 ** to, log: true, ticks: Array.from({ length: to - from + 1 }, (_, i) => 10 ** (from + i)) };
    }
    // A limit far above the data would flatten the line, so it joins the scale only when the data is near it.
    if (this.limit?.value > 0 && this.limit.value <= max * 2.5) max = Math.max(max, this.limit.value);
    if (!(max > 0)) max = 1;
    const base = this.panel.scale === 'bytes' ? 1024 ** byteUnit(max) : 1;
    let step = niceStep(max / base / 4) * base;
    if (this.panel.whole) step = Math.max(1, step);
    const ticks = [];
    for (let i = 0; i <= Math.ceil(max / step - 1e-9); i++) ticks.push(i * step);
    return { low: 0, high: ticks[ticks.length - 1], ticks };
  }

  // --- drawing

  draw() {
    if (!this.width) return;
    this.scale = this.makeScale();
    setAttr(this.svg, 'viewBox', `0 0 ${this.width} ${PLOT.height}`);
    this.drawGrid();
    while (this.paths.length < this.lines.length) {
      const path = s('path');
      const dot = s('path');
      this.lineLayer.append(path);
      this.dots.append(dot);
      this.paths.push({ path, dot });
    }
    this.paths.forEach(({ path }, i) => {
      const line = this.lines[i];
      setAttr(path, 'class', line ? lineClass(line) : '');
      setAttr(path, 'd', line && !this.empty ? this.pathOf(line.values) : '');
    });
    const limit = this.limit?.value;
    const shown = !this.empty && Number.isFinite(limit) && limit <= this.scale.high;
    setAttr(this.limitLine, 'd', shown ? `M${PLOT.left} ${this.y(limit)}H${this.width - PLOT.right}` : '');
    if (shown) {
      setAttr(this.limitText, 'x', String(this.width - PLOT.right));
      setAttr(this.limitText, 'y', String(this.y(limit) + (this.y(limit) < PLOT.top + 14 ? 13 : -5)));
    }
    setText(this.limitText, shown ? `${this.limit.name} ${this.panel.format(limit)}` : '');
    this.drawCursor();
  }

  drawGrid() {
    const { ticks } = this.scale;
    const span = this.frame.span;
    const stepMs = AXIS_STEPS[span][this.width > 420 ? 'wide' : 'narrow'];
    const items = (this.empty ? [] : ticks).map((value) => ({ key: 'y' + value, y: this.y(value), text: this.panel.scale === 'percent' ? `${value * 100}%` : this.panel.format(value) }));
    for (let ago = 0; ago <= span * 60000; ago += stepMs) {
      items.push({ key: 'x' + ago, x: this.x(this.frame.end - ago), ago, text: ago === 0 ? 'now' : ago >= 60000 ? `-${ago / 60000} min` : `-${ago / 1000} s` });
    }
    reconcile(this.grid, items, (item) => item.key, (item) => {
      const line = s('path');
      const text = s('text', { 'text-anchor': item.y === undefined ? 'middle' : 'end' });
      return { el: s('g', null, line, text), line, text };
    }, (row, item) => {
      if (item.y !== undefined) {
        setAttr(row.line, 'd', `M${PLOT.left} ${Math.round(item.y) + 0.5}H${this.width - PLOT.right}`);
        setAttr(row.text, 'x', String(PLOT.left - 7));
        setAttr(row.text, 'y', String(item.y + 4));
      } else {
        const edge = item.ago === 0 ? 'end' : item.x < PLOT.left + 16 ? 'start' : 'middle';
        setAttr(row.text, 'text-anchor', edge);
        setAttr(row.text, 'x', String(item.x));
        setAttr(row.text, 'y', String(PLOT.height - 5));
      }
      setText(row.text, item.text);
    });
  }

  /** A path that starts again after every missing value and every gap in the readings. */
  pathOf(values) {
    let d = '';
    let open = false;
    for (let i = 0; i < values.length; i++) {
      if (!Number.isFinite(values[i])) { open = false; continue; }
      if (this.frame.gap[i]) open = false;
      const point = `${this.x(this.frame.at[i]).toFixed(1)} ${this.y(values[i]).toFixed(1)}`;
      d += open ? `L${point}` : `M${point}h0.01`; // the tiny stroke makes a lonely point visible as a dot
      open = true;
    }
    return d;
  }

  drawLegend() {
    const at = this.cursorIndex();
    reconcile(this.legend, this.lines, (line) => line.name, (line) => {
      const value = h('b');
      return { el: h('li', null, lineKey(line), h('span', null, line.name), value), value };
    }, (row, line) => {
      setText(row.value, line.values.idle && this.empty ? NONE : this.panel.format(at === null ? latestOf(line.values) : line.values[at]));
    });
  }

  // --- cursor

  /** The highlighted reading as an index into this frame, or null. */
  cursorIndex() {
    if (!this.frame || cursor.tick === null) return null;
    const index = cursor.tick - this.frame.from;
    return index >= 0 && index < this.frame.n ? index : null;
  }

  drawCursor() {
    if (!this.frame || !this.width || !this.scale) return;
    const at = this.cursorIndex();
    const show = at !== null && !this.empty;
    setAttr(this.hair, 'd', show ? `M${this.x(this.frame.at[at]).toFixed(1)} ${PLOT.top}V${PLOT.height - PLOT.bottom}` : '');
    this.paths.forEach(({ dot }, i) => {
      const line = this.lines[i];
      const index = show ? at : this.frame.n - 1; // without a cursor the markers sit on the newest values
      const value = line && !this.empty && !(line.thin && !show) ? line.values[index] : NaN;
      if (!Number.isFinite(value)) { setAttr(dot, 'd', ''); return; }
      setAttr(dot, 'class', `marker s${line.style}${line.thin ? ' thin' : ''}`);
      setAttr(dot, 'd', MARKERS[line.style]);
      setAttr(dot, 'transform', `translate(${this.x(this.frame.at[index]).toFixed(1)} ${this.y(value).toFixed(1)})`);
    });
    this.drawLegend();
  }

  pointAt(event) {
    if (!this.frame?.n || this.empty) return;
    const tick = this.tickAt(event.clientX);
    moveCursor(tick === null ? null : this, tick);
    cursor.pointerX = tick === null ? null : event.clientX;
  }

  tickAt(clientX) {
    const x = clientX - this.plot.getBoundingClientRect().left;
    let best = 0;
    for (let i = 1; i < this.frame.n; i++) if (Math.abs(this.x(this.frame.at[i]) - x) <= Math.abs(this.x(this.frame.at[best]) - x)) best = i;
    return Math.abs(this.x(this.frame.at[best]) - x) <= HOVER_REACH ? this.frame.from + best : null;
  }

  key(event) {
    if (!this.frame?.n || this.empty) return;
    const last = this.frame.n - 1;
    const now = this.cursorIndex();
    const step = event.shiftKey ? 10 : 1;
    const target = {
      ArrowLeft: (now ?? last + step) - step, ArrowDown: (now ?? last + step) - step,
      ArrowRight: (now ?? last) + step, ArrowUp: (now ?? last) + step,
      Home: 0, End: last,
    }[event.key];
    if (event.key === 'Escape' && now !== null) { moveCursor(null, null); return; }
    if (target === undefined) return;
    event.preventDefault();
    const index = Math.min(last, Math.max(0, target));
    cursor.pointerX = null;
    moveCursor(this, this.frame.from + index);
    this.speak(index);
  }

  /** What a screen reader says about one reading. */
  speak(index) {
    setAttr(this.plot, 'aria-valuemax', String(this.frame.n - 1));
    setAttr(this.plot, 'aria-valuenow', String(index));
    setAttr(this.plot, 'aria-valuetext', this.empty ? this.emptyText.textContent
      : `${clock.format(this.frame.at[index])}: ${this.lines.map((line) => `${line.name} ${spoken(this.panel.format(line.values[index]))}`).join(', ')}`);
  }

  // --- table

  toggleTable() {
    const open = this.tableBox.hidden;
    this.tableBox.hidden = !open;
    this.plot.hidden = open;
    this.tableButton.setAttribute('aria-pressed', String(open));
    if (open && this.frame) this.drawTable();
  }

  drawTable() {
    const limit = Number.isFinite(this.limit?.value) ? [{ name: this.limit.name, constant: this.limit.value }] : [];
    const columns = [{ name: 'Time' }, ...this.lines, ...limit];
    reconcile(this.tableHead, columns, (column) => column.name, (column) => ({ el: h('th', { scope: 'col' }, column.name) }), () => {});
    const { n, at } = this.frame;
    const every = Math.max(1, Math.ceil(n / TABLE_ROWS));
    const rows = [];
    for (let i = n - 1; i >= 0; i -= every) rows.push(i);
    while (this.tableBody.rows.length < rows.length) this.tableBody.append(h('tr'));
    while (this.tableBody.rows.length > rows.length) this.tableBody.lastChild.remove();
    rows.forEach((index, r) => {
      const row = this.tableBody.rows[r];
      while (row.cells.length < columns.length) row.append(h(row.cells.length ? 'td' : 'th', row.cells.length ? null : { scope: 'row' }));
      while (row.cells.length > columns.length) row.lastChild.remove();
      columns.forEach((column, c) => setText(row.cells[c], c === 0 ? clock.format(at[index]) : this.panel.format(column.constant ?? column.values[index])));
    });
  }
}

const spoken = (text) => (text === NONE ? 'no value' : text);

function niceStep(rough) {
  const power = 10 ** Math.floor(Math.log10(rough));
  const part = rough / power;
  return (part <= 1 ? 1 : part <= 2 ? 2 : part <= 2.5 ? 2.5 : part <= 5 ? 5 : 10) * power;
}

const tooltip = $('tooltip');
const tooltipTime = h('p');
const tooltipRows = h('ul');
tooltip.append(tooltipTime, tooltipRows);

function drawTooltip() {
  const chart = cursor.chart;
  const at = chart?.cursorIndex() ?? null;
  tooltip.hidden = at === null || chart.empty || chart.plot.hidden;
  if (tooltip.hidden) return;
  setText(tooltipTime, clock.format(chart.frame.at[at]));
  const lines = [...chart.lines];
  if (Number.isFinite(chart.limit?.value)) lines.push({ name: chart.limit.name, constant: chart.limit.value });
  reconcile(tooltipRows, lines, (line) => `${line.name}|${line.style}|${line.thin}`, (line) => {
    const value = h('b');
    return { el: h('li', null, line.style ? lineKey(line) : s('svg', { class: 'key', viewBox: '0 0 26 12' }, s('path', { class: 'limit', d: 'M1 6H25' })), value, h('span', null, line.name)), value };
  }, (row, line) => setText(row.value, chart.panel.format(line.constant ?? line.values[at])));

  const box = chart.plot.getBoundingClientRect();
  const x = box.left + chart.x(chart.frame.at[at]);
  const { offsetWidth, offsetHeight } = tooltip;
  const left = x + 14 + offsetWidth > innerWidth - 8 ? x - 14 - offsetWidth : x + 14;
  const top = Math.min(innerHeight - offsetHeight - 8, Math.max(8, box.top + 6));
  tooltip.style.transform = `translate(${Math.round(Math.max(8, left))}px, ${Math.round(top)}px)`;
}

class Tile {
  constructor(panel) {
    this.panel = panel;
    this.value = h('p', { class: 'tile-value' });
    this.note = h('p', { class: 'tile-note' });
    this.extra = h('p', { class: 'tile-note' });
    this.meterFill = h('span');
    this.meter = h('div', { class: 'meter', 'aria-hidden': 'true', hidden: true }, this.meterFill);
    this.bar = h('div', { class: 'parts', 'aria-hidden': 'true' });
    this.legend = h('ul', { class: 'legend' });
    this.flow = h('div', { class: 'flow', hidden: true }, this.bar, this.legend);
    this.el = h('section', { class: panel.wide ? 'tile wide' : 'tile', 'aria-labelledby': `title-${panel.id}` },
      h('div', { class: 'tile-main' }, h('h2', { id: `title-${panel.id}` }, panel.title), this.value, this.meter, panel.wide ? null : this.note, panel.wide ? null : this.extra),
      panel.wide ? h('div', { class: 'tile-side' }, this.flow, this.note, this.extra) : null);
  }

  update(q) {
    const { value, note = '', extra = '', parts, meter } = this.panel.read(q);
    setText(this.value, value);
    setText(this.note, note);
    setText(this.extra, extra);
    this.meter.hidden = meter === undefined;
    if (meter !== undefined) this.meterFill.style.width = `${Math.min(100, meter * 100)}%`;
    this.flow.hidden = !parts;
    if (!parts) return;
    const total = parts.reduce((sum, part) => sum + part.value, 0);
    this.flow.classList.toggle('is-empty', total === 0);
    reconcile(this.bar, parts, (part) => part.name, (part) => ({ el: h('span', { class: `part s${part.style}` }) }), (row, part) => {
      row.el.style.flexGrow = String(total ? part.value / total : 0);
      row.el.hidden = part.value === 0;
    });
    reconcile(this.legend, parts, (part) => part.name, (part) => {
      const amount = h('b');
      return { el: h('li', null, h('i', { class: `swatch s${part.style}`, 'aria-hidden': 'true' }), h('span', null, part.name), amount), amount };
    }, (row, part) => setText(row.amount, total ? percent(part.value / total) : NONE));
  }
}

class Breakdown {
  constructor(panel) {
    this.panel = panel;
    this.body = h('tbody');
    this.windowHead = h('th', { scope: 'col', class: 'number' });
    this.el = h('section', { class: 'panel', id: 'panel-' + panel.id, 'aria-labelledby': `title-${panel.id}` },
      h('div', { class: 'panel-head' }, h('h2', { id: `title-${panel.id}` }, panel.title)),
      panel.hint ? h('p', { class: 'hint' }, panel.hint) : null,
      h('div', { class: 'scroll breakdown', tabindex: '0', role: 'region', 'aria-label': panel.title }, h('table', null,
        h('thead', null, h('tr', null, h('th', { scope: 'col' }, 'Name'), h('td', { class: 'share' }), this.windowHead, h('th', { scope: 'col', class: 'number' }, 'Since start'))),
        this.body)));
  }

  update(q) {
    setText(this.windowHead, `Last ${seenText(q.frame)}`);
    const rows = this.panel.rows(q).map((row) => ({ ...row, recent: q.sum(row.list), ever: q.ever(row.list) })).filter((row) => row.ever > 0);
    rows.sort((a, b) => b.ever - a.ever || a.key.localeCompare(b.key));
    const most = Math.max(...rows.map((row) => row.ever));
    reconcile(this.body, rows, (row) => row.key, (row) => {
      const fill = h('span');
      const recent = h('td', { class: 'number' });
      const ever = h('td', { class: 'number' });
      return { el: h('tr', null, h('th', { scope: 'row' }, row.name, row.detail ? h('small', null, row.detail) : null), h('td', { class: 'share', 'aria-hidden': 'true' }, h('div', { class: 'meter' }, fill)), recent, ever), fill, recent, ever };
    }, (view, row) => {
      view.fill.style.width = `${(row.ever / most) * 100}%`;
      setText(view.recent, count(row.recent));
      setText(view.ever, count(row.ever));
    });
  }
}

const WIDGETS = { tile: Tile, chart: Chart, breakdown: Breakdown };

// ---------------------------------------------------------------- 7. Overview view

const overview = {
  title: 'Overview',
  root: $('view-overview'),
  build() {
    this.blankTitle = h('h2');
    this.blankText = h('p');
    this.blankCode = h('pre', { hidden: true }, h('code'));
    this.blankLink = h('a', { href: '#/overview', class: 'button', hidden: true }, 'Show all caches');
    this.blank = h('div', { class: 'blank', hidden: true }, this.blankTitle, this.blankText, this.blankCode, this.blankLink);
    this.strip = h('div', { class: 'strip' });
    this.grid = h('div', { class: 'grid-panels' });
    this.widgets = PANELS.map((panel) => {
      const widget = new WIDGETS[panel.kind](panel);
      (panel.kind === 'tile' ? this.strip : this.grid).append(widget.el);
      return widget;
    });
    this.root.append(this.blank, this.strip, this.grid);
  },
  update(frame) {
    const q = new Query(frame, state.cache);
    const known = state.cache === null ? store.caches.size > 0 : store.caches.has(state.cache);
    this.showBlank(known, q);
    this.strip.hidden = !known;
    for (const widget of this.widgets) {
      const visible = (known || widget.panel.always === true) && (widget.panel.when?.(q) ?? true);
      widget.el.hidden = !visible;
      if (visible) widget.update(q);
    }
  },
  showBlank(known, q) {
    const never = (...names) => names.every((name) => q.ever(q.pick(name)) === 0);
    // A database that is down fails the first call of a request, which is not a lookup. That must not look like an idle cache.
    const failing = known && never(LOOKUPS) && !never(ERRORS);
    const quiet = failing || (known && never(LOOKUPS, WRITES, REMOVALS));
    this.blank.hidden = known && !quiet;
    this.blank.classList.toggle('is-small', quiet);
    this.blankLink.hidden = known || state.cache === null;
    this.blankCode.hidden = known || state.cache !== null;
    if (failing) {
      setText(this.blankTitle, 'Calls are failing');
      setText(this.blankText, 'The store throws before a lookup can run, so there are errors but no lookups. A database that is down looks like this. Errors by operation, below, shows which calls fail and why.');
    } else if (quiet) {
      setText(this.blankTitle, 'No traffic yet');
      setText(this.blankText, 'The cache is ready but nobody has asked it anything. Send your app a request and the numbers appear within two seconds.');
    } else if (!known && state.cache !== null) {
      setText(this.blankTitle, 'Nothing from this cache yet');
      setText(this.blankText, `“${state.cache}” has not reported anything since the app started. It appears once the app has created it, or with its first lookup if its store does not track its size.`);
    } else if (!known) {
      setText(this.blankTitle, 'No cache yet');
      setText(this.blankText, 'The app is running, but no Semdis cache has reported anything. A cache appears once the app has created it. One whose store does not track its size, like the PostgreSQL one, appears with its first lookup. If this stays empty, check that AddSemdisDashboard() or AddMetrics() is called on the same service collection as AddSemdis():');
      setText(this.blankCode.firstChild, 'builder.Services.AddSemdis(builder.Configuration.GetSection("Semdis"))\n    .AddCache("faq");\nbuilder.Services.AddSemdisDashboard();');
    }
  },
};

// ---------------------------------------------------------------- 8. Caches view

const CACHE_COLUMNS = [
  { id: 'name', title: 'Cache' },
  { id: 'hit', title: 'Hit rate', number: true, text: (row) => percent(row.hit) },
  { id: 'rate', title: 'Lookups', number: true, text: (row) => rate(row.rate) },
  { id: 'trend', title: 'Trend' },
  { id: 'p95', title: 'p95, est.', number: true, text: (row) => describe(row.estimate, seconds) },
  { id: 'entries', title: 'Entries', number: true, text: (row) => (Number.isFinite(row.entries) ? count(row.entries) + (Number.isFinite(row.entriesLimit) ? ` of ${count(row.entriesLimit)}` : '') : 'Not available') },
  { id: 'size', title: 'Size', number: true, text: (row) => (Number.isFinite(row.size) ? bytes(row.size) + (Number.isFinite(row.sizeLimit) ? ` of ${bytes(row.sizeLimit)}` : '') : 'Not available') },
  { id: 'errors', title: 'Errors', number: true, text: (row) => count(row.errors) },
];

const caches = {
  title: 'Caches',
  root: $('view-caches'),
  sort: { id: 'name', down: false },
  build() {
    this.heads = CACHE_COLUMNS.map((column) => {
      const cell = h('th', { scope: 'col', class: column.number ? 'number' : undefined });
      if (column.id === 'trend') cell.append(column.title);
      else cell.append(h('button', { type: 'button', onclick: () => this.sortBy(column) }, column.title, s('svg', { viewBox: '0 0 10 10', 'aria-hidden': 'true' }, s('path'))));
      return cell;
    });
    this.body = h('tbody');
    this.note = h('p', { class: 'hint' });
    this.empty = h('p', { class: 'nothing', hidden: true }, 'No cache yet. A cache appears here once the app has created it. One whose store does not track its size appears with its first lookup.');
    this.box = h('div', { class: 'scroll', tabindex: '0', role: 'region', 'aria-label': 'Caches' }, h('table', { class: 'caches' }, h('thead', null, h('tr', null, ...this.heads)), this.body));
    this.root.append(h('section', { class: 'panel' }, this.note, this.box, this.empty));
  },
  sortBy(column) {
    const same = this.sort.id === column.id;
    this.sort = { id: column.id, down: same ? !this.sort.down : column.number === true };
    invalidate();
  },
  row(frame, name) {
    const q = new Query(frame, name);
    const finished = q.pick(LOOKUP_TIME, { [RESULT]: FINISHED });
    const lookups = q.rate(q.pick(LOOKUPS));
    const estimate = q.quantile(finished, 0.95, q.sum(finished) === 0);
    return {
      name, estimate, lookups,
      hit: hitRate(q).value,
      rate: latestOf(lookups),
      p95: estimate.value,
      entries: currentGauge(q, ENTRIES),
      entriesLimit: limitOf(q, ENTRIES, ENTRIES_LIMIT),
      size: currentGauge(q, SIZE),
      sizeLimit: limitOf(q, SIZE, SIZE_LIMIT),
      errors: q.ever(q.pick(ERRORS)),
    };
  },
  update(frame) {
    setText(this.note, `Hit rate and p95 cover the last ${seenText(frame)}, or everything since start when a cache was idle. Errors are since start.`);
    this.empty.hidden = store.caches.size > 0;
    this.box.hidden = store.caches.size === 0;
    const { id, down } = this.sort;
    this.heads.forEach((head, i) => {
      const active = CACHE_COLUMNS[i].id === id;
      if (active) setAttr(head, 'aria-sort', down ? 'descending' : 'ascending');
      else head.removeAttribute('aria-sort');
      const arrow = head.querySelector('path');
      if (arrow) setAttr(arrow, 'd', active ? (down ? 'M2 3.5L5 7L8 3.5' : 'M2 6.5L5 3L8 6.5') : '');
    });
    const rows = [...store.caches].map((name) => this.row(frame, name));
    const byName = (a, b) => a.name.localeCompare(b.name);
    rows.sort((a, b) => {
      if (id === 'name') return down ? byName(b, a) : byName(a, b);
      // Missing values go last whichever way the column is sorted.
      const [x, y] = [a[id], b[id]].map((value) => (Number.isFinite(value) ? value : null));
      if (x === null || y === null) return x === y ? byName(a, b) : x === null ? 1 : -1;
      return (down ? y - x : x - y) || byName(a, b);
    });
    reconcile(this.body, rows, (row) => row.name, (row) => {
      const trend = spark();
      const cells = CACHE_COLUMNS.map((column) => {
        if (column.id === 'name') return h('th', { scope: 'row' }, h('a', { href: hashFor('overview', row.name), title: row.name }, row.name));
        return h('td', { class: column.number ? 'number' : undefined }, column.id === 'trend' ? trend.el : '');
      });
      // The whole row is a bigger target for the pointer. The link in it serves the keyboard.
      const el = h('tr', { onclick: (e) => { if (!e.target.closest('a') && !getSelection().toString()) location.hash = hashFor('overview', row.name); } }, ...cells);
      return { el, cells, trend };
    }, (view, row) => {
      CACHE_COLUMNS.forEach((column, i) => { if (column.text) setText(view.cells[i], column.text(row)); });
      view.cells[CACHE_COLUMNS.findIndex((column) => column.id === 'errors')].classList.toggle('has-errors', row.errors > 0);
      drawSpark(view.trend, row.lookups, frame);
    });
  },
};

const SPARK = { width: 96, height: 22 };

function spark() {
  const path = s('path');
  return { el: s('svg', { class: 'spark', viewBox: `0 0 ${SPARK.width} ${SPARK.height}`, 'aria-hidden': 'true' }, path), path };
}

function drawSpark(view, values, frame) {
  let low = Infinity;
  let high = -Infinity;
  for (const value of values) if (Number.isFinite(value)) { low = Math.min(low, value); high = Math.max(high, value); }
  if (low > 0 && low > high * 0.5) low = high - (high - low) * 1.25; // show the movement of a large, steady gauge
  else low = Math.min(0, low);
  const range = high - low || 1;
  let d = '';
  let open = false;
  for (let i = 0; i < values.length; i++) {
    if (!Number.isFinite(values[i])) { open = false; continue; }
    if (frame.gap[i]) open = false;
    const x = 1 + ((frame.at[i] - frame.start) / (frame.end - frame.start)) * (SPARK.width - 2);
    const y = SPARK.height - 2 - (high === low ? 0.5 : (values[i] - low) / range) * (SPARK.height - 4);
    d += open ? `L${x.toFixed(1)} ${y.toFixed(1)}` : `M${x.toFixed(1)} ${y.toFixed(1)}h0.01`;
    open = true;
  }
  setAttr(view.path, 'd', d);
}

// ---------------------------------------------------------------- 9. Metrics view: every series in the feed, known to this page or not

const metrics = {
  title: 'Metrics',
  root: $('view-metrics'),
  text: '',
  closed: new Set(),
  full: new Set(),
  build() {
    this.search = h('input', { type: 'search', id: 'metric-search', placeholder: 'Name, tag or value', autocomplete: 'off', spellcheck: 'false', oninput: () => { this.text = this.search.value; invalidate(); } });
    this.total = h('p', { class: 'hint' });
    this.list = h('div', { class: 'groups' });
    this.empty = h('p', { class: 'nothing', hidden: true });
    this.root.append(h('div', { class: 'search' }, h('label', { for: 'metric-search' }, 'Search'), this.search, this.total), this.list, this.empty);
  },
  update(frame) {
    const wanted = this.text.toLowerCase().split(/\s+/).filter(Boolean);
    const q = new Query(frame, state.cache);
    let shown = 0;
    let all = 0;
    const groups = [];
    for (const name of [...store.byName.keys()].sort()) {
      const inCache = q.pick(name);
      all += inCache.length;
      const list = inCache.filter((series) => {
        const text = (name + ' ' + tagText(series, true)).toLowerCase();
        return wanted.every((word) => text.includes(word));
      });
      if (!list.length) continue;
      shown += list.length;
      // A fixed order is easier to watch. Only a list that gets cut short puts its biggest series first.
      list.sort((a, b) => (list.length > ROWS_PER_GROUP ? b.latest - a.latest : 0) || a.key.localeCompare(b.key));
      groups.push({ name, list, kind: list[0].kind, label: list[0].label, unit: list[0].unit });
    }
    setText(this.total, wanted.length ? `${count(shown)} of ${plural(all, 'series', 'series')}` : plural(all, 'series', 'series'));
    this.empty.hidden = groups.length > 0;
    setText(this.empty, wanted.length ? `Nothing matches “${this.text.trim()}”.` : 'The feed has no metrics yet.');
    reconcile(this.list, groups, (group) => `${group.name}|${group.kind}`, (group) => this.createGroup(group), (view, group) => this.updateGroup(view, group, q));
  },
  createGroup(group) {
    const size = h('span', { class: 'group-size' });
    const heads = { counter: ['Total', 'Per second'], gauge: ['Now'], histogram: ['Count', 'Per second', 'Average', 'p50, est.', 'p95, est.'] }[group.kind];
    const body = h('tbody');
    const more = h('button', { type: 'button', class: 'button', hidden: true, onclick: () => { this.full.add(group.name); invalidate(); } });
    const el = h('details', { class: 'panel group', open: !this.closed.has(group.name), ontoggle: () => { this.closed[el.open ? 'delete' : 'add'](group.name); invalidate(); } },
      h('summary', null, h('code', null, group.name), h('span', { class: 'group-kind' }, group.label + (group.unit ? `, ${group.unit}` : '')), size),
      h('div', { class: 'scroll', tabindex: '0', role: 'region', 'aria-label': group.name }, h('table', null,
        h('thead', null, h('tr', null, h('th', { scope: 'col' }, 'Tags'), h('th', { scope: 'col' }, 'Trend'), ...heads.map((head) => h('th', { scope: 'col', class: 'number' }, head)))), body)),
      more);
    return { el, size, body, more };
  },
  updateGroup(view, group, q) {
    setText(view.size, plural(group.list.length, 'series', 'series'));
    if (!view.el.open) return;
    const visible = this.full.has(group.name) ? group.list : group.list.slice(0, ROWS_PER_GROUP);
    view.more.hidden = visible.length === group.list.length;
    setText(view.more, `Show all ${count(group.list.length)}`);
    const format = formatFor(group.unit);
    reconcile(view.body, visible, (series) => series.key, (series) => {
      const trend = spark();
      const values = { counter: 2, gauge: 1, histogram: 5 }[group.kind];
      const cells = Array.from({ length: values }, () => h('td', { class: 'number' }));
      return { el: h('tr', null, h('th', { scope: 'row', class: 'tags' }, ...tagNodes(series)), h('td', null, trend.el), ...cells), trend, cells };
    }, (row, series) => {
      const one = [series];
      const line = group.kind === 'gauge' ? q.gauge(one) : q.rate(one);
      drawSpark(row.trend, line, q.frame);
      let texts;
      if (group.kind === 'gauge') texts = [series.seen === store.tick ? format(series.latest) : 'Not reported'];
      else if (group.kind === 'counter') texts = [format(series.latest), rate(latestOf(line))];
      else {
        const ever = q.sum(one) === 0;
        texts = [count(series.latest), rate(latestOf(line)), format(series.latest ? series.sum / series.latest : NaN), describe(q.quantile(one, 0.5, ever), format), describe(q.quantile(one, 0.95, ever), format)];
      }
      texts.forEach((text, i) => setText(row.cells[i], text));
    });
  },
};

const tagText = (series) => Object.entries(series.tags).map(([tag, value]) => `${tag}=${value}`).join(' ');

function tagNodes(series) {
  const entries = Object.entries(series.tags);
  if (!entries.length) return [h('span', { class: 'no-tags' }, 'No tags')];
  return entries.map(([tag, value]) => h('span', { class: 'tag', title: `${tag}=${value}` }, h('span', null, tag.replace(/^semdis\./, '')), h('b', null, String(value))));
}

// ---------------------------------------------------------------- 10. Notices and status

const views = { overview, caches, metrics };

const state = {
  view: 'overview',
  cache: null, // null means all caches
  minutes: [1, 5, 15].includes(Number(saved.get('window'))) ? Number(saved.get('window')) : 5,
  paused: false,
  connection: 'loading', // loading, live, lost, schema
  problem: '',
  readAt: 0, // performance.now() of the last good reading
  retryAt: 0,
  restartedAt: 0,
  focusSearch: false, // set by the "/" shortcut; the search box may not exist until the view is drawn
  raw: '',
};

const notices = $('notices');

/** The messages above the page, most urgent first. */
function currentNotices() {
  const list = [];
  if (state.connection === 'schema') {
    list.push({ id: 'schema', strong: 'This page is out of date.', text: `The app sends feed version ${state.problem}, and this page reads version ${SCHEMA}. Reload to get the matching page.`, action: 'Reload', run: () => location.reload() });
  }
  if (state.connection === 'lost') {
    const age = store.tick ? ` Showing the numbers from ${clock.format(latestAt())}.` : '';
    list.push({ id: 'lost', strong: 'Can’t read the feed.', text: state.problem + age, action: 'Try now', run: () => (state.paused ? setPaused(false) : poll()) });
  }
  if (state.restartedAt && performance.now() - state.restartedAt < RESTART_NOTICE_MS) {
    list.push({ id: 'restart', strong: 'The app restarted.', text: 'Its counters began again from zero, so the charts did too.', action: 'Dismiss', run: () => { state.restartedAt = 0; invalidate(); } });
  }
  const missing = store.dropped + store.notKept;
  if (missing > 0) {
    list.push({ id: 'dropped', strong: `${count(missing)} series or instruments missing.`, text: `The collector keeps at most ${count(MAX_SERIES)} series and 500 instruments, so some numbers here are too low or not there. In Metrics, look for a tag with too many different values, or for too many instrument names.` });
  }
  return list;
}

function drawNotices() {
  reconcile(notices, currentNotices(), (notice) => notice.id, (notice) => {
    const strong = h('strong');
    const text = h('span');
    const button = notice.action ? h('button', { type: 'button', class: 'button', onclick: () => row.run() }, notice.action) : null;
    const row = { el: h('div', { class: `notice ${notice.id}` }, h('p', null, strong, ' ', text), button), strong, text, run: notice.run };
    return row;
  }, (row, notice) => {
    row.run = notice.run;
    setText(row.strong, notice.strong);
    setText(row.text, notice.text);
  });
}

// Each status has its own shape and its own word.
const STATUS_SHAPES = { live: 'M2 6a4 4 0 1 0 8 0a4 4 0 1 0-8 0z', loading: 'M2 6a4 4 0 1 0 8 0a4 4 0 1 0-8 0z', paused: 'M3 2h2v8H3zM7 2h2v8H7z', stale: 'M6 1l5 9.5H1z' };

function drawStatus() {
  const age = duration(performance.now() - state.readAt);
  let name = 'live';
  let text = `Live, updated ${age} ago`;
  if (state.paused) [name, text] = ['paused', store.tick ? `Paused at ${clock.format(latestAt())}` : 'Paused'];
  else if (state.connection === 'loading') [name, text] = ['loading', 'Reading the feed'];
  else if (state.connection === 'schema') [name, text] = ['stale', 'Stopped'];
  else if (state.connection === 'lost') {
    const wait = Math.ceil((state.retryAt - performance.now()) / 1000);
    const what = store.tick ? 'Stale' : 'Not connected';
    [name, text] = ['stale', wait > 0 ? `${what}, retrying in ${wait} s` : `${what}, retrying`];
  }
  const el = $('status');
  if (el.dataset.state !== name) {
    el.dataset.state = name;
    el.querySelector('path').setAttribute('d', STATUS_SHAPES[name]);
  }
  setText($('status-text'), text);
  document.body.classList.toggle('is-stale', name === 'stale');
}

/** Speaks a change of state to screen readers. Never called for ordinary readings. */
function announce(text) {
  $('announcer').textContent = text;
}

function drawAbout() {
  const instance = store.instance;
  const about = $('about');
  about.hidden = !instance;
  if (!instance) return;
  const started = Date.parse(instance.startedAt);
  const facts = [
    { name: 'Semdis', value: String(instance.semdisVersion ?? NONE) },
    { name: 'Runtime', value: [instance.runtime, instance.architecture].filter(Boolean).join(', ') || NONE },
    { name: 'Counting for', value: duration(latestAt() - started) },
  ];
  reconcile(about, facts, (fact) => fact.name, (fact) => {
    const value = h('dd');
    return { el: h('div', null, h('dt', null, fact.name), value), value };
  }, (row, fact) => { setText(row.value, fact.value); setAttr(row.value, 'title', fact.value); });
}

// ---------------------------------------------------------------- Rendering: at most once per frame, only the view on screen

let scheduled = false;
function invalidate() {
  if (scheduled) return;
  scheduled = true;
  requestAnimationFrame(() => { scheduled = false; render(); });
}

function render() {
  drawStatus();
  drawNotices();
  const view = views[state.view];
  setText($('view-title'), view.title);
  $('cache-field').hidden = state.view === 'caches';
  for (const [name, other] of Object.entries(views)) other.root.hidden = name !== state.view || !store.tick;
  document.body.classList.toggle('is-loading', !store.tick);
  drawCachePicker();
  if (!store.tick) return;
  drawAbout();
  if (!view.built) { view.build(); view.built = true; }
  view.update(createFrame(state.minutes));
  if (state.focusSearch && view === metrics) { state.focusSearch = false; metrics.search.focus(); }
  // A resting pointer keeps its place on the screen while the lines move under it.
  if (cursor.chart && cursor.pointerX !== null) {
    const tick = cursor.chart.tickAt(cursor.pointerX);
    moveCursor(tick === null ? null : cursor.chart, tick);
  } else {
    drawTooltip();
  }
}

function drawCachePicker() {
  const picker = $('cache');
  const names = [...store.caches].sort((a, b) => a.localeCompare(b));
  if (state.cache !== null && !store.caches.has(state.cache)) names.push(state.cache);
  const options = [{ value: '', text: names.length === 1 && state.cache === null ? `All (${names[0]})` : 'All caches' }, ...names.map((name) => ({ value: 'c:' + name, text: name }))];
  reconcile(picker, options, (option) => option.value, (option) => ({ el: h('option', { value: option.value }) }), (row, option) => setText(row.el, option.text));
  const wanted = state.cache === null ? '' : 'c:' + state.cache;
  if (picker.value !== wanted) picker.value = wanted;
}

// ---------------------------------------------------------------- 11. Polling: one request at a time, each with a deadline

const FEED = location.pathname.replace(/\/+$/, '') + '/feed';
let timer = 0;
let request = null;
let failures = 0;

function schedule(delay) {
  clearTimeout(timer);
  timer = setTimeout(poll, delay);
}

async function readFeed(signal) {
  const response = await fetch(FEED, { signal, cache: 'no-store', headers: { accept: 'application/json' } });
  if (response.status === 404) throw new Problem('The app answers, but not with the dashboard feed. It may have restarted without the dashboard, or this address is not allowed to read it.');
  if (response.status === 401 || response.status === 403) throw new Problem('You are signed out. Sign in to the app again, then reload.');
  if (!response.ok) throw new Problem(`The app answered with error ${response.status}.`);
  const raw = await response.text();
  try {
    return { raw, feed: JSON.parse(raw) };
  } catch {
    throw new Problem('The app answered with something other than the feed. If it uses a sign-in page, sign in again and reload.');
  }
}

/** An error whose message is written for the reader. */
class Problem extends Error {}

async function poll() {
  clearTimeout(timer);
  if (request || state.paused || state.connection === 'schema') return;
  const started = performance.now();
  const mine = (request = new AbortController());
  const deadline = setTimeout(() => mine.abort(), TIMEOUT_MS);
  let delay = POLL_MS;
  try {
    const { raw, feed } = await readFeed(mine.signal);
    if (state.paused) return;
    accept(raw, feed);
    failures = 0;
    delay = Math.max(100, POLL_MS - (performance.now() - started));
  } catch (error) {
    if (state.paused) return;
    failures++;
    delay = Math.min(MAX_BACKOFF_MS, POLL_MS * 2 ** (failures - 1));
    lose(error, delay);
  } finally {
    clearTimeout(deadline);
    request = null;
    if (!state.paused && state.connection !== 'schema') schedule(delay);
    invalidate();
  }
}

function accept(raw, feed) {
  if (feed?.schema !== SCHEMA) {
    state.connection = 'schema';
    state.problem = String(feed?.schema ?? 'unknown').slice(0, 20);
    announce('This page is out of date. Reload it.');
    return;
  }
  const before = store.instance?.id;
  if (before !== undefined && before !== feed.instance?.id) {
    resetStore();
    state.restartedAt = performance.now();
    announce('The app restarted. The charts start again.');
  } else if (state.connection === 'lost') {
    announce('Reading the feed again.');
  }
  store.instance = feed.instance ?? {};
  record(feed);
  state.raw = raw;
  state.readAt = performance.now();
  state.connection = 'live';
  $('copy').disabled = false;
}

function lose(error, delay) {
  if (state.connection !== 'lost') announce('Can’t read the feed. The numbers are out of date.');
  state.connection = 'lost';
  state.retryAt = performance.now() + delay;
  if (error instanceof Problem) state.problem = error.message;
  else if (error.name === 'AbortError') state.problem = `The app did not answer within ${TIMEOUT_MS / 1000} seconds.`;
  else state.problem = 'The app is not answering. It may have stopped, or be sitting at a breakpoint.';
}

function setPaused(paused) {
  state.paused = paused;
  const button = $('pause');
  setText(button.querySelector('span'), paused ? 'Resume' : 'Pause');
  button.querySelector('use').setAttribute('href', paused ? '#i-play' : '#i-pause');
  announce(paused ? 'Paused' : 'Resumed');
  if (paused) { clearTimeout(timer); request?.abort(); } else poll();
  invalidate();
}

// ---------------------------------------------------------------- 12. Controls and start

const hashFor = (view, cache) => `#/${view}` + (cache === null ? '' : `?cache=${encodeURIComponent(cache)}`);

function readHash() {
  const [path, search] = location.hash.replace(/^#\/?/, '').split('?');
  const cache = new URLSearchParams(search ?? '').get('cache');
  const view = path in views && Object.hasOwn(views, path) ? path : 'overview';
  const changed = view !== state.view;
  state.view = view;
  state.cache = cache;
  document.title = `${views[view].title}${cache === null ? '' : ', ' + cache} - Semdis dashboard`;
  for (const link of document.querySelectorAll('.rail nav a')) {
    const target = link.dataset.view;
    // The chosen cache stays chosen while you move between views.
    link.href = hashFor(target, cache);
    if (target === view) link.setAttribute('aria-current', 'page');
    else link.removeAttribute('aria-current');
  }
  moveCursor(null, null);
  if (changed) scrollTo(0, 0);
  invalidate();
}

function setMinutes(minutes) {
  state.minutes = minutes;
  saved.set('window', String(minutes));
  for (const input of document.querySelectorAll('input[name="window"]')) input.checked = Number(input.value) === minutes;
  invalidate();
}

function setTheme(theme) {
  if (theme === 'light' || theme === 'dark') document.documentElement.dataset.theme = theme;
  else delete document.documentElement.dataset.theme;
  $('theme').value = theme;
}

async function copyFeed() {
  const label = $('copy').querySelector('span');
  let text = state.raw;
  try { text = JSON.stringify(JSON.parse(text), null, 2); } catch { /* copy it as it came */ }
  let copied = true;
  try {
    await navigator.clipboard.writeText(text);
  } catch {
    // No clipboard API on plain http with a host name other than localhost.
    const area = h('textarea', { class: 'sr', 'aria-hidden': 'true' });
    area.value = text;
    document.body.append(area);
    area.select();
    copied = document.execCommand('copy');
    area.remove();
    $('copy').focus();
  }
  setText(label, copied ? 'Copied' : 'Copy failed');
  announce(copied ? 'Copied the feed as JSON' : 'Could not copy the feed');
  setTimeout(() => setText(label, 'Copy JSON'), 1600);
}

const SHORTCUTS = {
  o: () => { location.hash = hashFor('overview', state.cache); },
  c: () => { location.hash = hashFor('caches', state.cache); },
  m: () => { location.hash = hashFor('metrics', state.cache); },
  p: () => setPaused(!state.paused),
  '[': () => setMinutes(state.minutes === 15 ? 5 : 1),
  ']': () => setMinutes(state.minutes === 1 ? 5 : 15),
  '/': () => { state.focusSearch = true; location.hash = hashFor('metrics', state.cache); invalidate(); },
  '?': () => $('keys').showModal(),
};

function onKey(event) {
  if (event.ctrlKey || event.metaKey || event.altKey || event.defaultPrevented || !$('keys-enabled').checked || $('keys').open) return;
  if (event.target.closest?.('input:not([type="radio"], [type="checkbox"]), select, textarea')) return;
  const run = SHORTCUTS[event.key];
  if (!run) return;
  event.preventDefault();
  run();
}

function start() {
  // The hash holds the view, so the skip link moves the focus itself.
  document.querySelector('.skip').addEventListener('click', (e) => { e.preventDefault(); $('main').focus(); });
  setTheme(saved.get('theme') ?? 'system');
  $('theme').addEventListener('change', (e) => { setTheme(e.target.value); saved.set('theme', e.target.value); });
  setMinutes(state.minutes);
  for (const input of document.querySelectorAll('input[name="window"]')) input.addEventListener('change', () => setMinutes(Number(input.value)));
  $('cache').addEventListener('change', (e) => { location.hash = hashFor(state.view, e.target.value === '' ? null : e.target.value.slice(2)); });
  $('pause').addEventListener('click', () => setPaused(!state.paused));
  $('copy').addEventListener('click', copyFeed);
  $('keys-open').addEventListener('click', () => $('keys').showModal());
  $('keys-close').addEventListener('click', () => $('keys').close());
  $('keys-enabled').checked = saved.get('keys') !== 'off';
  $('keys-enabled').addEventListener('change', (e) => saved.set('keys', e.target.checked ? 'on' : 'off'));
  addEventListener('keydown', onKey);
  addEventListener('hashchange', readHash);
  addEventListener('scroll', drawTooltip, { passive: true });
  // Browsers slow the timers of a hidden tab, so catch up as soon as it is shown. Longer pauses show as a gap in the lines.
  document.addEventListener('visibilitychange', () => {
    if (document.hidden) return;
    invalidate();
    if (state.connection !== 'lost' && performance.now() - state.readAt > POLL_MS) poll();
  });
  setInterval(() => { if (!document.hidden) drawStatus(); }, 1000);
  readHash();
  poll();
}

start();
