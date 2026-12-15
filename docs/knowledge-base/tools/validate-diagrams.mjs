#!/usr/bin/env node
import fs from "node:fs";
import os from "node:os";
import path from "node:path";
import { spawnSync } from "node:child_process";
import { fileURLToPath } from "node:url";

const root = path.resolve(path.dirname(fileURLToPath(import.meta.url)), "../../..");
const docsRoot = path.join(root, "docs/knowledge-base");
const includeAudits = process.argv.includes("--include-audits");
const mmdc = process.env.MMDC || "mmdc";

function walk(dir, out = []) {
  for (const entry of fs.readdirSync(dir, { withFileTypes: true })) {
    const full = path.join(dir, entry.name);
    if (entry.isDirectory()) {
      if (!includeAudits && full === path.join(docsRoot, "audits")) continue;
      walk(full, out);
    } else if (entry.isFile() && entry.name.endsWith(".md")) {
      out.push(full);
    }
  }
  return out;
}

const docs = walk(docsRoot).sort();
const temp = fs.mkdtempSync(path.join(os.tmpdir(), "nshop-mermaid-"));
const puppeteer = path.join(temp, "puppeteer.json");
fs.writeFileSync(puppeteer, JSON.stringify({ args: ["--no-sandbox"] }));

let total = 0;
const failures = [];
for (const doc of docs) {
  const text = fs.readFileSync(doc, "utf8");
  const lines = text.split(/\r?\n/);
  let block = [];
  let inMermaid = false;
  let blockIndex = 0;
  const blocks = [];
  for (const line of lines) {
    if (!inMermaid && /^\s*```mermaid\s*$/.test(line)) {
      inMermaid = true;
      block = [];
      blockIndex += 1;
      continue;
    }
    if (inMermaid && /^\s*```\s*$/.test(line)) {
      inMermaid = false;
      blocks.push({ index: blockIndex, source: block.join("\n") });
      block = [];
      continue;
    }
    if (inMermaid) block.push(line);
  }
  if (inMermaid) {
    failures.push(`${path.relative(root, doc)}: unbalanced mermaid code fence`);
    continue;
  }
  for (const item of blocks) {
    total += 1;
    const label = `${path.relative(root, doc)}#${item.index}`;
    const input = path.join(temp, `diagram-${total}.mmd`);
    const output = path.join(temp, `diagram-${total}.svg`);
    fs.writeFileSync(input, item.source + "\n");
    const result = spawnSync(mmdc, ["-q", "-i", input, "-o", output, "--puppeteerConfigFile", puppeteer], {
      cwd: root,
      encoding: "utf8",
      env: { ...process.env }
    });
    if (result.error) {
      failures.push(`${label}: failed to start ${mmdc}: ${result.error.message}`);
      continue;
    }
    if (result.status !== 0 || !fs.existsSync(output)) {
      const detail = (result.stderr || result.stdout || "").trim().split(/\r?\n/).slice(-4).join(" | ");
      failures.push(`${label}: render failed (exit ${result.status}): ${detail}`);
    } else {
      console.log(`PASS ${label}`);
    }
  }
}

fs.rmSync(temp, { recursive: true, force: true });
console.log(`\nMermaid diagrams: ${total}; failures: ${failures.length}`);
for (const failure of failures) console.log(`  FAIL ${failure}`);
process.exitCode = failures.length ? 1 : 0;
