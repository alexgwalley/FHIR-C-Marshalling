#!/usr/bin/env node
/*
 * Compares the deserializer's timing between two git refs (default: main vs performance) on the same bundles.
 *
 *   node MarshallingTests/tools/generate-test-data.js          once, to write the bundles
 *   node MarshallingTests/tools/compare-performance.js [--base main] [--head performance] [--rounds 2] [--data <dir>] [--keep]
 *
 * For each ref it makes a temporary detached git worktree (your working tree is not touched), drops
 * src/LoadComparisonTests.cs into it, builds Release, and runs that one test. Runs are interleaved
 * (base, head, base, head ...) and the best of the rounds is kept for every number, which takes most of the
 * machine noise out. Prints a markdown table and writes it next to the data (performance-comparison.md).
 */
'use strict';
const { spawnSync } = require('child_process');
const fs = require('fs');
const os = require('os');
const path = require('path');

const argv = process.argv.slice(2);
const arg = (n, d) => { const i = argv.indexOf('--' + n); return i >= 0 ? argv[i + 1] : d; };
const has = (n) => argv.includes('--' + n);

const baseRef = arg('base', 'main');
const headRef = arg('head', 'performance');
const rounds = parseInt(arg('rounds', '2'), 10);
// --head-dir <path>: measure this existing checkout/worktree as it is (uncommitted changes included) instead of a clean copy of --head
// --env KEY=VALUE (repeatable): extra environment for both runs, e.g. --env DOTNET_gcServer=1;  --tag name: suffix of the saved file
const extraEnv = {};
argv.forEach((a, i) => { if (a === '--env' && argv[i + 1]) { const [k, ...v] = argv[i + 1].split('='); extraEnv[k] = v.join('='); } });
const tag = arg('tag', '');
const headDir = arg('head-dir', '') ? path.resolve(arg('head-dir', '')) : '';

const run = (cmd, args, opts = {}) => {
  const r = spawnSync(cmd, args, Object.assign({ encoding: 'utf8', maxBuffer: 1 << 28 }, opts));
  if (r.status !== 0 && !opts.allowFail) throw new Error(`${cmd} ${args.join(' ')} failed (${r.status})\n${r.stdout}\n${r.stderr}`);
  return r;
};

const repo = run('git', ['rev-parse', '--show-toplevel'], { cwd: __dirname }).stdout.trim();
const testFile = path.join(repo, 'MarshallingTests', 'src', 'LoadComparisonTests.cs');
if (!fs.existsSync(testFile)) throw new Error('missing ' + testFile);
const dataDir = path.resolve(arg('data', path.join(repo, 'MarshallingTests', 'TestData', 'Generated')));
let codes = path.resolve(arg('codes', path.join(repo, 'MarshallingTests', 'TestData', 'MY25_AllCodes.txt')));
if (!fs.existsSync(dataDir)) throw new Error('no data in ' + dataDir + ', run generate-test-data.js first');

const work = fs.mkdtempSync(path.join(os.tmpdir(), 'fhir-compare-'));

// The code list is tracked on the branch that added it, so it is missing from the working tree while another branch
// (e.g. main) is checked out. Take it from the head ref instead of requiring it to be there.
if (!fs.existsSync(codes)) {
  const from = run('git', ['show', `${headRef}:MarshallingTests/TestData/MY25_AllCodes.txt`], { cwd: repo, allowFail: true });
  if (from.status !== 0) throw new Error(`no code list at ${codes} and none in ${headRef}; pass --codes <file>`);
  codes = path.join(work, 'MY25_AllCodes.txt');
  fs.writeFileSync(codes, from.stdout);
  console.log(`code list not in the working tree, using the one from ${headRef}`);
}
const trees = {};
const created = [];
for (const [label, ref] of [['base', baseRef], ['head', headRef]]) {
  let dir = path.join(work, label);
  if (label === 'head' && headDir) {
    dir = headDir; // used as it is
  } else {
    run('git', ['worktree', 'add', '--detach', dir, ref], { cwd: repo });
    created.push(dir);
  }
  const target = path.join(dir, 'MarshallingTests', 'src', 'LoadComparisonTests.cs');
  if (path.resolve(target) !== path.resolve(testFile)) fs.copyFileSync(testFile, target);
  trees[label] = dir;
  const sha = run('git', ['rev-parse', '--short', ref], { cwd: repo }).stdout.trim();
  console.log(`${label}: ${ref} (${sha}) -> ${dir}`);
}

