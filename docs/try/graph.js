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
    title: "A risk score and its inputs",
    explain: "Each published risk score, the LOINC codes it reads (USES) and the newest value of each. The app computes a score only when all are there and links the result to exactly those values; the sample has none of these lab values, so this shows what is missing.",
    file: "health_graph/risk.py",
    url: REPO + "health_graph/risk.py",
    cypher: `MATCH (rs:RiskScore)-[:ESTIMATES]->(h:HealthRisk)
MATCH (rs)-[:USES]->(lc:LoincCode)
OPTIONAL MATCH (o:Observation)-[:CODED_BY]->(lc)
WHERE o.duplicateOf IS NULL AND o.valueQuantity IS NOT NULL
WITH rs, h, lc, o ORDER BY o.effectiveDate DESC
WITH rs, h, lc, collect(o)[0] AS newest
ORDER BY lc.code
RETURN rs.name AS score, h.name AS risk,
       count(newest) + ' of ' + count(lc) AS measured,
       collect(lc.code + ': ' + coalesce(toString(newest.valueQuantity) + ' '
               + newest.unit + ' (' + left(newest.effectiveDate, 10) + ')', 'not measured')) AS inputs,
       rs.source AS source
ORDER BY score`,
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
