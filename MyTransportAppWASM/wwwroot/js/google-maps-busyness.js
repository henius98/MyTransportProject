import { distanceMeters, toLatLngLiteral } from "./google-maps-geo.js";

export const BUSYNESS_TIERS = {
  low: {
    level: "low",
    color: "#22c55e",
    strokeColor: "#14532d",
    radius: 6,
    labelKey: "low",
    defaultLabel: "Low",
  },
  moderate: {
    level: "moderate",
    color: "#eab308",
    strokeColor: "#713f12",
    radius: 6.5,
    labelKey: "moderate",
    defaultLabel: "Moderate",
  },
  high: {
    level: "high",
    color: "#f97316",
    strokeColor: "#7c2d12",
    radius: 7.5,
    labelKey: "high",
    defaultLabel: "High",
  },
  very_high: {
    level: "very_high",
    color: "#ef4444",
    strokeColor: "#7f1d1d",
    radius: 8.5,
    labelKey: "veryHigh",
    defaultLabel: "Very high",
  },
};

export const DEFAULT_BUSYNESS_LABELS = {
  sectionTitle: "Busyness",
  low: "Low",
  moderate: "Moderate",
  high: "High",
  veryHigh: "Very high",
  lineScore: "Line score",
  dailyEntries: "Daily entries (30d)",
  dailyExits: "Daily exits (30d)",
  dailyTransfers: "Daily transfers (30d)",
  dailyTransfers90d: "Daily transfers (90d)",
  dailyTotal: "Daily total (90d)",
  adjacentSegments: "Onboard load",
  utilization: "Utilization",
  avgTrainLoad: "Avg train load (30d)",
  avgTrainLoad90d: "Avg train load (90d)",
  dailyOnboard: "Daily onboard (30d)",
  dailyOnboard90d: "Daily onboard (90d)",
  ninetyDaySummary: "90-day average & samples",
  sampleDays: "Sample days",
  historicalFootnote: "Historical avg",
  dayAll: "All days",
  dayWeekday: "Weekday",
  dayWeekend: "Weekend",
  dayMon: "Mon",
  dayTue: "Tue",
  dayWed: "Wed",
  dayThu: "Thu",
  dayFri: "Fri",
  daySat: "Sat",
  daySun: "Sun",
};

const MAX_SHAPE_SNAP_METERS = 600;

export function normalizeBusynessLabels(labels) {
  if (!labels || typeof labels !== "object") {
    return { ...DEFAULT_BUSYNESS_LABELS };
  }
  const merged = { ...DEFAULT_BUSYNESS_LABELS };
  for (const key of Object.keys(DEFAULT_BUSYNESS_LABELS)) {
    const val = labels[key];
    if (typeof val === "string" && val.trim()) {
      merged[key] = val.trim();
    }
  }
  return merged;
}

export function getBusynessTier(level) {
  const key = typeof level === "string" ? level.trim().toLowerCase() : "";
  return BUSYNESS_TIERS[key] || BUSYNESS_TIERS.low;
}

export function getBusynessTierLabel(level, labels = DEFAULT_BUSYNESS_LABELS) {
  const tier = getBusynessTier(level);
  return labels?.[tier.labelKey] || tier.defaultLabel;
}

export function formatDayScopeLabel(dayScope, labels = DEFAULT_BUSYNESS_LABELS) {
  const normalized = typeof dayScope === "string" ? dayScope.trim().toLowerCase() : "all";
  const map = {
    all: labels.dayAll,
    weekday: labels.dayWeekday,
    weekend: labels.dayWeekend,
    mon: labels.dayMon,
    tue: labels.dayTue,
    wed: labels.dayWed,
    thu: labels.dayThu,
    fri: labels.dayFri,
    sat: labels.daySat,
    sun: labels.daySun,
  };
  return map[normalized] || normalized || labels.dayAll;
}

export function formatCount(value) {
  if (!Number.isFinite(value)) return "0";
  return Math.round(value).toLocaleString("en-US");
}

export function formatPercent(value) {
  if (!Number.isFinite(value)) return "0%";
  return `${value.toFixed(1)}%`;
}