try {
  for (const label of ['base', 'head']) {
    console.log(`building ${label} ...`);
    const b = run('dotnet', ['build', path.join(trees[label], 'MarshallingTests', 'MarshallingTests.csproj'), '-c', 'Release', '-nologo', '-v', 'q'], { allowFail: true });
    if (b.status !== 0) throw new Error(`build of ${label} failed:\n${b.stdout}\n${b.stderr}`);
  }

  const results = { base: [], head: [] };
  for (let round = 1; round <= rounds; round++) {
    for (const label of ['base', 'head']) {
      const out = path.join(work, `${label}-${round}.tsv`);
      console.log(`round ${round}/${rounds}: running ${label} ...`);
      const t = run('dotnet', ['test', path.join(trees[label], 'MarshallingTests', 'MarshallingTests.csproj'), '-c', 'Release', '--no-build', '--filter', 'Name=LoadComparison', '-nologo'],
        { allowFail: true, env: Object.assign({}, process.env, extraEnv, { FHIR_LOAD_DATA: dataDir, FHIR_LOAD_CODES: codes, FHIR_LOAD_RESULTS: out }) });
      if (!fs.existsSync(out)) throw new Error(`${label} produced no results:\n${t.stdout}\n${t.stderr}`);
      results[label].push(fs.readFileSync(out, 'utf8').split(/\r?\n/).filter(Boolean));
    }
  }

  // ---- merge: best (lowest) value of every number across the rounds
  const parse = (lines) => {
    const files = new Map(), parallel = new Map(); let dll = '';
    for (const l of lines) {
      const c = l.split('\t');
      if (l.startsWith('#dll')) dll = `${c[1]} (${(c[2] / 1048576).toFixed(2)} MB)`;
      else if (l.startsWith('#parallel')) parallel.set(`${c[1]}|${c[2]}`, { loads: +c[3], threads: +c[4], ms: +c[5] });
      else if (!l.startsWith('#')) files.set(c[0], { entries: +c[1], mb: +c[2], offMed: +c[3], offMin: +c[4], onMed: +c[5], onMin: +c[6], keptOff: +c[7], keptOn: +c[8] });
    }
    return { files, parallel, dll };
  };
  const best = (runs) => {
    const parsed = runs.map(parse);
    const merged = { files: new Map(), parallel: new Map(), dll: parsed[0].dll };
    for (const p of parsed) {
      for (const [k, v] of p.files) {
        const m = merged.files.get(k);
        merged.files.set(k, m ? Object.assign({}, v, { offMed: Math.min(m.offMed, v.offMed), onMed: Math.min(m.onMed, v.onMed) }) : v);
      }
      for (const [k, v] of p.parallel) {
        const m = merged.parallel.get(k);
        merged.parallel.set(k, m ? Object.assign({}, v, { ms: Math.min(m.ms, v.ms) }) : v);
      }
    }
    return merged;
  };
  const base = best(results.base), head = best(results.head);

  const fmt = (ms) => ms >= 100 ? ms.toFixed(0) : ms >= 10 ? ms.toFixed(1) : ms.toFixed(2);
  const times = (a, b) => (a / b >= 10 ? (a / b).toFixed(1) : (a / b).toFixed(2)) + 'x';
  let md = `### Deserializer timing: \`${baseRef}\` vs \`${headRef}\`\n\n`;
  if (Object.keys(extraEnv).length) md += `Runtime settings for both: ${Object.entries(extraEnv).map(([k, v]) => k + '=' + v).join(', ')}

`;
  md += `Same bundles, whole call (native parse + filter + marshalling into Firely objects), median of several runs, best of ${rounds} interleaved rounds. Times in ms, lower is better.\n\n`;
  md += `- ${baseRef}: native DLL ${base.dll}\n- ${headRef}: native DLL ${head.dll}\n\n`;
  md += `| Bundle | Entries | MB | ${baseRef} no filter | ${headRef} no filter | speedup | ${baseRef} filter | ${headRef} filter | speedup | kept entries |\n`;
  md += `|---|---:|---:|---:|---:|---:|---:|---:|---:|:---|\n`;
  let mismatches = 0;
  for (const [file, b] of base.files) {
    const h = head.files.get(file);
    if (!h) continue;
    const same = b.keptOn === h.keptOn && b.keptOff === h.keptOff;
    if (!same) mismatches++;
    md += `| ${file.replace(/\.json$/, '')} | ${b.entries} | ${b.mb} | ${fmt(b.offMed)} | ${fmt(h.offMed)} | **${times(b.offMed, h.offMed)}** | ${fmt(b.onMed)} | ${fmt(h.onMed)} | **${times(b.onMed, h.onMed)}** | ${same ? `${h.keptOn} (same)` : `**DIFFERENT** ${b.keptOn} vs ${h.keptOn}`} |\n`;
  }
  md += `\n**Batch run** (many threads loading the same mid-sized bundle, wall time for all loads):\n\n`;
  md += `| Case | ${baseRef} | ${headRef} | speedup |\n|---|---:|---:|---:|\n`;
  for (const [k, b] of base.parallel) {
    const h = head.parallel.get(k); if (!h) continue;
    const [filter, file] = k.split('|');
    md += `| ${b.loads} loads, ${b.threads} threads, filter ${filter} (${file.replace(/\.json$/, '')}) | ${fmt(b.ms)} | ${fmt(h.ms)} | **${times(b.ms, h.ms)}** |\n`;
  }
  md += mismatches ? `\n**WARNING: ${mismatches} bundle(s) kept a different number of entries between the two versions.**\n` : `\nBoth versions keep exactly the same number of entries for every bundle.\n`;

  console.log('\n' + md);
  fs.writeFileSync(path.join(dataDir, `performance-comparison${tag}.md`), md);
  console.log(`saved to ${path.join(dataDir, `performance-comparison${tag}.md`)}`);
} finally {
  if (has('keep')) console.log('kept worktrees in ' + work);
  else {
    for (const dir of created) run('git', ['worktree', 'remove', '--force', dir], { cwd: repo, allowFail: true });
    fs.rmSync(work, { recursive: true, force: true });
  }
}
