#!/usr/bin/env node
/*
 * Generates FHIR R4 collection Bundles for testing / load testing the native deserializer's code filtering.
 *
 *   node generate-test-data.js [--codes <code-list.txt>] [--out <dir>] [--only <substring>] [--seed <n>]
 *
 * Defaults: codes = ../TestData/MY25_AllCodes.txt, out = ../TestData/Generated
 *
 * Everything is deterministic (seeded PRNG, uuid v5 ids), so the same command always writes the same bytes.
 *
 * "Good" codes are codes from the code list given to the deserializer (ValueSetDictionary), "bad" codes are
 * made up codes of the same shapes (NDC, SNOMED, ICD-10-CM, ICD-10-PCS, HCPCS) that are verified not to be in it.
 *
 * Besides the bundles it writes manifest.json with, for every file, how many entries the filter must keep. That
 * number is worked out here from the filtering rules (a resource is kept if it has a Coding in the list, if it is a
 * Patient/Coverage/Practitioner/PractitionerRole, or if it references / is referenced by a resource that is), so the
 * data validates the deserializer (see GeneratedDataTests.cs) as well as loads it.
 *
 * Note: the filter ignores the Coding.system when it is given a .txt code list, the system URLs here are the
 * plausible ones for each code. If you load value sets from a folder instead, the system matters.
 */
'use strict';
const fs = require('fs');
const path = require('path');
const crypto = require('crypto');

// ---------------------------------------------------------------- arguments
const argv = process.argv.slice(2);
const arg = (name, fallback) => { const i = argv.indexOf('--' + name); return i >= 0 ? argv[i + 1] : fallback; };
const codesFile = path.resolve(arg('codes', path.join(__dirname, '..', 'TestData', 'MY25_AllCodes.txt')));
const outDir = path.resolve(arg('out', path.join(__dirname, '..', 'TestData', 'Generated')));
const only = arg('only', '');
const baseSeed = parseInt(arg('seed', '20250101'), 10);

// ---------------------------------------------------------------- code list
const goodCodes = fs.readFileSync(codesFile, 'utf8').split(/\r?\n/).map(s => s.trim()).filter(Boolean);
const goodSet = new Set(goodCodes);
if (goodCodes.length === 0) throw new Error('no codes in ' + codesFile);

const SYSTEMS = {
  ndc: 'http://hl7.org/fhir/sid/ndc',
  snomed: 'http://snomed.info/sct',
  icd10cm: 'http://hl7.org/fhir/sid/icd-10-cm',
  icd10pcs: 'http://www.cms.gov/Medicare/Coding/ICD10',
  hcpcs: 'http://www.cms.gov/Medicare/Coding/HCPCSReleaseCodeSets',
  cpt: 'http://www.ama-assn.org/go/cpt',
};

function systemFor(code) {
  if (code.includes('.')) return SYSTEMS.icd10cm;
  if (/^[A-Z]\d{4}$/.test(code)) return SYSTEMS.hcpcs;
  if (/^[0-9A-Z]{7}$/.test(code) && /[A-Z]/.test(code)) return SYSTEMS.icd10pcs;
  if (/^\d{11}$/.test(code)) return SYSTEMS.ndc;
  if (/^\d{5}$/.test(code)) return SYSTEMS.cpt;
  if (/^\d{6,18}$/.test(code)) return SYSTEMS.snomed;
  return SYSTEMS.hcpcs;
}

// ---------------------------------------------------------------- random + ids
function mulberry32(seed) {
  let a = seed >>> 0;
  return function () {
    a = (a + 0x6D2B79F5) >>> 0;
    let t = a;
    t = Math.imul(t ^ (t >>> 15), t | 1);
    t ^= t + Math.imul(t ^ (t >>> 7), t | 61);
    return ((t ^ (t >>> 14)) >>> 0) / 4294967296;
  };
}
const int = (rng, lo, hi) => lo + Math.floor(rng() * (hi - lo + 1)); // inclusive
const pick = (rng, arr) => arr[Math.floor(rng() * arr.length)];
function shuffle(rng, arr) {
  for (let i = arr.length - 1; i > 0; i--) { const j = Math.floor(rng() * (i + 1)); [arr[i], arr[j]] = [arr[j], arr[i]]; }
  return arr;
}

