// Loads the synthetic sample graph (sample-graph.json, built by scripts/build_try_demo.py)
// into an in-memory Relate database, and the preset queries the page offers.
// No DOM here, so the same module runs in a test under Node.

const BATCH = 200;
const TMP_LABEL = "_TryLoad";
const TMP_KEY = "_tid";

function run(db, cypher, params) {
  const r = JSON.parse(db.execute(cypher, params === undefined ? null : JSON.stringify(params)));
  if (r.error) throw new Error(`${r.error}\n${cypher}`);
  return r;
}

function chunks(list, n) {
  const out = [];
  for (let i = 0; i < list.length; i += n) out.push(list.slice(i, i + n));
  return out;
}

function groupBy(list, key) {
  const m = new Map();
  for (const x of list) {
    const k = key(x);
    if (!m.has(k)) m.set(k, []);
    m.get(k).push(x);
  }
  return m;
}

// Labels and types come from our own export, but quote them anyway.
const quote = (name) => "`" + String(name).replaceAll("`", "``") + "`";

/**
 * Create the schema of health_graph/schema.cypher (constraints, range and full-text indexes),
 * then every node and relationship. Returns {nodes, relationships, schema: {created, skipped}}.
 */
export function loadGraph(db, data) {
  const schema = { created: 0, skipped: [] };
  for (const stmt of data.schema || []) {
    const r = JSON.parse(db.execute(stmt, null));
    if (r.error) schema.skipped.push({ statement: stmt, error: r.error });
    else schema.created++;
  }

  // A temporary label and index wire the relationships to their nodes; both go at the end.
  run(db, `CREATE INDEX try_load_id IF NOT EXISTS FOR (n:${TMP_LABEL}) ON (n.${TMP_KEY})`);
  const byLabels = groupBy(data.nodes, ([, labels]) => labels.join("\u0000"));
  for (const [key, nodes] of byLabels) {
    const labels = key.split("\u0000").filter(Boolean).map(quote).join(":");
    const cypher = `UNWIND $rows AS r CREATE (n:${labels ? labels + ":" : ""}${TMP_LABEL}) SET n = r.p, n.${TMP_KEY} = r.i`;
    for (const part of chunks(nodes, BATCH)) {
      run(db, cypher, { rows: part.map(([i, , p]) => ({ i, p })) });
    }
  }
  const byType = groupBy(data.relationships, ([, , type]) => type);
  for (const [type, rels] of byType) {
    const cypher = `UNWIND $rows AS r MATCH (a:${TMP_LABEL} {${TMP_KEY}: r.s}) MATCH (b:${TMP_LABEL} {${TMP_KEY}: r.t}) ` +
      `CREATE (a)-[x:${quote(type)}]->(b) SET x = r.p`;
    for (const part of chunks(rels, BATCH)) {
      run(db, cypher, { rows: part.map(([s, t, , p]) => ({ s, t, p })) });
    }
  }

  // JSON has one number type: 43.0 arrives as 43. Set those values back to floats.
  const floats = data.floats || { nodes: [], rels: [] };
  for (const [i, key] of floats.nodes) {
    run(db, `MATCH (n:${TMP_LABEL} {${TMP_KEY}: $i}) SET n.${quote(key)} = toFloat(n.${quote(key)})`, { i });
  }
  for (const [s, t, type, key] of floats.rels) {
    run(db, `MATCH (:${TMP_LABEL} {${TMP_KEY}: $s})-[x:${quote(type)}]->(:${TMP_LABEL} {${TMP_KEY}: $t}) ` +
      `SET x.${quote(key)} = toFloat(x.${quote(key)})`, { s, t });
  }

  run(db, `MATCH (n:${TMP_LABEL}) REMOVE n:${TMP_LABEL}, n.${TMP_KEY}`);
  run(db, "DROP INDEX try_load_id IF EXISTS");

  const nodes = run(db, "MATCH (n) RETURN count(n) AS n").rows[0].n;
  const relationships = run(db, "MATCH ()-[r]->() RETURN count(r) AS n").rows[0].n;
  return { nodes, relationships, schema };
}

/** The Relate version the engine reports (dbms.components). */
export function relateVersion(db) {
  const r = JSON.parse(db.execute("CALL dbms.components() YIELD name, versions RETURN name, versions", null));
  const row = (r.rows || []).find((x) => x.name === "Relate");
  return row ? row.versions[0] : null;
}

const REPO = "https://github.com/ma3u/relate-hackathon-team/blob/main/";