export function indexBusynessPayload(payload) {
  if (!payload || typeof payload !== "object") return null;

  const stations = Array.isArray(payload.stations) ? payload.stations : [];
  const segments = Array.isArray(payload.segments) ? payload.segments : [];
  if (stations.length === 0 && segments.length === 0) return null;

  const stationsByStopId = new Map();
  for (const station of stations) {
    const stopId = typeof station?.stop_id === "string" ? station.stop_id.trim() : "";
    if (!stopId) continue;
    stationsByStopId.set(stopId.toUpperCase(), station);
  }

  const segmentsByStopId = new Map();
  const pushStopSegment = (rawId, seg) => {
    const stopId = typeof rawId === "string" ? rawId.trim().toUpperCase() : "";
    if (!stopId) return;
    let list = segmentsByStopId.get(stopId);
    if (!list) {
      list = [];
      segmentsByStopId.set(stopId, list);
    }
    list.push(seg);
  };

  for (const seg of segments) {
    if (!seg || typeof seg !== "object") continue;
    pushStopSegment(seg.from_stop_id, seg);
    pushStopSegment(seg.to_stop_id, seg);
  }

  for (const list of segmentsByStopId.values()) {
    list.sort((a, b) => {
      const scoreDiff = (b.busy_score || 0) - (a.busy_score || 0);
      if (scoreDiff !== 0) return scoreDiff;
      return (a.direction_id || 0) - (b.direction_id || 0);
    });
  }

  return {
    enabled: Boolean(payload.enabled),
    directionId:
      payload.directionId === 0 || payload.directionId === 1
        ? payload.directionId
        : null,
    dayScope: typeof payload.dayScope === "string" ? payload.dayScope : "all",
    dataAsOf: typeof payload.dataAsOf === "string" ? payload.dataAsOf : null,
    labels: normalizeBusynessLabels(payload.labels),
    stations,
    segments,
    stationsByStopId,
    segmentsByStopId,
  };
}

export function inferShapeDirectionId(shapeId) {
  if (typeof shapeId !== "string") return null;
  const trimmed = shapeId.trim();
  if (trimmed.endsWith("_0")) return 0;
  if (trimmed.endsWith("_1")) return 1;
  return null;
}

function findNearestVertexIndex(path, target, startIndex = 0) {
  let bestIdx = -1;
  let bestDist = Infinity;
  for (let i = startIndex; i < path.length; i++) {
    const dist = distanceMeters(path[i], target);
    if (dist < bestDist) {
      bestDist = dist;
      bestIdx = i;
    }
  }
  return { index: bestIdx, distance: bestDist };
}

function appendUniquePoint(points, pt) {
  if (!pt) return;
  const prev = points[points.length - 1];
  if (
    prev &&
    Math.abs(prev.lat - pt.lat) < 1e-6 &&
    Math.abs(prev.lng - pt.lng) < 1e-6
  ) {
    return;
  }
  points.push(pt);
}

export function slicePathBetweenStops(path, fromPos, toPos, minStartIndex = 0) {
  if (!Array.isArray(path) || path.length < 2 || !fromPos || !toPos) {
    return { path: fromPos && toPos ? [fromPos, toPos] : [], nextIndex: minStartIndex };
  }

  let fromMatch = findNearestVertexIndex(path, fromPos, minStartIndex);
  if (fromMatch.index < 0 || fromMatch.distance > MAX_SHAPE_SNAP_METERS) {
    fromMatch = findNearestVertexIndex(path, fromPos, 0);
  }
  if (fromMatch.index < 0 || fromMatch.distance > MAX_SHAPE_SNAP_METERS) {
    return { path: [fromPos, toPos], nextIndex: minStartIndex };
  }

  const toMatch = findNearestVertexIndex(path, toPos, fromMatch.index);
  if (toMatch.index < 0 || toMatch.distance > MAX_SHAPE_SNAP_METERS || toMatch.index < fromMatch.index) {
    return { path: [fromPos, toPos], nextIndex: fromMatch.index };
  }

  const sliced = [];
  appendUniquePoint(sliced, fromPos);
  for (let i = fromMatch.index; i <= toMatch.index; i++) {
    appendUniquePoint(sliced, path[i]);
  }
  appendUniquePoint(sliced, toPos);

  if (sliced.length < 2) {
    return { path: [fromPos, toPos], nextIndex: toMatch.index };
  }

  return { path: sliced, nextIndex: toMatch.index };
}

function buildRouteShapeIndex(routeFeatureInfos) {
  const byRouteDir = new Map();
  const byRouteAny = new Map();

  for (const info of routeFeatureInfos || []) {
    const routeId = typeof info?.routeId === "string" ? info.routeId.trim().toUpperCase() : "";
    if (!routeId || !Array.isArray(info.paths) || info.paths.length === 0) continue;

    // Pick longest path as representative LineString for this shape feature.
    let longestPath = info.paths[0];
    for (let i = 1; i < info.paths.length; i++) {
      if (info.paths[i].length > longestPath.length) {
        longestPath = info.paths[i];
      }
    }
    if (!longestPath || longestPath.length < 2) continue;

    if (!byRouteAny.has(routeId)) {
      byRouteAny.set(routeId, longestPath);
    }

    const dir = inferShapeDirectionId(info.shapeId);
    if (dir !== null) {
      const key = `${routeId}|${dir}`;
      if (!byRouteDir.has(key)) {
        byRouteDir.set(key, longestPath);
      }
    }
  }

  return { byRouteDir, byRouteAny };
}

