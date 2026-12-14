const fs = require("fs"), path = require("path"), { execSync } = require("child_process");
const ROOT = path.resolve(__dirname, "..", "..", "..");
process.chdir(ROOT);
const tracked = execSync("git ls-files", { encoding: "utf8" }).split(/\r?\n/).filter(Boolean);
function walk(d) { let o = []; if (!fs.existsSync(d)) return o; for (const f of fs.readdirSync(d)) { const p = path.join(d, f); if (fs.statSync(p).isDirectory()) o = o.concat(walk(p)); else if (p.endsWith(".md")) o.push(p); } return o; }
const docs = walk("docs/knowledge-base").concat(walk(".github"));
const all = new Set(tracked.concat(docs.map(d => d.replace(/\\/g, "/"))));
const byName = {}; for (const t of all) { const b = path.basename(t); (byName[b] = byName[b] || []).push(t); }
const slug = h => h.trim().toLowerCase().replace(/[^\w\- ]/g, "").replace(/ /g, "-");
const anchors = p => new Set(fs.readFileSync(p, "utf8").split(/\r?\n/).map(l => l.match(/^#+\s+(.*)/)).filter(Boolean).map(m => slug(m[1])));
const errors = [], cites = [], warnings = [];
const linkRe = /\[[^\]]*\]\(([^)\s]+)\)/g;
const citeRe = /(?<![\w/.])([A-Za-z0-9_.\-\/]+\.(?:cs|proto|json|md|csproj)):(\d+)(?:-(\d+))?/g;
for (const d of docs) {
  const text = fs.readFileSync(d, "utf8"), base = path.dirname(d);
  // Unbalanced code fences silently break every later Mermaid diagram and table
  const fences = text.split(/\r?\n/).filter(l => /^\s*```/.test(l)).length;
  if (fences % 2 !== 0) errors.push(`${d}: unbalanced code fence (${fences} fence lines)`);
  for (const m of text.matchAll(linkRe)) {
    const target = m[1]; if (target.startsWith("http")) continue;
    const [p, a] = target.split("#");
    const full = p ? path.normalize(path.join(base, p)) : d;
    if (!fs.existsSync(full)) { errors.push(`${d}: broken link ${target}`); continue; }
    if (a && full.endsWith(".md") && !anchors(full).has(a)) errors.push(`${d}: missing anchor #${a} in ${full}`);
  }
  // Resolve bare file names relative to the most recent full path mentioned on the same line
  for (const line of text.split(/\r?\n/)) {
    let lastDir = null;
    for (const m of line.matchAll(citeRe)) {
      let p = m[1], s = +m[2], e = +(m[3] || m[2]);
      let cand = all.has(p) ? [p] : [...all].filter(t => t.endsWith("/" + p));
      if (cand.length !== 1 && p.startsWith("...")) cand = [...all].filter(t => t.endsWith(p.replace(/^\.\.\.\/?/, "/")));
      if (cand.length !== 1) { const n = byName[path.basename(p)] || []; cand = n.length === 1 ? n : (lastDir ? n.filter(t => t.startsWith(lastDir)) : n); }
      if (cand.length !== 1) { errors.push(`${d}: unresolved/ambiguous ${p}:${s} -> ${cand.slice(0, 3).join(", ")}`); continue; }
      lastDir = path.dirname(cand[0]).split("/").slice(0, 3).join("/");
      const lines = fs.readFileSync(cand[0], "utf8").replace(/^\uFEFF/, "").split(/\r?\n/);
      if (s < 1 || e > lines.length || s > e) { errors.push(`${d}: out of range ${p}:${s}-${e} (len ${lines.length})`); continue; }
      // A range that starts on a blank line or a lone brace usually means the code moved
      if (/^\s*[{}]?\s*$/.test(lines[s - 1]) && p.endsWith(".cs")) warnings.push(`${d}: ${p}:${s} starts on '${lines[s - 1].trim()}'`);
      cites.push([path.basename(d), cand[0], s, e, lines[s - 1].trim().slice(0, 95)]);
    }
  }
}
console.log("ERRORS:", errors.length); errors.forEach(x => console.log("  " + x));
console.log("WARNINGS:", warnings.length); warnings.forEach(x => console.log("  " + x));
console.log("CITES:", cites.length);
process.exitCode = errors.length ? 1 : 0;
if (process.argv[2] === "show") { const seen = new Set(); for (const [doc, f, s, e, l] of cites) { const k = f + s + e; if (seen.has(k)) continue; seen.add(k); console.log(`${f}:${s}-${e} | ${l}`); } }