const NAMESPACE = Buffer.from('6ba7b8109dad11d180b400c04fd430c8', 'hex'); // the standard URL namespace, as the FHIR skill suggests a fixed one
function uuid5(name) {
  const h = crypto.createHash('sha1').update(NAMESPACE).update(name).digest();
  h[6] = (h[6] & 0x0f) | 0x50;
  h[8] = (h[8] & 0x3f) | 0x80;
  const x = h.subarray(0, 16).toString('hex');
  return `${x.slice(0, 8)}-${x.slice(8, 12)}-${x.slice(12, 16)}-${x.slice(16, 20)}-${x.slice(20)}`;
}

const digits = (rng, n) => { let s = String(int(rng, 1, 9)); while (s.length < n) s += int(rng, 0, 9); return s; };
const UP = 'ABCDEFGHIJKLMNOPQRSTUVWXYZ';

// a made-up code that looks like one of the real ones but is not in the list
function badCode(rng) {
  for (;;) {
    let c;
    switch (int(rng, 0, 5)) {
      case 0: c = digits(rng, 11); break;                                                  // NDC
      case 1: c = digits(rng, int(rng, 6, 18)); break;                                     // SNOMED
      case 2: c = pick(rng, UP) + int(rng, 0, 9) + int(rng, 0, 9) + '.' + digits(rng, int(rng, 1, 3)); break; // ICD-10-CM
      case 3: c = digits(rng, 3) + pick(rng, UP) + pick(rng, UP) + int(rng, 0, 9) + pick(rng, UP); break;     // ICD-10-PCS
      case 4: c = pick(rng, UP) + digits(rng, 4); break;                                   // HCPCS
      default: c = digits(rng, 5); break;                                                  // CPT
    }
    if (!goodSet.has(c)) return c;
  }
}

// codes that appear in every resource besides the ones under test (statuses, categories ...): none may be in the list
const FIXED_CODES = ['active', 'confirmed', 'final', 'completed', 'order', 'laboratory', 'problem-list-item', 'finished', 'AMB']; // every code used inside a Coding besides the ones under test (primitives like Patient.gender do not count)
for (const c of FIXED_CODES) if (goodSet.has(c)) throw new Error(`the fixed code "${c}" is in the code list, pick another so it cannot count as a good code`);

const coding = (code) => ({ system: systemFor(code), code, display: 'Concept ' + code });

// ---------------------------------------------------------------- resources
const AUTO_TYPES = new Set(['Patient', 'Coverage', 'Practitioner', 'PractitionerRole']);
const TYPES = ['Condition', 'Observation', 'Procedure', 'MedicationRequest'];

function dateAt(rng) {
  return `20${int(rng, 20, 25)}-${String(int(rng, 1, 12)).padStart(2, '0')}-${String(int(rng, 1, 28)).padStart(2, '0')}`;
}

