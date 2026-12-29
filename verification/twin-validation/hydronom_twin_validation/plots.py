"""Calibration plots as standalone SVG. No plotting library is required."""

from __future__ import annotations

from pathlib import Path
from typing import Optional, Sequence


def write_reliability_svg(
    path: Path,
    title: str,
    horizons: Sequence[float],
    coverages: Sequence[Optional[float]],
    target: float,
) -> None:
    width, height = 720, 420
    left, right, top, bottom = 70, 30, 50, 60
    plot_w = width - left - right
    plot_h = height - top - bottom

    def x_of(i: int) -> float:
        if len(horizons) == 1:
            return left + plot_w / 2
        return left + plot_w * i / (len(horizons) - 1)

    def y_of(v: float) -> float:
        return top + plot_h * (1.0 - max(0.0, min(1.0, v)))

    parts = [
        f'<svg xmlns="http://www.w3.org/2000/svg" width="{width}" height="{height}" viewBox="0 0 {width} {height}">',
        '<rect width="100%" height="100%" fill="#0f1720"/>',
        f'<text x="{width/2}" y="28" text-anchor="middle" fill="#e8eef5" font-size="16" font-family="sans-serif">{title}</text>',
        f'<line x1="{left}" y1="{top}" x2="{left}" y2="{top+plot_h}" stroke="#8aa0b5"/>',
        f'<line x1="{left}" y1="{top+plot_h}" x2="{left+plot_w}" y2="{top+plot_h}" stroke="#8aa0b5"/>',
        f'<line x1="{left}" y1="{y_of(target)}" x2="{left+plot_w}" y2="{y_of(target)}" stroke="#f0c14a" stroke-dasharray="6 4"/>',
        f'<text x="{left+plot_w-4}" y="{y_of(target)-6}" text-anchor="end" fill="#f0c14a" font-size="12" font-family="sans-serif">target {target:.2f}</text>',
        f'<text x="18" y="{top+plot_h/2}" fill="#c5d4e0" font-size="12" font-family="sans-serif" transform="rotate(-90 18 {top+plot_h/2})">coverage</text>',
        f'<text x="{left+plot_w/2}" y="{height-18}" text-anchor="middle" fill="#c5d4e0" font-size="12" font-family="sans-serif">horizon (s)</text>',
    ]
    points = []
    for i, (h, cov) in enumerate(zip(horizons, coverages)):
        x = x_of(i)
        parts.append(f'<text x="{x}" y="{top+plot_h+18}" text-anchor="middle" fill="#c5d4e0" font-size="11" font-family="sans-serif">{h:g}</text>')
        if cov is None:
            parts.append(f'<text x="{x}" y="{top+plot_h/2}" text-anchor="middle" fill="#d27b7b" font-size="10" font-family="sans-serif">n/a</text>')
            continue
        y = y_of(cov)
        points.append(f"{x:.1f},{y:.1f}")
        parts.append(f'<circle cx="{x:.1f}" cy="{y:.1f}" r="4.5" fill="#5ec8c0"/>')
        parts.append(f'<text x="{x:.1f}" y="{y-10:.1f}" text-anchor="middle" fill="#d7efeC" font-size="10" font-family="sans-serif">{cov:.2f}</text>')
    if len(points) >= 2:
        parts.append(f'<polyline fill="none" stroke="#5ec8c0" stroke-width="2" points="{" ".join(points)}"/>')
    parts.append("</svg>")
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_text("\n".join(parts) + "\n", encoding="utf-8")


def write_rmse_svg(
    path: Path,
    title: str,
    horizons: Sequence[float],
    series: dict[str, Sequence[Optional[float]]],
) -> None:
    width, height = 760, 440
    left, right, top, bottom = 70, 160, 50, 60
    plot_w = width - left - right
    plot_h = height - top - bottom
    values = [v for seq in series.values() for v in seq if v is not None]
    ymax = max(values) if values else 1.0
    ymax = ymax * 1.15 if ymax > 0 else 1.0
    colors = ["#5ec8c0", "#f0c14a", "#7aa2ff", "#e08a8a", "#c3a6ff"]

    def x_of(i: int) -> float:
        if len(horizons) == 1:
            return left + plot_w / 2
        return left + plot_w * i / (len(horizons) - 1)

    def y_of(v: float) -> float:
        return top + plot_h * (1.0 - v / ymax)

    parts = [
        f'<svg xmlns="http://www.w3.org/2000/svg" width="{width}" height="{height}" viewBox="0 0 {width} {height}">',
        '<rect width="100%" height="100%" fill="#0f1720"/>',
        f'<text x="{(width-right)/2}" y="28" text-anchor="middle" fill="#e8eef5" font-size="16" font-family="sans-serif">{title}</text>',
        f'<line x1="{left}" y1="{top}" x2="{left}" y2="{top+plot_h}" stroke="#8aa0b5"/>',
        f'<line x1="{left}" y1="{top+plot_h}" x2="{left+plot_w}" y2="{top+plot_h}" stroke="#8aa0b5"/>',
        f'<text x="18" y="{top+plot_h/2}" fill="#c5d4e0" font-size="12" font-family="sans-serif" transform="rotate(-90 18 {top+plot_h/2})">RMSE</text>',
    ]
    for i, h in enumerate(horizons):
        parts.append(f'<text x="{x_of(i)}" y="{top+plot_h+18}" text-anchor="middle" fill="#c5d4e0" font-size="11" font-family="sans-serif">{h:g}</text>')
    for idx, (name, seq) in enumerate(series.items()):
        color = colors[idx % len(colors)]
        pts = []
        for i, val in enumerate(seq):
            if val is None:
                continue
            pts.append(f"{x_of(i):.1f},{y_of(val):.1f}")
            parts.append(f'<circle cx="{x_of(i):.1f}" cy="{y_of(val):.1f}" r="3.5" fill="{color}"/>')
        if len(pts) >= 2:
            parts.append(f'<polyline fill="none" stroke="{color}" stroke-width="2" points="{" ".join(pts)}"/>')
        ly = top + 16 + idx * 18
        parts.append(f'<rect x="{width-right+10}" y="{ly-8}" width="12" height="12" fill="{color}"/>')
        parts.append(f'<text x="{width-right+28}" y="{ly+2}" fill="#e8eef5" font-size="12" font-family="sans-serif">{name}</text>')
    parts.append("</svg>")
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_text("\n".join(parts) + "\n", encoding="utf-8")
