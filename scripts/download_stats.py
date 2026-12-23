#!/usr/bin/env python3
"""Track GitHub release downloads and draw a daily stacked bar chart (SVG).

GitHub only keeps a running total per release file, so this script saves a
snapshot every day (stats/downloads.json) and turns the differences
into daily numbers. Only the Python standard library is used.
"""
import json
import math
import os
import re
import urllib.request
import datetime as dt
from pathlib import Path
from xml.sax.saxutils import escape

REPO = os.environ.get("GITHUB_REPOSITORY", "Amirhoshein/hshgamepad")
TOKEN = os.environ.get("GITHUB_TOKEN")
ROOT = Path(__file__).resolve().parent.parent
DATA_FILE = ROOT / "stats" / "downloads.json"
SVG_FILE = ROOT / "stats" / "monthly-downloads.svg"  # old name kept so the README links still work
TOTAL_SVG_FILE = ROOT / "stats" / "total-downloads.svg"

DAYS = 30  # number of columns in the daily chart
MONTH_NAMES = ["Jan", "Feb", "Mar", "Apr", "May", "Jun",
               "Jul", "Aug", "Sep", "Oct", "Nov", "Dec"]
LATEST_COLOR = "#2f81f7"                        # newest version: always blue
OLD_COLORS = ["#8c959f", "#b6bec8", "#656d76"]  # previous versions, newest first
OTHER_COLOR = "#d0d7de"                         # everything older than those


# ---------------------------------------------------------------- fetching
def api(url):
    headers = {"Accept": "application/vnd.github+json",
               "User-Agent": "download-stats-script"}
    if TOKEN:
        headers["Authorization"] = f"Bearer {TOKEN}"
    with urllib.request.urlopen(urllib.request.Request(url, headers=headers), timeout=30) as r:
        return json.load(r)


def fetch_counts():
    """{tag: total downloads of all files in that release}"""
    counts, page = {}, 1
    while True:
        releases = api(f"https://api.github.com/repos/{REPO}/releases?per_page=100&page={page}")
        for rel in releases:
            if rel.get("draft"):
                continue
            counts[rel["tag_name"]] = sum(a["download_count"] for a in rel["assets"])
        if len(releases) < 100:
            return counts
        page += 1


# ------------------------------------------------------------------- maths
def daily_deltas(snapshots):
    """{'2026-12-21': {tag: downloads_on_that_day}} from cumulative snapshots."""
    out, last = {}, {}
    for i, day in enumerate(sorted(snapshots)):
        for tag, total in snapshots[day].items():
            if i > 0:
                gained = max(0, total - last.get(tag, 0))
                if gained:
                    out.setdefault(day, {})[tag] = gained
            last[tag] = total  # first snapshot is only a baseline
    return out


def version_key(tag):
    return [int(x) for x in re.findall(r"\d+", tag)] or [0]


def nice_top(v):
    if v <= 5:
        return 5
    exp = 10 ** int(math.floor(math.log10(v)))
    for m in (1, 2, 2.5, 5, 10):
        if v <= m * exp:
            return int(m * exp)
    return int(10 * exp)



def daily_totals(snapshots):
    """[(day, running total)] built from the same gains as the monthly chart,
    so deleted files never make the line go down."""
    out, last, total = [], {}, 0
    for i, day in enumerate(sorted(snapshots)):
        for tag, n in snapshots[day].items():
            total += n if i == 0 else max(0, n - last.get(tag, 0))
            last[tag] = n
        out.append((day, total))
    return out


