import assert from "node:assert/strict";
import test from "node:test";

import {
  indexBusynessPayload,
  slicePathBetweenStops,
  buildBusynessSegmentRenderables,
  appendStopBusynessBlock,
  buildSegmentInfoContent,
  DEFAULT_BUSYNESS_LABELS,
} from "../../MyTransportAppWASM/wwwroot/js/google-maps-busyness.js";

function installMiniDom() {
  const previousDocument = globalThis.document;

  class FakeElement {
    constructor(tagName) {
      this.tagName = tagName;
      this.className = "";
      this.attributes = new Map();
      this.children = [];
      this.parentNode = null;
      this.textContent = "";
    }

    setAttribute(name, value) {
      this.attributes.set(name, String(value));
    }

    appendChild(child) {
      child.parentNode = this;
      this.children.push(child);
      return child;
    }

    append(...nodes) {
      for (const node of nodes) {
        this.appendChild(node);
      }
    }

    collectText() {
      const parts = [];
      if (this.textContent) parts.push(this.textContent);
      for (const child of this.children) {
        parts.push(child.collectText());
      }
      return parts.join(" ");
    }
  }

  globalThis.document = {
    createElement: (tag) => new FakeElement(tag),
  };

  return () => {
    globalThis.document = previousDocument;
  };
}

test("slicePathBetweenStops extracts curved sub-path monotonically along LineString", () => {
  const shape = [
    { lat: 3.130, lng: 101.680 },
    { lat: 3.132, lng: 101.682 },
    { lat: 3.134, lng: 101.686 },
    { lat: 3.138, lng: 101.690 },
    { lat: 3.142, lng: 101.695 },
  ];

  const sliced = slicePathBetweenStops(
    shape,
    { lat: 3.134, lng: 101.686 },
    { lat: 3.142, lng: 101.695 },
    0,
  );

  assert.equal(sliced.nextIndex, 4);
  assert.equal(sliced.path.length, 3);
  assert.deepEqual(sliced.path[0], { lat: 3.134, lng: 101.686 });
  assert.deepEqual(sliced.path[1], { lat: 3.138, lng: 101.690 });
  assert.deepEqual(sliced.path[2], { lat: 3.142, lng: 101.695 });
});

test("buildBusynessSegmentRenderables merges opposite directions by peak score in Both mode and filters in single-direction mode", () => {
  const routeFeatures = [
    {
      routeId: "KJ",
      shapeId: "shp_KJ_0",
      paths: [[
        { lat: 3.1341, lng: 101.6861 },
        { lat: 3.1380, lng: 101.6910 },
        { lat: 3.1426, lng: 101.6953 },
      ]],
    },
    {
      routeId: "KJ",
      shapeId: "shp_KJ_1",
      paths: [[
        { lat: 3.1426, lng: 101.6953 },
        { lat: 3.1380, lng: 101.6910 },
        { lat: 3.1341, lng: 101.6861 },
      ]],
    },
  ];
  const segments = [
    {
      route_id: "KJ",
      direction_id: 0,
      stop_sequence: 1,
      from_stop_id: "KJ15",
      from_stop_name: "KL SENTRAL",
      from_stop_lat: 3.1341,
      from_stop_lon: 101.6861,
      to_stop_id: "KJ14",
      to_stop_name: "PASAR SENI",
      to_stop_lat: 3.1426,
      to_stop_lon: 101.6953,
      direction_headsign: "To Gombak",
      busy_level: "very_high",
      busy_score: 95,
      route_busy_score: 100,
      avg_daily_onboard_30d: 45000,
      avg_daily_onboard_90d: 44000,
      avg_train_load_30d: 260,
      avg_train_load_90d: 255,
      utilization_pct: 44.5,
      sample_days_30d: 4,
      sample_days_90d: 13,
    },
    {
      route_id: "KJ",
      direction_id: 1,
      stop_sequence: 1,
      from_stop_id: "KJ14",
      from_stop_name: "PASAR SENI",
      from_stop_lat: 3.1426,
      from_stop_lon: 101.6953,
      to_stop_id: "KJ15",
      to_stop_name: "KL SENTRAL",
      to_stop_lat: 3.1341,
      to_stop_lon: 101.6861,
      direction_headsign: "To Putra Heights",
      busy_level: "moderate",
      busy_score: 52,
      route_busy_score: 55,
      avg_daily_onboard_30d: 22000,
      avg_daily_onboard_90d: 21000,
      avg_train_load_30d: 130,
      avg_train_load_90d: 125,
      utilization_pct: 22.4,
      sample_days_30d: 4,
      sample_days_90d: 13,
    },
  ];

  const merged = buildBusynessSegmentRenderables(routeFeatures, segments, null);
  assert.equal(merged.length, 1);
  assert.equal(merged[0].isDirectional, false);
  assert.equal(merged[0].busyLevel, "very_high");
  assert.equal(merged[0].busyScore, 95);
  assert.equal(merged[0].directions.length, 2);
  assert.equal(merged[0].path.length, 3);

  const dir1Only = buildBusynessSegmentRenderables(routeFeatures, segments, 1);
  assert.equal(dir1Only.length, 1);
  assert.equal(dir1Only[0].isDirectional, true);
  assert.equal(dir1Only[0].busyLevel, "moderate");
  assert.equal(dir1Only[0].directions.length, 1);
  assert.equal(dir1Only[0].directions[0].direction_id, 1);
});