// What Relate does in Klarbefund. Each query is the one the named file runs, with its
// parameter written in, so it can be edited and run again.
// The same embedding as health_graph/labnames.py (embed): lowercase, fold umlauts, strip accents,
// padded word trigrams hashed with FNV-1a 32 into 256 dimensions, L2-normalised, 6 decimals.
const DIMS = 256;
const FOLD = { "ä": "ae", "ö": "oe", "ü": "ue", "ß": "ss", "µ": "u", "μ": "u", "γ": "g" };
export function normalize(text) {
  let s = [...String(text || "").toLowerCase()].map((ch) => FOLD[ch] ?? ch).join("");
  s = s.normalize("NFKD").replace(/[\u0300-\u036f]/g, "");
  return s.replace(/[^a-z0-9]+/g, " ").trim().split(/\s+/).filter(Boolean).join(" ");
}
function fnv1a32(str) {
  let h = 0x811c9dc5;
  for (const b of new TextEncoder().encode(str)) h = Math.imul(h ^ b, 0x01000193) >>> 0;
  return h >>> 0;
}
export function embed(text) {
  const v = new Array(DIMS).fill(0);
  for (const word of normalize(text).split(" ").filter(Boolean)) {
    const padded = ` ${word} `;
    for (let i = 0; i + 3 <= padded.length; i++) v[fnv1a32(padded.slice(i, i + 3)) % DIMS] += 1;
  }
  const norm = Math.sqrt(v.reduce((a, x) => a + x * x, 0));
  return norm ? v.map((x) => Math.round((x / norm) * 1e6) / 1e6) : v;
}

