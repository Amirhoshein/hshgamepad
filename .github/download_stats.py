#!/usr/bin/env python3
"""Track GitHub release downloads and draw a monthly stacked bar chart (SVG).

GitHub only keeps a running total per release file, so this script saves a
snapshot every day (stats/downloads.json) and turns the daily differences
into monthly numbers. Only the Python standard library is used.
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
SVG_FILE = ROOT / "stats" / "monthly-downloads.svg"

MAX_MONTHS = 12
MIN_MONTHS = 6
MONTH_NAMES = ["Jan", "Feb", "Mar", "Apr", "May", "Jun",
               "Jul", "Aug", "Sep", "Oct", "Nov", "Dec"]
PALETTE = ["#3b5a99", "#2ea44f", "#e36209", "#8250df", "#0969da",
           "#bf3989", "#1b7c83", "#9a6700", "#cf222e", "#6e7781"]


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
def monthly_deltas(snapshots):
    """{'2026-12': {tag: downloads_in_that_month}} from cumulative snapshots."""
    out, last = {}, {}
    for i, day in enumerate(sorted(snapshots)):
        for tag, total in snapshots[day].items():
            if i > 0:
                gained = max(0, total - last.get(tag, 0))
                if gained:
                    month = out.setdefault(day[:7], {})
                    month[tag] = month.get(tag, 0) + gained
            last[tag] = total  # first snapshot is only a baseline
    return out


def add_months(ym, k):
    y, m = int(ym[:4]), int(ym[5:7])
    n = y * 12 + (m - 1) + k
    return f"{n // 12:04d}-{n % 12 + 1:02d}"


def month_span(a, b):
    return (int(b[:4]) - int(a[:4])) * 12 + int(b[5:7]) - int(a[5:7])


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


# ---------------------------------------------------------------- drawing
def render(data, today):
    snaps = data["snapshots"]
    days = sorted(snaps)
    deltas = monthly_deltas(snaps)
    start_month = days[0][:7]
    n = min(MAX_MONTHS, max(MIN_MONTHS, month_span(start_month, today[:7]) + 1))
    months = [add_months(today[:7], k - n + 1) for k in range(n)]

    tags = sorted({t for m in months for t in deltas.get(m, {})}, key=version_key)
    color = {t: PALETTE[i % len(PALETTE)] for i, t in enumerate(tags)}
    totals = [sum(deltas.get(m, {}).values()) for m in months]
    top = nice_top(max(totals + [0]))
    all_time = sum(snaps[days[-1]].values())

    # legend layout (wraps into rows)
    W, L, R, T = 860, 64, 24, 86
    plot_w, plot_h = W - L - R, 250
    legend, x, row = [], 0, 0
    for t in tags:
        w = 30 + 7.2 * len(t)
        if x + w > plot_w and x > 0:
            x, row = 0, row + 1
        legend.append((t, x, row))
        x += w + 12
    legend_rows = row + 1 if tags else 0
    H = T + plot_h + 52 + legend_rows * 22 + 16

    f = []
    f.append(f'<svg xmlns="http://www.w3.org/2000/svg" width="{W}" height="{H}" viewBox="0 0 {W} {H}" '
             'font-family="-apple-system,Segoe UI,Helvetica,Arial,sans-serif" role="img" '
             'aria-label="Monthly downloads of all releases">')
    f.append('<style>.bg{fill:#fff}.t{fill:#1f2328}.m{fill:#656d76}.g{stroke:#d0d7de;stroke-width:1}'
             '@media (prefers-color-scheme:dark){.bg{fill:#0d1117}.t{fill:#e6edf3}.m{fill:#8b949e}.g{stroke:#30363d}}</style>')
    f.append(f'<rect class="bg" width="{W}" height="{H}" rx="10"/>')
    f.append(f'<text class="t" x="{L}" y="34" font-size="18" font-weight="600">Downloads per month (all releases)</text>')
    f.append(f'<text class="m" x="{L}" y="55" font-size="12.5">{all_time:,} downloads in total · '
             f'tracking since {days[0]} · updated {today}</text>')

    # grid + y axis
    for i in range(6):
        val = top * i // 5
        y = T + plot_h - plot_h * i / 5
        f.append(f'<line class="g" x1="{L}" x2="{W - R}" y1="{y:.1f}" y2="{y:.1f}"/>')
        f.append(f'<text class="m" x="{L - 8}" y="{y + 4:.1f}" font-size="11.5" text-anchor="end">{val:,}</text>')

    # bars
    slot = plot_w / n
    bw = slot * 0.62
    for i, m in enumerate(months):
        bx = L + slot * i + (slot - bw) / 2
        base = T + plot_h
        for t in tags:
            v = deltas.get(m, {}).get(t, 0)
            if not v:
                continue
            h = plot_h * v / top
            base -= h
            f.append(f'<rect x="{bx:.1f}" y="{base:.1f}" width="{bw:.1f}" height="{h:.1f}" fill="{color[t]}">'
                     f'<title>{escape(t)} · {MONTH_NAMES[int(m[5:]) - 1]} {m[:4]}: {v:,}</title></rect>')
        if totals[i]:
            f.append(f'<text class="t" x="{bx + bw / 2:.1f}" y="{base - 6:.1f}" font-size="11.5" '
                     f'font-weight="600" text-anchor="middle">{totals[i]:,}</text>')
        cx = bx + bw / 2
        f.append(f'<text class="m" x="{cx:.1f}" y="{T + plot_h + 20}" font-size="12" text-anchor="middle">'
                 f'{MONTH_NAMES[int(m[5:]) - 1]}</text>')
        if m[5:] == "01" or i == 0:
            f.append(f'<text class="m" x="{cx:.1f}" y="{T + plot_h + 35}" font-size="10.5" '
                     f'text-anchor="middle">{m[:4]}</text>')

    # legend
    ly = T + plot_h + 56
    for t, lx, r in legend:
        f.append(f'<rect x="{L + lx:.1f}" y="{ly + r * 22 - 10}" width="12" height="12" rx="3" fill="{color[t]}"/>')
        f.append(f'<text class="t" x="{L + lx + 18:.1f}" y="{ly + r * 22}" font-size="12">{escape(t)}</text>')

    if not any(totals):
        f.append(f'<text class="m" x="{W / 2}" y="{T + plot_h / 2}" font-size="14" text-anchor="middle">'
                 'Collecting data: monthly numbers appear as new downloads are counted.</text>')

    f.append('</svg>')
    SVG_FILE.parent.mkdir(parents=True, exist_ok=True)
    SVG_FILE.write_text("\n".join(f), encoding="utf-8")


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
    print(f"Saved snapshot for {today}: {sum(counts.values())} total downloads")


if __name__ == "__main__":
    main()