def smooth_path(pts):
    """Smooth curve through points that never overshoots (monotone cubic)."""
    n = len(pts)
    if n < 2:
        return ""
    if n == 2:
        return f"M{pts[0][0]:.1f},{pts[0][1]:.1f}L{pts[1][0]:.1f},{pts[1][1]:.1f}"
    dx = [pts[i + 1][0] - pts[i][0] for i in range(n - 1)]
    m = [(pts[i + 1][1] - pts[i][1]) / dx[i] for i in range(n - 1)]
    t = [m[0]] + [(m[i - 1] + m[i]) / 2 if m[i - 1] * m[i] > 0 else 0 for i in range(1, n - 1)] + [m[-1]]
    for i in range(n - 1):
        if m[i] == 0:
            t[i] = t[i + 1] = 0
            continue
        a, b = t[i] / m[i], t[i + 1] / m[i]
        s = a * a + b * b
        if s > 9:
            k = 3 / math.sqrt(s)
            t[i], t[i + 1] = k * a * m[i], k * b * m[i]
    d = [f"M{pts[0][0]:.1f},{pts[0][1]:.1f}"]
    for i in range(n - 1):
        h = dx[i] / 3
        d.append(f"C{pts[i][0] + h:.1f},{pts[i][1] + t[i] * h:.1f} "
                 f"{pts[i + 1][0] - h:.1f},{pts[i + 1][1] - t[i + 1] * h:.1f} "
                 f"{pts[i + 1][0]:.1f},{pts[i + 1][1]:.1f}")
    return "".join(d)


def value_axis(lo, hi):
    """Axis that does not have to start at 0, so small changes stay visible."""
    span = max(hi - lo, 4)
    lo_p, hi_p = lo - span * 0.1, hi + span * 0.15
    raw = (hi_p - lo_p) / 4
    exp = 10 ** int(math.floor(math.log10(raw)))
    step = max(1, int(next(k * exp for k in (1, 2, 2.5, 5, 10) if k * exp >= raw)))
    y0 = max(0, math.floor(lo_p / step) * step)
    y1 = math.ceil(hi_p / step) * step
    return y0, max(y1, y0 + step), step