function resolveSegmentEndpoint(lat, lon) {
  if (!Number.isFinite(lat) || !Number.isFinite(lon)) return null;
  return toLatLngLiteral({ lat, lng: lon });
}

function compareSegmentsBySeverity(a, b) {
  const scoreDiff = (b.busy_score || 0) - (a.busy_score || 0);
  if (scoreDiff !== 0) return scoreDiff;
  const utilDiff = (b.utilization_pct || 0) - (a.utilization_pct || 0);
  if (utilDiff !== 0) return utilDiff;
  const onboardDiff = (b.avg_daily_onboard_90d || 0) - (a.avg_daily_onboard_90d || 0);
  if (onboardDiff !== 0) return onboardDiff;
  return (a.direction_id || 0) - (b.direction_id || 0);
}

export function buildBusynessSegmentRenderables(
  routeFeatureInfos,
  segments,
  selectedDirectionId = null,
) {
  if (!Array.isArray(segments) || segments.length === 0) return [];

  const isSingleDirection = selectedDirectionId === 0 || selectedDirectionId === 1;
  const filtered = isSingleDirection
    ? segments.filter((seg) => seg && seg.direction_id === selectedDirectionId)
    : segments.filter(Boolean);

  if (filtered.length === 0) return [];

  const sorted = [...filtered].sort((a, b) => {
    const routeCmp = String(a.route_id || "").localeCompare(String(b.route_id || ""));
    if (routeCmp !== 0) return routeCmp;
    const dirCmp = (a.direction_id || 0) - (b.direction_id || 0);
    if (dirCmp !== 0) return dirCmp;
    return (a.stop_sequence || 0) - (b.stop_sequence || 0);
  });

  const { byRouteDir, byRouteAny } = buildRouteShapeIndex(routeFeatureInfos);
  const cursorByRouteDir = new Map();
  const slicedEntries = [];

  for (const seg of sorted) {
    const fromPos = resolveSegmentEndpoint(seg.from_stop_lat, seg.from_stop_lon);
    const toPos = resolveSegmentEndpoint(seg.to_stop_lat, seg.to_stop_lon);
    if (!fromPos || !toPos) continue;

    const routeKey = String(seg.route_id || "").trim().toUpperCase();
    const dirKey = `${routeKey}|${seg.direction_id}`;
    const shapePath = byRouteDir.get(dirKey) || byRouteAny.get(routeKey) || null;
    const minStart = cursorByRouteDir.get(dirKey) || 0;

    const { path, nextIndex } = shapePath
      ? slicePathBetweenStops(shapePath, fromPos, toPos, minStart)
      : { path: [fromPos, toPos], nextIndex: 0 };

    if (shapePath && nextIndex >= minStart) {
      cursorByRouteDir.set(dirKey, nextIndex);
    }

    if (path.length < 2) continue;

    slicedEntries.push({
      seg,
      routeKey,
      path,
    });
  }

  if (isSingleDirection) {
    return slicedEntries.map(({ seg, routeKey, path }) => ({
      key: `${routeKey}|${seg.direction_id}|${seg.from_stop_id}|${seg.to_stop_id}`,
      routeId: seg.route_id,
      fromStopId: seg.from_stop_id,
      toStopId: seg.to_stop_id,
      fromStopName: seg.from_stop_name || seg.from_stop_id,
      toStopName: seg.to_stop_name || seg.to_stop_id,
      busyLevel: seg.busy_level,
      busyScore: seg.busy_score,
      path,
      isDirectional: true,
      directions: [seg],
    }));
  }

  // In Both (peak) mode, merge opposite directions sharing the same stop pair.
  const grouped = new Map();
  for (const entry of slicedEntries) {
    const { seg, routeKey, path } = entry;
    const a = String(seg.from_stop_id || "").trim().toUpperCase();
    const b = String(seg.to_stop_id || "").trim().toUpperCase();
    const pairKey = a < b ? `${routeKey}|${a}|${b}` : `${routeKey}|${b}|${a}`;

    let group = grouped.get(pairKey);
    if (!group) {
      group = {
        key: pairKey,
        routeId: seg.route_id,
        primarySeg: seg,
        path,
        directions: [seg],
      };
      grouped.set(pairKey, group);
    } else {
      group.directions.push(seg);
      if (compareSegmentsBySeverity(seg, group.primarySeg) < 0) {
        group.primarySeg = seg;
        group.path = path;
      }
    }
  }

  return [...grouped.values()].map((group) => {
    const sortedDirs = [...group.directions].sort(
      (a, b) => (a.direction_id || 0) - (b.direction_id || 0),
    );
    return {
      key: group.key,
      routeId: group.routeId,
      fromStopId: group.primarySeg.from_stop_id,
      toStopId: group.primarySeg.to_stop_id,
      fromStopName: group.primarySeg.from_stop_name || group.primarySeg.from_stop_id,
      toStopName: group.primarySeg.to_stop_name || group.primarySeg.to_stop_id,
      busyLevel: group.primarySeg.busy_level,
      busyScore: group.primarySeg.busy_score,
      path: group.path,
      isDirectional: false,
      directions: sortedDirs,
    };
  });
}