test("appendStopBusynessBlock and buildSegmentInfoContent render 30d/90d metrics and historical footnote safely", () => {
  const restore = installMiniDom();
  try {
    const indexed = indexBusynessPayload({
      enabled: true,
      directionId: null,
      dayScope: "mon",
      dataAsOf: "2026-12-01",
      stations: [
        {
          stop_id: "KJ15",
          stop_name: "KL SENTRAL",
          route_id: "KJ",
          busy_level: "very_high",
          busy_score: 100,
          avg_daily_entries_30d: 35000,
          avg_daily_exits_30d: 36000,
          avg_daily_total_30d: 71000,
          avg_daily_transfers_30d: 12000,
          avg_daily_total_90d: 69000,
          avg_daily_transfers_90d: 11500,
          sample_days_30d: 4,
          sample_days_90d: 13,
        },
      ],
      segments: [
        {
          route_id: "KJ",
          direction_id: 0,
          stop_sequence: 1,
          from_stop_id: "KJ15",
          from_stop_name: "KL SENTRAL",
          from_stop_lat: 3.1341,
          from_stop_lon: 101.6861,
          to_stop_id: "KJ14",
          to_stop_name: "PASAR SENI",
          to_stop_lat: 3.1426,
          to_stop_lon: 101.6953,
          direction_headsign: "To Gombak",
          busy_level: "very_high",
          busy_score: 95,
          route_busy_score: 100,
          avg_daily_onboard_30d: 45000,
          avg_daily_onboard_90d: 44000,
          avg_train_load_30d: 260,
          avg_train_load_90d: 255,
          utilization_pct: 44.5,
          sample_days_30d: 4,
          sample_days_90d: 13,
        },
      ],
      labels: DEFAULT_BUSYNESS_LABELS,
    });

    const container = document.createElement("div");
    appendStopBusynessBlock(
      container,
      indexed.stationsByStopId.get("KJ15"),
      indexed.segmentsByStopId.get("KJ15"),
      indexed,
      indexed.labels,
    );
    const stopText = container.collectText();
    assert.match(stopText, /Very high · 100\/100/);
    assert.match(stopText, /35,000/);
    assert.match(stopText, /Daily transfers \(30d\) ~12,000/);
    assert.match(stopText, /Daily total \(90d\) ~69,000/);
    assert.match(stopText, /Daily transfers \(90d\) ~11,500/);
    assert.match(stopText, /44\.5%/);
    assert.match(stopText, /Historical avg · Mon · 2026-12-01/);

    const renderables = buildBusynessSegmentRenderables([], indexed.segments, 0);
    const segDom = buildSegmentInfoContent(renderables[0], indexed, indexed.labels);
    const segText = segDom.collectText();
    assert.match(segText, /KL SENTRAL → PASAR SENI/);
    assert.match(segText, /100\/100/);
    assert.match(segText, /44\.5%/);
    assert.match(segText, /Avg train load \(30d\) ~260/);
    assert.match(segText, /Daily onboard \(30d\) ~45,000/);
    assert.match(segText, /Daily onboard \(90d\) ~44,000/);
    assert.match(segText, /Avg train load \(90d\) ~255/);
    assert.match(segText, /Historical avg · Mon · 2026-12-01/);
  } finally {
    restore();
  }
});