export const PRESETS = [
  {
    id: "risks",
    title: "Health risks and my markers",
    explain: "Each health risk the knowledge layer tracks, how many lab markers point to it (MARKER_OF), and how many of the sample's values are one of them.",
    file: "health_graph/letter.py",
    url: REPO + "health_graph/letter.py",
    cypher: `MATCH (h:HealthRisk)
OPTIONAL MATCH (m:LoincCode)-[:MARKER_OF]->(h)
OPTIONAL MATCH (:Patient)-[:HAS_OBSERVATION]->(o:Observation)-[:CODED_BY]->(m)
WHERE o.duplicateOf IS NULL
RETURN h.name AS risk, count(DISTINCT m) AS markers,
       count(DISTINCT o) AS myValues,
       collect(DISTINCT o.display) AS measured
ORDER BY myValues DESC, risk`,
  },
  {
    id: "provenance",
    title: "Every number traceable",
    explain: "The newest LDL cholesterol value walked back to its report, the lab, the source document, the line printed on the paper, and who read it and how.",
    file: "health_graph/queries.py",
    url: REPO + "health_graph/queries.py",
    cypher: `MATCH (:Patient)-[:HAS_OBSERVATION]->(o:Observation)-[:CODED_BY]->(:LoincCode {code: '2089-1'})
WITH o ORDER BY o.effectiveDate DESC LIMIT 1
MATCH (dr:DiagnosticReport)-[:HAS_RESULT]->(o)
OPTIONAL MATCH (dr)-[:DERIVED_FROM]->(doc:DocumentReference)
OPTIONAL MATCH (dr)-[:PERFORMED_BY]->(lab:Organization)
OPTIONAL MATCH (pv:Provenance)-[:TARGET]->(dr)
RETURN left(o.effectiveDate, 10) AS date, o.display AS label,
       o.valueQuantity AS value, o.unit AS unit,
       dr.title + ' (' + dr.status + ')' AS report, lab.name AS lab,
       doc.title AS document, o.sourceLine AS printedLine,
       o.sourceKind AS source, pv.activity AS how, pv.agent AS readBy`,
  },
  {
    id: "score",
    title: "A risk score and the values it used",
    explain: "Each published risk score the app computed for the synthetic patient, its result, and the exact lab values it was calculated from: (:ScoreResult)-[:FROM]->(:Observation). \"Which values was my score calculated from?\" is one walk.",
    file: "health_graph/scores.py",
    url: REPO + "health_graph/scores.py",
    cypher: `MATCH (:Patient)-[:HAS_SCORE]->(s:ScoreResult)-[:OF]->(rs:RiskScore)-[:ESTIMATES]->(h:HealthRisk)
MATCH (s)-[:FROM]->(o:Observation)
WITH rs, s, h, o ORDER BY o.display
RETURN rs.name AS score, round(s.value * 100) / 100 AS result, h.name AS risk,
       collect(o.display + ': ' + toString(o.valueQuantity) + ' ' + coalesce(o.unit, '')
               + ' (' + left(o.effectiveDate, 10) + ')') AS usedValues,
       rs.source AS source
ORDER BY score`,
  },
  {
    id: "labname",
    title: "Printed lab name to LOINC (vector search)",
    explain: "Labs print the same test under many names. Type one below the editor (\"Chol. ges.\", \"GPT (ALAT)\", \"Kreatinin i.S.\"): this page turns it into a 256-dimension vector of character trigrams, and Relate's vector index finds the nearest known names and their LOINC codes. Above 0.6 counts as a match.",
    file: "health_graph/labnames.py",
    url: REPO + "health_graph/labnames.py",
    cypher: `CALL db.index.vector.queryNodes('lab_name_embedding', 20, $embedding) YIELD node, score
MATCH (node)-[:NAMES]->(lc:LoincCode)
WITH lc, node, 2 * score - 1 AS similarity
ORDER BY similarity DESC, node.text
WITH lc, collect(node.text)[0] AS nearestName, max(similarity) AS similarity
ORDER BY similarity DESC, lc.code
LIMIT 3
OPTIONAL MATCH (lc)-[:MARKER_OF]->(h:HealthRisk)
RETURN lc.code AS loinc, lc.display AS display, nearestName,
       round(similarity * 1000) / 1000 AS score, collect(h.name) AS markerOf
ORDER BY score DESC`,
  },
  {
    id: "trend",
    title: "LDL trend against the guideline",
    explain: "Every LDL cholesterol value (LOINC 2089-1) over time, the range the lab printed, and the guideline target and optimal value from the ReferenceRange node with its source.",
    file: "health_graph/queries.py",
    url: REPO + "health_graph/queries.py",
    cypher: `MATCH (:Patient)-[:HAS_OBSERVATION]->(o:Observation)-[:CODED_BY]->(lc:LoincCode {code: '2089-1'})
WHERE o.duplicateOf IS NULL
OPTIONAL MATCH (rr:ReferenceRange)-[:APPLIES_TO]->(lc)
WHERE rr.ucum = o.unit
RETURN left(o.effectiveDate, 10) AS date, o.valueQuantity AS value, o.unit AS unit,
       o.referenceText AS printedRange,
       rr.guidelineHigh AS guidelineHigh, rr.optimalHigh AS optimalHigh,
       CASE WHEN rr.guidelineHigh IS NULL THEN 'no guideline range'
            WHEN o.valueQuantity > rr.guidelineHigh THEN 'above'
            ELSE 'within' END AS vsGuideline,
       rr.sourceLabel AS guideline
ORDER BY date`,
  },
  {
    id: "risk-links",
    title: "How risks raise each other",
    explain: "The RAISES_RISK_OF links between health risks, with the effect size and confidence interval from meta-analyses, and the studies behind each link.",
    file: "health_graph/queries.py",
    url: REPO + "health_graph/queries.py",
    cypher: `MATCH (a:HealthRisk)-[k:RAISES_RISK_OF]->(b:HealthRisk)
OPTIONAL MATCH (st:Study)-[:ABOUT]->(a)
WHERE st.id IN k.studies
RETURN a.name AS risk, b.name AS raisesRiskOf, k.measure AS measure,
       k.estimate AS estimate, k.ciLow AS ciLow, k.ciHigh AS ciHigh,
       k.summary AS summary, collect(st.citation) AS studies
ORDER BY risk, raisesRiskOf`,
  },
  {
    id: "search",
    title: "Full-text search",
    explain: "A full-text search for 'cholesterin' over the printed lab names and source lines, and over the LOINC names, the same two indexes the app's search uses.",
    file: "health_graph/queries.py",
    url: REPO + "health_graph/queries.py",
    cypher: `CALL () {
  MATCH (o:Observation)
  SEARCH o IN (FULLTEXT INDEX observation_text FOR 'cholesterin' LIMIT 20) SCORE AS score
  RETURN o, score
  UNION
  MATCH (lc:LoincCode)
  SEARCH lc IN (FULLTEXT INDEX loinc_text FOR 'cholesterin' LIMIT 20) SCORE AS score
  MATCH (o:Observation)-[:CODED_BY]->(lc)
  RETURN o, score
}
RETURN o.display AS label, o.code AS loinc, left(o.effectiveDate, 10) AS date,
       o.valueQuantity AS value, o.unit AS unit, max(score) AS score
ORDER BY score DESC, date`,
  },
  {
    id: "stats",
    title: "What is in the graph",
    explain: "Node counts per label: the person's values and reports next to the knowledge layer of risks, scores, reference ranges and studies.",
    file: "health_graph/queries.py",
    url: REPO + "health_graph/queries.py",
    cypher: `MATCH (n)
RETURN labels(n)[0] AS label, count(*) AS n
ORDER BY n DESC, label`,
  },
];