# ---------------------------------------------------------------- drawing
def render(data, today):
    snaps = data["snapshots"]
    days = sorted(snaps)
    deltas = daily_deltas(snaps)

    # 30 columns: fill from the left at first, then slide with today on the right
    end = dt.date.fromisoformat(today)
    start = max(dt.date.fromisoformat(days[0]), end - dt.timedelta(days=DAYS - 1))
    dates = [start + dt.timedelta(days=k) for k in range(DAYS)]
    keys = [d.isoformat() for d in dates]

    # newest version first, taken from today's release list
    latest = max(snaps[days[-1]], key=version_key)
    seen = {t for k in keys for t in deltas.get(k, {})}
    older = sorted(seen - {latest}, key=version_key, reverse=True)
    shown, rest = older[:len(OLD_COLORS)], set(older[len(OLD_COLORS):])

    # (legend label, color, tags); drawn bottom-up, so the latest sits at the base
    series = [(f"{latest} (latest)", LATEST_COLOR, {latest})]
    series += [(t, OLD_COLORS[i], {t}) for i, t in enumerate(shown)]
    if rest:
        series.append(("older versions", OTHER_COLOR, rest))

    totals = [sum(deltas.get(k, {}).values()) for k in keys]
    top = nice_top(max(totals))
    all_time = sum(snaps[days[-1]].values())

    # legend layout (wraps into rows)
    W, L, R, T = 860, 64, 24, 86
    plot_w, plot_h = W - L - R, 250
    legend, x, row = [], 0, 0
    for t, c, _ in series:
        w = 30 + 7.2 * len(t)
        if x + w > plot_w and x > 0:
            x, row = 0, row + 1
        legend.append((t, c, x, row))
        x += w + 12
    legend_rows = row + 1
    H = T + plot_h + 52 + legend_rows * 22 + 16

    f = []
    f.append(f'<svg xmlns="http://www.w3.org/2000/svg" width="{W}" height="{H}" viewBox="0 0 {W} {H}" '
             'font-family="-apple-system,Segoe UI,Helvetica,Arial,sans-serif" role="img" '
             'aria-label="Daily downloads of all releases">')
    f.append('<style>.bg{fill:#fff}.t{fill:#1f2328}.m{fill:#656d76}.g{stroke:#d0d7de;stroke-width:1}'
             '@media (prefers-color-scheme:dark){.bg{fill:#0d1117}.t{fill:#e6edf3}.m{fill:#8b949e}.g{stroke:#30363d}}</style>')
    f.append(f'<rect class="bg" width="{W}" height="{H}" rx="10"/>')
    f.append(f'<text class="t" x="{L}" y="34" font-size="18" font-weight="600">Downloads per day (last {DAYS} days)</text>')
    f.append(f'<text class="m" x="{L}" y="55" font-size="12.5">{all_time:,} downloads in total · '
             f'tracking since {days[0]} · updated {today}</text>')

    # grid + y axis
    for i in range(6):
        val = top * i // 5
        y = T + plot_h - plot_h * i / 5
        f.append(f'<line class="g" x1="{L}" x2="{W - R}" y1="{y:.1f}" y2="{y:.1f}"/>')
        f.append(f'<text class="m" x="{L - 8}" y="{y + 4:.1f}" font-size="11.5" text-anchor="end">{val:,}</text>')

    # bars
    slot = plot_w / DAYS
    bw = slot * 0.7
    for i, (date, key) in enumerate(zip(dates, keys)):
        bx = L + slot * i + (slot - bw) / 2
        cx = bx + bw / 2
        base = T + plot_h
        label = f"{MONTH_NAMES[date.month - 1]} {date.day}"
        for name, c, group in series:
            v = sum(deltas.get(key, {}).get(t, 0) for t in group)
            if not v:
                continue
            h = plot_h * v / top
            base -= h
            f.append(f'<rect x="{bx:.1f}" y="{base:.1f}" width="{bw:.1f}" height="{h:.1f}" fill="{c}">'
                     f'<title>{escape(name)} · {label}: {v:,}</title></rect>')
        if totals[i]:
            text = f"{totals[i]:,}" if totals[i] < 1000 else f"{totals[i] / 1000:.1f}k"
            f.append(f'<text class="t" x="{cx:.1f}" y="{base - 6:.1f}" font-size="11" '
                     f'font-weight="600" text-anchor="middle">{text}</text>')
        f.append(f'<text class="m" x="{cx:.1f}" y="{T + plot_h + 18}" font-size="11" '
                 f'text-anchor="middle">{date.day}</text>')
        if i == 0 or date.day == 1:  # month name under the first column of a month
            # skip the first label if the next month starts right after it
            if not (i == 0 and (date + dt.timedelta(days=2)).month != date.month and date.day != 1):
                f.append(f'<text class="m" x="{cx:.1f}" y="{T + plot_h + 33}" font-size="10.5" '
                         f'text-anchor="middle">{MONTH_NAMES[date.month - 1]} {date.year}</text>')

    # legend
    ly = T + plot_h + 56
    for t, c, lx, r in legend:
        f.append(f'<rect x="{L + lx:.1f}" y="{ly + r * 22 - 10}" width="12" height="12" rx="3" fill="{c}"/>')
        f.append(f'<text class="t" x="{L + lx + 18:.1f}" y="{ly + r * 22}" font-size="12">{escape(t)}</text>')

    if not any(totals):
        f.append(f'<text class="m" x="{W / 2}" y="{T + plot_h / 2}" font-size="14" text-anchor="middle">'
                 'Collecting data: daily numbers appear as new downloads are counted.</text>')

    f.append('</svg>')
    SVG_FILE.parent.mkdir(parents=True, exist_ok=True)
    SVG_FILE.write_text("\n".join(f), encoding="utf-8")