// codings: array of Coding objects for the resource's main code. extra: { encounterRef }
function buildCoded(rng, ds, index, type, codings, patientRef, encounterRef) {
  const id = uuid5(`${ds}/${type}/${index}`);
  const text = 'Test ' + type + ' ' + index;
  let r;
  switch (type) {
    case 'Condition':
      r = {
        resourceType: 'Condition', id,
        clinicalStatus: { coding: [{ system: 'http://terminology.hl7.org/CodeSystem/condition-clinical', code: 'active' }] },
        verificationStatus: { coding: [{ system: 'http://terminology.hl7.org/CodeSystem/condition-ver-status', code: 'confirmed' }] },
        category: [{ coding: [{ system: 'http://terminology.hl7.org/CodeSystem/condition-category', code: 'problem-list-item' }] }],
        code: { coding: codings, text },
        subject: { reference: patientRef },
        onsetDateTime: dateAt(rng),
        recordedDate: dateAt(rng),
      };
      break;
    case 'Observation':
      r = {
        resourceType: 'Observation', id, status: 'final',
        category: [{ coding: [{ system: 'http://terminology.hl7.org/CodeSystem/observation-category', code: 'laboratory' }] }],
        code: { coding: codings, text },
        subject: { reference: patientRef },
        effectiveDateTime: dateAt(rng),
        valueQuantity: { value: Math.round(rng() * 20000) / 100, unit: 'mg/dL', system: 'http://unitsofmeasure.org', code: 'mg/dL' },
      };
      break;
    case 'Procedure':
      r = {
        resourceType: 'Procedure', id, status: 'completed',
        code: { coding: codings, text },
        subject: { reference: patientRef },
        performedDateTime: dateAt(rng),
      };
      break;
    default:
      r = {
        resourceType: 'MedicationRequest', id, status: 'active', intent: 'order',
        medicationCodeableConcept: { coding: codings, text },
        subject: { reference: patientRef },
        authoredOn: dateAt(rng),
      };
      break;
  }
  if (encounterRef && type !== 'MedicationRequest') r.encounter = { reference: encounterRef };
  return { resource: r, type, id };
}

function buildPatient(ds) {
  const id = uuid5(`${ds}/Patient/0`);
  return {
    resource: {
      resourceType: 'Patient', id, active: true,
      identifier: [{ use: 'official', system: 'http://example.org/mrn', value: 'MRN-' + id.slice(0, 8) }],
      name: [{ family: 'Testpatient', given: ['Load'] }],
      gender: 'female', birthDate: '1970-01-01',
    },
    type: 'Patient', id, good: false, refs: [],
  };
}

// ---------------------------------------------------------------- datasets
// each returns an array of items { resource, type, id, good (has a Coding in the list), refs: ['Type/id', ...] }
function codedItems(ds, count, rng, codingsFor) {
  const patient = buildPatient(ds);
  const patientRef = `Patient/${patient.id}`;
  const items = [patient];
  for (let i = 0; i < count; i++) {
    const { goodN, codes } = codingsFor(i);
    const item = buildCoded(rng, ds, i, TYPES[i % TYPES.length], codes.map(coding), patientRef, null);
    item.good = goodN > 0;
    item.refs = [patientRef];
    items.push(item);
  }
  return items;
}

const goodSample = (rng, n) => Array.from({ length: n }, () => pick(rng, goodCodes));
const badSample = (rng, n) => Array.from({ length: n }, () => badCode(rng));
const mix = (rng, good, bad) => ({ goodN: good.length, codes: shuffle(rng, [...good, ...bad]) });