function createInfoRow(label, value) {
  const row = document.createElement("div");
  row.className = "bus-info-item";
  const heading = document.createElement("b");
  heading.textContent = label;
  const text = document.createElement("span");
  text.textContent = value;
  row.append(heading, text);
  return row;
}

function createTierBadge(level, score, labels) {
  const tier = getBusynessTier(level);
  const badge = document.createElement("span");
  badge.className = `bus-info-busyness-badge bus-info-busyness-badge--${tier.level}`;
  const label = getBusynessTierLabel(tier.level, labels);
  badge.textContent = Number.isFinite(score) ? `${label} · ${score}/100` : label;
  return badge;
}

function createHistoricalFootnote(dayScope, dataAsOf, labels) {
  const footnote = document.createElement("div");
  footnote.className = "bus-info-busyness-footnote";
  const parts = [
    labels.historicalFootnote,
    formatDayScopeLabel(dayScope, labels),
  ];
  if (dataAsOf) {
    parts.push(dataAsOf);
  }
  footnote.textContent = parts.join(" · ");
  return footnote;
}

export function appendStopBusynessBlock(
  container,
  station,
  adjacentSegments,
  meta,
  rawLabels = DEFAULT_BUSYNESS_LABELS,
) {
  if (!container || !station) return;
  const labels = normalizeBusynessLabels(rawLabels);

  const block = document.createElement("div");
  block.className = "bus-info-busyness";

  const headerRow = document.createElement("div");
  headerRow.className = "bus-info-busyness-header";

  const title = document.createElement("b");
  title.className = "bus-info-schedule-label";
  title.textContent = labels.sectionTitle;

  headerRow.append(title, createTierBadge(station.busy_level, station.busy_score, labels));
  block.appendChild(headerRow);

  block.appendChild(createInfoRow(labels.dailyEntries, `~${formatCount(station.avg_daily_entries_30d)}`));
  block.appendChild(createInfoRow(labels.dailyExits, `~${formatCount(station.avg_daily_exits_30d)}`));
  if (Number.isFinite(station.avg_daily_transfers_30d) && station.avg_daily_transfers_30d > 0) {
    block.appendChild(
      createInfoRow(labels.dailyTransfers, `~${formatCount(station.avg_daily_transfers_30d)}`),
    );
  }

  if (Array.isArray(adjacentSegments) && adjacentSegments.length > 0) {
    // Show up to 2 most informative directional segments (prefer outgoing from this stop).
    const stopKey = String(station.stop_id || "").trim().toUpperCase();
    const outgoing = adjacentSegments.filter(
      (seg) => String(seg?.from_stop_id || "").trim().toUpperCase() === stopKey,
    );
    const displaySegments = (outgoing.length > 0 ? outgoing : adjacentSegments).slice(0, 2);

    const segSection = document.createElement("div");
    segSection.className = "bus-info-busyness-segments";
    const segLabel = document.createElement("b");
    segLabel.className = "bus-info-next-label";
    segLabel.textContent = labels.adjacentSegments;
    segSection.appendChild(segLabel);

    for (const seg of displaySegments) {
      const segRow = document.createElement("div");
      segRow.className = "bus-info-busyness-seg-row";
      const segName = document.createElement("span");
      segName.className = "bus-info-busyness-seg-name";
      segName.textContent =
        seg.direction_headsign ||
        `${seg.from_stop_name || seg.from_stop_id} → ${seg.to_stop_name || seg.to_stop_id}`;
      const segMeta = document.createElement("span");
      segMeta.className = `bus-info-busyness-badge bus-info-busyness-badge--${getBusynessTier(seg.busy_level).level}`;
      segMeta.textContent = formatPercent(seg.utilization_pct);
      segRow.append(segName, segMeta);
      segSection.appendChild(segRow);
    }

    block.appendChild(segSection);
  }

  const details = document.createElement("details");
  details.className = "bus-info-schedule-details";
  const summary = document.createElement("summary");
  summary.className = "bus-info-schedule-summary";
  summary.textContent = labels.ninetyDaySummary;
  details.appendChild(summary);

  const detailsBody = document.createElement("div");
  detailsBody.className = "bus-info-busyness-details-body";
  detailsBody.appendChild(
    createInfoRow(labels.dailyTotal, `~${formatCount(station.avg_daily_total_90d)}`),
  );
  if (Number.isFinite(station.avg_daily_transfers_90d) && station.avg_daily_transfers_90d > 0) {
    detailsBody.appendChild(
      createInfoRow(labels.dailyTransfers90d, `~${formatCount(station.avg_daily_transfers_90d)}`),
    );
  }
  detailsBody.appendChild(
    createInfoRow(
      labels.sampleDays,
      `${station.sample_days_30d || 0}d / ${station.sample_days_90d || 0}d`,
    ),
  );
  details.appendChild(detailsBody);
  block.appendChild(details);

  block.appendChild(createHistoricalFootnote(meta?.dayScope, meta?.dataAsOf, labels));
  container.appendChild(block);
}