def render_total(data, today):
    series = daily_totals(data["snapshots"])  # whole history, no time limit
    if len(series) > 400:  # years of data: draw every n-th day (always keep the last one)
        n = math.ceil(len(series) / 400)
        series = [p for i, p in enumerate(series) if i % n == 0 or i == len(series) - 1]
    d0 = dt.date.fromisoformat(series[0][0])
    xs = [(dt.date.fromisoformat(d) - d0).days for d, _ in series]
    vals = [v for _, v in series]
    y0, y1, step = value_axis(min(vals), max(vals))

    W, H, L, R, T, B = 860, 360, 64, 36, 86, 50
    pw, ph = W - L - R, H - T - B
    span = xs[-1] or 1
    px = lambda x: L + (pw / 2 if xs[-1] == 0 else pw * x / span)
    py = lambda v: T + ph - ph * (v - y0) / (y1 - y0)
    pts = [(px(x), py(v)) for x, v in zip(xs, vals)]

    f = [f'<svg xmlns="http://www.w3.org/2000/svg" width="{W}" height="{H}" viewBox="0 0 {W} {H}" '
         'font-family="-apple-system,Segoe UI,Helvetica,Arial,sans-serif" role="img" '
         'aria-label="Total downloads over time">',
         '<style>.bg{fill:#fff}.t{fill:#1f2328}.m{fill:#656d76}.g{stroke:#d0d7de;stroke-width:1}'
         '.ln{stroke:#3b5a99;fill:none}.ar{fill:#3b5a99;fill-opacity:.14}.dt{fill:#3b5a99}'
         '@media (prefers-color-scheme:dark){.bg{fill:#0d1117}.t{fill:#e6edf3}.m{fill:#8b949e}'
         '.g{stroke:#30363d}.ln{stroke:#6d93e0}.ar{fill:#6d93e0;fill-opacity:.16}.dt{fill:#6d93e0}}</style>',
         f'<rect class="bg" width="{W}" height="{H}" rx="10"/>',
         f'<text class="t" x="{L}" y="34" font-size="18" font-weight="600">Total downloads over time</text>',
         f'<text class="m" x="{L}" y="55" font-size="12.5">{vals[-1]:,} downloads in total · '
         f'+{vals[-1] - vals[0]:,} since tracking started ({series[0][0]})</text>']

    for v in range(y0, y1 + 1, step):
        y = py(v)
        f.append(f'<line class="g" x1="{L}" x2="{W - R}" y1="{y:.1f}" y2="{y:.1f}"/>')
        f.append(f'<text class="m" x="{L - 8}" y="{y + 4:.1f}" font-size="11.5" text-anchor="end">{v:,}</text>')

    # x labels: up to 6 evenly spread days
    k = min(6, len(series))
    idx = sorted({round(i * (len(series) - 1) / (k - 1)) for i in range(k)}) if k > 1 else [0]
    multi_year = series[0][0][:4] != series[-1][0][:4]
    for i in idx:
        day = dt.date.fromisoformat(series[i][0])
        label = f"{MONTH_NAMES[day.month - 1]} {day.day}" + (f" {day.year}" if multi_year else "")
        f.append(f'<text class="m" x="{pts[i][0]:.1f}" y="{T + ph + 22}" font-size="12" '
                 f'text-anchor="middle">{label}</text>')

    if len(pts) > 1:
        line = smooth_path(pts)
        f.append(f'<path class="ar" d="{line}L{pts[-1][0]:.1f},{T + ph}L{pts[0][0]:.1f},{T + ph}Z"/>')
        f.append(f'<path class="ln" d="{line}" stroke-width="2.5" stroke-linecap="round" stroke-linejoin="round"/>')
    lx, ly = pts[-1]
    f.append(f'<circle class="dt" cx="{lx:.1f}" cy="{ly:.1f}" r="4.5"/>')
    f.append(f'<text class="t" x="{lx:.1f}" y="{ly - 12:.1f}" font-size="12" font-weight="600" '
             f'text-anchor="end">{vals[-1]:,}</text>')
    f.append('</svg>')
    TOTAL_SVG_FILE.parent.mkdir(parents=True, exist_ok=True)
    TOTAL_SVG_FILE.write_text("\n".join(f), encoding="utf-8")


# ------------------------------------------------------------------- main
def main():
    data = {"snapshots": {}}
    if DATA_FILE.exists():
        data = json.loads(DATA_FILE.read_text(encoding="utf-8"))
    today = dt.datetime.now(dt.timezone.utc).strftime("%Y-%m-%d")
    counts = fetch_counts()
    if not counts:
        raise SystemExit("No releases returned; nothing saved.")
    data["snapshots"][today] = counts
    DATA_FILE.parent.mkdir(parents=True, exist_ok=True)
    DATA_FILE.write_text(json.dumps(data, indent=1, sort_keys=True), encoding="utf-8")
    render(data, today)
    render_total(data, today)
    print(f"Saved snapshot for {today}: {sum(counts.values())} total downloads")


if __name__ == "__main__":
    main()