const datasets = [
  {
    file: '01_small_all_good_300.json',
    description: '300 resources, each with 1 code from the list',
    build(ds, rng) { return codedItems(ds, 300, rng, () => mix(rng, goodSample(rng, 1), [])); },
  },
  {
    file: '02_small_mixed_300.json',
    description: '300 resources: about a third have only bad codes (1-4), the rest 1-3 good codes mixed with 0-4 bad ones',
    build(ds, rng) {
      return codedItems(ds, 300, rng, () => rng() < 0.34
        ? mix(rng, [], badSample(rng, int(rng, 1, 4)))
        : mix(rng, goodSample(rng, int(rng, 1, 3)), badSample(rng, int(rng, 0, 4))));
    },
  },
  {
    file: '03_small_all_bad_300.json',
    description: '300 resources with only bad codes (1-4 each): the filter keeps just the patient',
    build(ds, rng) { return codedItems(ds, 300, rng, () => mix(rng, [], badSample(rng, int(rng, 1, 4)))); },
  },
  {
    file: '04_hundreds_of_bad_codes_200.json',
    description: '200 resources with 100-300 bad codes each; every second one has a single good code hidden among them',
    build(ds, rng) {
      return codedItems(ds, 200, rng, (i) => mix(rng, i % 2 === 0 ? goodSample(rng, 1) : [], badSample(rng, int(rng, 100, 300))));
    },
  },
  {
    file: '05_reference_graph_404.json',
    description: '404 resources in a patient-shaped graph: encounters (class code good/bad), conditions/observations referencing the patient and encounter, uncoded locations and tasks, so references decide what is kept',
    build(ds, rng) {
      const patient = buildPatient(ds);
      const patientRef = `Patient/${patient.id}`;
      const items = [patient];
      const add = (item, good, refs) => { item.good = good; item.refs = refs; items.push(item); return item; };
      const bare = (type, name, extra) => { const id = uuid5(`${ds}/${type}/${name}`); return { resource: Object.assign({ resourceType: type, id }, extra), type, id }; };

      add(bare('Coverage', 'cov', { status: 'active', beneficiary: { reference: patientRef }, payor: [{ reference: patientRef }] }), false, [patientRef]);
      add(bare('Practitioner', 'prac', { active: true, name: [{ family: 'Doctor' }] }), false, []);
      const org = add(bare('Organization', 'org', { active: true, name: 'Test Org' }), false, []);
      const orgRef = `Organization/${org.id}`;

      for (let e = 0; e < 40; e++) {
        const encGood = rng() < 0.5;
        const encCode = encGood ? pick(rng, goodCodes) : badCode(rng);
        const enc = bare('Encounter', 'enc' + e, {
          status: 'finished',
          class: { system: 'http://terminology.hl7.org/CodeSystem/v3-ActCode', code: 'AMB' },
          type: [{ coding: [coding(encCode)] }],
          subject: { reference: patientRef },
          serviceProvider: { reference: orgRef },
        });
        add(enc, encGood, [patientRef, orgRef]);
        const encRef = `Encounter/${enc.id}`;

        for (let c = 0; c < 3; c++) {
          const good = rng() < 0.4;
          const item = buildCoded(rng, ds, `${e}-c${c}`, 'Condition', [coding(good ? pick(rng, goodCodes) : badCode(rng))], patientRef, encRef);
          add(item, good, [patientRef, encRef]);
        }
        for (let o = 0; o < 4; o++) {
          const good = rng() < 0.4;
          const item = buildCoded(rng, ds, `${e}-o${o}`, 'Observation', [coding(good ? pick(rng, goodCodes) : badCode(rng))], patientRef, encRef);
          add(item, good, [patientRef, encRef]);
        }
        // no codes of their own: only kept through a reference
        add(bare('Location', 'loc' + e, { status: 'active', name: 'Room ' + e }), false, []);
        add(bare('Task', 'task' + e, { status: 'completed', intent: 'order', focus: { reference: encRef } }), false, [encRef]);
      }
      return items;
    },
  },
  {
    file: 'whale_10500_resources_3good_10bad.json',
    description: 'WHALE: 10,500 resources, each with 3 good and 10 bad codes (shuffled) -> all are kept',
    build(ds, rng) { return codedItems(ds, 10500, rng, () => mix(rng, goodSample(rng, 3), badSample(rng, 10))); },
  },
  {
    file: 'whale_20000_resources_all_bad.json',
    description: 'WHALE: 20,000 resources, each with 13 bad codes (same size as the whale above) -> only the patient is kept',
    build(ds, rng) { return codedItems(ds, 20000, rng, () => mix(rng, [], badSample(rng, 13))); },
  },
  {
    file: 'whale_30500_combined.json',
    description: 'WHALE: both of the above in one bundle: 10,500 resources with 3 good + 10 bad codes, then 20,000 with 13 bad codes',
    build(ds, rng) {
      const a = codedItems(ds, 10500, rng, () => mix(rng, goodSample(rng, 3), badSample(rng, 10)));
      // the all-bad ones get their own ids (index offset) and reference the same patient
      const patientRef = `Patient/${a[0].id}`;
      const b = [];
      for (let i = 0; i < 20000; i++) {
        const item = buildCoded(rng, ds, 100000 + i, TYPES[i % TYPES.length], badSample(rng, 13).map(coding), patientRef, null);
        item.good = false; item.refs = [patientRef];
        b.push(item);
      }
      return a.concat(b);
    },
  },
];