export function buildSegmentInfoContent(
  renderable,
  meta,
  rawLabels = DEFAULT_BUSYNESS_LABELS,
) {
  const labels = normalizeBusynessLabels(rawLabels);
  const content = document.createElement("div");
  content.className = "bus-info-window";

  const header = document.createElement("div");
  header.className = "bus-info-header";
  const arrow = renderable?.isDirectional ? "→" : "↔";
  header.textContent = `${renderable?.fromStopName || renderable?.fromStopId || ""} ${arrow} ${renderable?.toStopName || renderable?.toStopId || ""}`.trim();
  content.appendChild(header);

  const directions = Array.isArray(renderable?.directions) ? renderable.directions : [];
  for (const seg of directions) {
    const dirBlock = document.createElement("div");
    dirBlock.className = "bus-info-busyness-dir";

    const dirHeader = document.createElement("div");
    dirHeader.className = "bus-info-busyness-header";
    const dirTitle = document.createElement("span");
    dirTitle.className = "bus-info-direction-note";
    dirTitle.textContent =
      seg.direction_headsign ||
      `${seg.from_stop_name || seg.from_stop_id} → ${seg.to_stop_name || seg.to_stop_id}`;
    dirHeader.append(dirTitle, createTierBadge(seg.busy_level, seg.busy_score, labels));
    dirBlock.appendChild(dirHeader);

    dirBlock.appendChild(createInfoRow(labels.lineScore, `${seg.route_busy_score ?? 0}/100`));
    dirBlock.appendChild(createInfoRow(labels.utilization, formatPercent(seg.utilization_pct)));
    dirBlock.appendChild(createInfoRow(labels.avgTrainLoad, `~${formatCount(seg.avg_train_load_30d)}`));
    dirBlock.appendChild(createInfoRow(labels.dailyOnboard, `~${formatCount(seg.avg_daily_onboard_30d)}`));

    const details = document.createElement("details");
    details.className = "bus-info-schedule-details";
    const summary = document.createElement("summary");
    summary.className = "bus-info-schedule-summary";
    summary.textContent = labels.ninetyDaySummary;
    details.appendChild(summary);

    const detailsBody = document.createElement("div");
    detailsBody.className = "bus-info-busyness-details-body";
    detailsBody.appendChild(
      createInfoRow(labels.dailyOnboard90d, `~${formatCount(seg.avg_daily_onboard_90d)}`),
    );
    detailsBody.appendChild(
      createInfoRow(labels.avgTrainLoad90d, `~${formatCount(seg.avg_train_load_90d)}`),
    );
    detailsBody.appendChild(
      createInfoRow(
        labels.sampleDays,
        `${seg.sample_days_30d || 0}d / ${seg.sample_days_90d || 0}d`,
      ),
    );
    details.appendChild(detailsBody);
    dirBlock.appendChild(details);

    content.appendChild(dirBlock);
  }

  content.appendChild(createHistoricalFootnote(meta?.dayScope, meta?.dataAsOf, labels));
  return content;
}