// fully populated resources of all the types the measures read (see full-resources.js)
datasets.push(...require('./full-resources')({ int, pick, shuffle, uuid5, badCode, coding, goodCodes, goodSet }).datasets);

// ---------------------------------------------------------------- what the filter must keep
function expectedKept(items) {
  const key = (it) => `${it.type}/${it.id}`;
  const primary = new Set(items.filter(it => it.good && !AUTO_TYPES.has(it.type)).map(key));
  const valid = new Set();
  for (const it of items) if (AUTO_TYPES.has(it.type) || primary.has(key(it))) valid.add(key(it));
  for (const it of items) {
    const ownerValid = primary.has(key(it)) || AUTO_TYPES.has(it.type);
    for (const ref of it.refs) {
      if (primary.has(ref) || ownerValid) { valid.add(key(it)); valid.add(ref); }
    }
  }
  return items.filter(it => valid.has(key(it))).length;
}

// ---------------------------------------------------------------- writing
function writeBundle(file, items) {
  const fd = fs.openSync(file, 'w');
  try {
    let buf = '{"resourceType":"Bundle","type":"collection","entry":[';
    for (let i = 0; i < items.length; i++) {
      const r = items[i].resource;
      buf += (i ? ',' : '') + `{"fullUrl":"https://example.org/${r.resourceType}/${r.id}","resource":${JSON.stringify(r)}}`;
      if (buf.length > (1 << 20)) { fs.writeSync(fd, buf); buf = ''; }
    }
    buf += ']}';
    fs.writeSync(fd, buf);
  } finally { fs.closeSync(fd); }
}

fs.mkdirSync(outDir, { recursive: true });
// only written once: the file is tracked, so rewriting it on every run shows up as a change (line endings)
const ignoreFile = path.join(outDir, '.gitignore');
if (!fs.existsSync(ignoreFile)) fs.writeFileSync(ignoreFile, '# generated by tools/generate-test-data.js\n*\n!.gitignore\n');

const manifest = { generator: 'tools/generate-test-data.js', codeList: path.basename(codesFile), codesInList: goodCodes.length, files: [] };
let n = 0;
for (const spec of datasets) {
  if (only && !spec.file.includes(only)) continue;
  const rng = mulberry32(baseSeed + (++n) * 7919);
  const ds = spec.file.replace(/\.json$/, '');
  const items = spec.build(ds, rng);
  const file = path.join(outDir, spec.file);
  writeBundle(file, items);

  const codedCount = items.filter(it => !AUTO_TYPES.has(it.type)).length;
  const kept = expectedKept(items);
  const bytes = fs.statSync(file).size;
  manifest.files.push({ file: spec.file, description: spec.description, entries: items.length, bytes, expectedKeptWithFilter: kept, expectedKeptWithoutFilter: items.length });
  console.log(`${spec.file.padEnd(44)} ${String(items.length).padStart(6)} entries  ${(bytes / 1048576).toFixed(1).padStart(6)} MB   filter keeps ${kept}`);
}
fs.writeFileSync(path.join(outDir, 'manifest.json'), JSON.stringify(manifest, null, 2));
console.log(`\nwrote ${manifest.files.length} files + manifest.json to ${outDir}`);
