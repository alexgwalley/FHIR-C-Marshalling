/*
 * Fully populated resources for generate-test-data.js: all the resource types the measures in TestData/DataRequirements read
 * (Claim, Condition, Coverage, DiagnosticReport, Encounter, ExplanationOfBenefit, Location, Medication, MedicationDispense,
 * Observation, Patient, Practitioner, PractitionerRole, Procedure, ServiceRequest), with the elements real data has: narrative,
 * identifiers, extensions, performers, notes, ranges, dosage... Claims and ExplanationOfBenefits have many `item`, `diagnosis`
 * and `procedure` entries, which is where most of the bytes of real claims data are.
 *
 * The codes under test (in the list or not) go where the codes of a resource are in real data: Condition.code, Claim.item[].productOrService,
 * Claim.diagnosis[].diagnosisCodeableConcept, Claim.procedure[].procedureCodeableConcept ... A share of the resources are "decoys":
 * their only code in the list is in an element a measure does not read (Condition.bodySite, Observation.interpretation ...). The code filter
 * keeps those, and a field projection removes the element again: exactly the case to check "filter first, then project".
 *
 * Every other Coding (statuses, categories...) uses codes verified not to be in the list. Whether a resource has a code in the list and what it
 * references is worked out from the finished resource, not from what was asked for, so the manifest cannot disagree with the data.
 */
'use strict';

module.exports = function (kit) {
  const { int, pick, shuffle, uuid5, badCode, coding, goodCodes, goodSet } = kit;

  // ---------------------------------------------------------------- small pieces
  const neutral = (system, code, display) => {
    // many ordinary codes (place of service 11, revenue centers...) are in the list: prefix those so none can count as a code under test
    const safe = goodSet.has(code) ? "L-" + code : code;
    if (goodSet.has(safe)) throw new Error(`neutral code "${safe}" is in the code list`);
    return { system, code: safe, display: display || code };
  };
  // real codes that happen to be in the list (race, ethnicity). Only used on a Patient, which is always kept, so they cannot change what is kept
  const real = (system, code, display) => ({ system, code, display });
  const cc = (system, code, display) => ({ coding: [neutral(system, code, display)], text: display || code });
  const T = 'http://terminology.hl7.org/CodeSystem/';
  const word = (i) => ['alpha', 'bravo', 'delta', 'echo', 'kilo', 'lima', 'sierra', 'tango'][i % 8];
  const pad = (n) => String(n).padStart(2, '0');
  const date = (rng) => `20${int(rng, 21, 25)}-${pad(int(rng, 1, 12))}-${pad(int(rng, 1, 28))}`;
  const dateTime = (rng) => `${date(rng)}T${pad(int(rng, 7, 18))}:${pad(int(rng, 0, 59))}:00Z`;
  const period = (rng) => { const s = date(rng); return { start: s, end: s.slice(0, 8) + pad(Math.min(28, parseInt(s.slice(8), 10) + int(rng, 0, 5))) }; };
  const money = (rng, hi) => ({ value: Math.round(rng() * hi * 100) / 100, currency: 'USD' });
  const narrative = (type, id, status) => ({ status: 'generated', div: `<div xmlns="http://www.w3.org/1999/xhtml"><p><b>${type}</b> ${id}</p><p>Status: ${status || 'active'}. Generated narrative standing in for the human readable summary most systems attach to every resource.</p></div>` });
  const identifier = (rng, type, i) => [{ use: 'usual', type: cc(T + 'v2-0203', 'MR', 'Medical record number'), system: `http://hospital.example.org/${type.toLowerCase()}`, value: `${type[0]}${int(rng, 100000, 999999)}-${i}` }];
  const note = (rng, i) => ({ authorString: 'Dr. ' + word(i), time: dateTime(rng), text: `Reviewed with the patient. Findings ${word(i)} consistent with the prior assessment; follow up in ${1 + i % 6} weeks if symptoms persist or change.` });
  const ref = (type, id, display) => ({ reference: `${type}/${id}`, display: display || `${type} ${id.slice(0, 8)}` });

  const idOf = (ds, type, name) => uuid5(`${ds}/${type}/${name}`);

  // what every resource carries
  function base(rng, type, id, i, status) {
    return {
      resourceType: type, id,
      meta: { versionId: String(1 + i % 5), lastUpdated: dateTime(rng), source: 'http://hospital.example.org/ehr', profile: [`http://hl7.org/fhir/us/core/StructureDefinition/us-core-${type.toLowerCase()}`] },
      text: narrative(type, id, status),
      extension: [{ url: 'http://hospital.example.org/StructureDefinition/source-system', valueString: 'EHR-' + word(i) }, { url: 'http://hospital.example.org/StructureDefinition/batch', valueInteger: i % 97 }],
    };
  }
  const codeableOf = (codings, text) => ({ coding: codings, text });

  // ---------------------------------------------------------------- builders
  // ctx: { ds, rng, patient, org, practitioners[], roles[], locations[], coverage, enc, i }
  // codings: Codings for the main coded element(s); decoy: a Coding for an element no measure reads (or undefined)
  const B = {};

  B.Patient = (c) => {
    const id = idOf(c.ds, 'Patient', 'main'), r = c.rng;
    return Object.assign(base(r, 'Patient', id, 0), {
      identifier: [{ use: 'usual', type: cc(T + 'v2-0203', 'MR', 'Medical record number'), system: 'http://hospital.example.org/mrn', value: 'MRN-' + id.slice(0, 8) }, { use: 'official', system: 'http://hl7.org/fhir/sid/us-ssn', value: '999-' + int(r, 10, 99) + '-' + int(r, 1000, 9999) }],
      active: true,
      name: [{ use: 'official', family: 'Testpatient', given: ['Load', 'Test'], prefix: ['Ms.'] }, { use: 'nickname', given: ['Lo'] }],
      telecom: [{ system: 'phone', value: '555-0100', use: 'home' }, { system: 'email', value: 'load.test@example.org', use: 'work' }],
      gender: 'female', birthDate: '1968-04-12', deceasedBoolean: false,
      address: [{ use: 'home', line: ['1 Main Street', 'Apt 4'], city: 'Springfield', state: 'IL', postalCode: '62704', country: 'US', period: { start: '2010-01-01' } }, { use: 'work', line: ['500 Industrial Way'], city: 'Springfield', state: 'IL', postalCode: '62702' }],
      maritalStatus: cc(T + 'v3-MaritalStatus', 'M', 'Married'),
      multipleBirthBoolean: false,
      contact: [{ relationship: [cc(T + 'v2-0131', 'N', 'Next-of-Kin')], name: { family: 'Testpatient', given: ['Next'] }, telecom: [{ system: 'phone', value: '555-0199' }] }],
      communication: [{ language: cc('urn:ietf:bcp:47', 'en', 'English'), preferred: true }],
      generalPractitioner: [ref('Practitioner', c.practitioners[0])], managingOrganization: ref('Organization', c.org),
      extension: [
        { url: 'http://hl7.org/fhir/us/core/StructureDefinition/us-core-race', extension: [{ url: 'ombCategory', valueCoding: real('urn:oid:2.16.840.1.113883.6.238', '2106-3', 'White') }, { url: 'text', valueString: 'White' }] },
        { url: 'http://hl7.org/fhir/us/core/StructureDefinition/us-core-ethnicity', extension: [{ url: 'ombCategory', valueCoding: real('urn:oid:2.16.840.1.113883.6.238', '2186-5', 'Not Hispanic or Latino') }, { url: 'text', valueString: 'Not Hispanic or Latino' }] },
        { url: 'http://hl7.org/fhir/us/core/StructureDefinition/us-core-birthsex', valueCode: 'F' },
      ],
    });
  };

  B.Organization = (c) => Object.assign(base(c.rng, 'Organization', c.org, 0), {
    identifier: [{ system: 'http://hl7.org/fhir/sid/us-npi', value: '1234567893' }], active: true,
    type: [cc(T + 'organization-type', 'prov', 'Healthcare Provider')], name: 'Springfield General Hospital',
    telecom: [{ system: 'phone', value: '555-0123' }], address: [{ line: ['100 Hospital Drive'], city: 'Springfield', state: 'IL', postalCode: '62701' }],
  });

  B.Practitioner = (c, k) => {
    const id = c.practitioners[k], r = c.rng;
    return Object.assign(base(r, 'Practitioner', id, k), {
      identifier: [{ system: 'http://hl7.org/fhir/sid/us-npi', value: String(1000000000 + int(r, 1, 999999999)) }], active: true,
      name: [{ family: 'Doctor' + k, given: ['Pat', 'Q'], prefix: ['Dr.'], suffix: ['MD'] }],
      telecom: [{ system: 'phone', value: '555-02' + pad(k), use: 'work' }], address: [{ line: ['100 Hospital Drive'], city: 'Springfield', state: 'IL' }],
      gender: k % 2 ? 'male' : 'female', birthDate: `19${int(r, 55, 85)}-0${int(r, 1, 9)}-1${int(r, 0, 9)}`,
      qualification: [{ identifier: [{ system: 'http://example.org/licenses', value: 'LIC' + int(r, 1000, 9999) }], code: cc(T + 'v2-0360', 'MD', 'Doctor of Medicine'), period: { start: '2000-01-01' }, issuer: ref('Organization', c.org) }],
      communication: [cc('urn:ietf:bcp:47', 'en', 'English')],
    });
  };

  B.PractitionerRole = (c, k) => Object.assign(base(c.rng, 'PractitionerRole', c.roles[k], k), {
    active: true, period: { start: '2015-01-01' }, practitioner: ref('Practitioner', c.practitioners[k % c.practitioners.length]), organization: ref('Organization', c.org),
    code: [cc(T + 'practitioner-role', 'doctor', 'Doctor')], specialty: [cc('http://nucc.org/provider-taxonomy', '207Q00000X', 'Family Medicine')],
    location: [ref('Location', c.locations[k % c.locations.length])], telecom: [{ system: 'phone', value: '555-03' + pad(k) }],
    availableTime: [{ daysOfWeek: ['mon', 'tue', 'wed'], availableStartTime: '08:00:00', availableEndTime: '17:00:00' }],
  });

  B.Location = (c, k) => Object.assign(base(c.rng, 'Location', c.locations[k], k), {
    identifier: [{ system: 'http://hospital.example.org/locations', value: 'LOC-' + k }], status: 'active', name: 'Clinic Room ' + (k + 1), description: 'Outpatient room ' + word(k),
    mode: 'instance', type: [cc(T + 'v3-RoleCode', 'OF', 'Outpatient facility')], telecom: [{ system: 'phone', value: '555-04' + pad(k) }],
    address: { line: ['100 Hospital Drive', 'Suite ' + (k + 1)], city: 'Springfield', state: 'IL', postalCode: '62701' }, physicalType: cc(T + 'location-physical-type', 'ro', 'Room'),
    managingOrganization: ref('Organization', c.org),
  });

  B.Coverage = (c) => Object.assign(base(c.rng, 'Coverage', c.coverage, 0), {
    identifier: [{ system: 'http://payer.example.org/members', value: 'MEM' + int(c.rng, 100000, 999999) }], status: 'active', type: cc(T + 'v3-ActCode', 'HIP', 'health insurance plan policy'),
    policyHolder: ref('Patient', c.patient), subscriber: ref('Patient', c.patient), subscriberId: 'SUB' + int(c.rng, 100000, 999999), beneficiary: ref('Patient', c.patient),
    relationship: cc(T + 'subscriber-relationship', 'self', 'Self'), period: { start: '2023-01-01', end: '2025-12-31' }, payor: [ref('Organization', c.org)],
    class: [{ type: cc(T + 'coverage-class', 'plan', 'Plan'), value: 'PLAN-GOLD', name: 'Gold Plan' }, { type: cc(T + 'coverage-class', 'group', 'Group'), value: 'GRP-100', name: 'Employer Group' }], order: 1, network: 'In-Network',
  });

  B.Medication = (c, k, codings, decoy) => Object.assign(base(c.rng, 'Medication', c.medications[k], k), {
    identifier: [{ system: 'http://hospital.example.org/medications', value: 'MED-' + k }], code: codeableOf(codings, 'Medication ' + k), status: 'active',
    form: decoyOr(decoy, cc(T + 'v3-orderableDrugForm', 'TAB', 'Tablet')),
    ingredient: [{ itemCodeableConcept: cc('http://www.nlm.nih.gov/research/umls/rxnorm', 'ING-' + k, 'Ingredient ' + k), isActive: true, strength: { numerator: { value: 500, unit: 'mg', system: 'http://unitsofmeasure.org', code: 'mg' }, denominator: { value: 1, unit: 'tablet' } } }],
    batch: { lotNumber: 'LOT' + int(c.rng, 1000, 9999), expirationDate: '2027-01-01' },
  });
  // the decoy replaces a neutral concept with one that holds a Coding (probably in the list) the measures do not read
  function decoyOr(decoy, neutralConcept) { return decoy ? { coding: [decoy, ...neutralConcept.coding], text: neutralConcept.text } : neutralConcept; }

  B.Encounter = (c, codings, decoy) => {
    const r = c.rng, id = c.enc;
    return Object.assign(base(r, 'Encounter', id, c.i, 'finished'), {
      identifier: identifier(r, 'Encounter', c.i), status: 'finished',
      class: neutral('http://terminology.hl7.org/CodeSystem/v3-ActCode', 'AMB', 'ambulatory'),
      type: [codeableOf(codings, 'Office visit')], serviceType: cc(T + 'service-type', '124', 'General Practice'),
      priority: decoyOr(decoy, cc(T + 'v3-ActPriority', 'R', 'routine')),
      subject: ref('Patient', c.patient),
      participant: [{ type: [cc(T + 'v3-ParticipationType', 'PPRF', 'primary performer')], period: period(r), individual: ref('Practitioner', pick(r, c.practitioners)) }, { type: [cc(T + 'v3-ParticipationType', 'ATND', 'attender')], individual: ref('Practitioner', pick(r, c.practitioners)) }],
      period: period(r), reasonCode: [cc('http://snomed.info/sct-local', 'REASON-' + (c.i % 7), 'Reason for visit')],
      diagnosis: c.conditionIds.map((cid, k) => ({ condition: ref('Condition', cid), use: cc(T + 'diagnosis-role', 'AD', 'Admission diagnosis'), rank: k + 1 })),
      hospitalization: { admitSource: cc(T + 'admit-source', 'outp', 'Other outpatient'), dischargeDisposition: cc(T + 'discharge-disposition', 'home', 'Home') },
      location: [{ location: ref('Location', pick(r, c.locations)), status: 'completed', period: period(r) }], serviceProvider: ref('Organization', c.org),
    });
  };

  B.Condition = (c, k, codings, decoy) => {
    const r = c.rng, id = c.conditionIds[k];
    return Object.assign(base(r, 'Condition', id, c.i + k), {
      identifier: identifier(r, 'Condition', c.i + k),
      clinicalStatus: cc(T + 'condition-clinical', 'active', 'Active'), verificationStatus: cc(T + 'condition-ver-status', 'confirmed', 'Confirmed'),
      category: [cc(T + 'condition-category', 'problem-list-item', 'Problem List Item'), cc(T + 'condition-category', 'encounter-diagnosis', 'Encounter Diagnosis')],
      severity: cc('http://snomed.info/sct-local', 'SEV-' + (k % 3), 'Severity'),
      code: codeableOf(codings, 'Condition ' + word(c.i + k)),
      bodySite: [decoyOr(decoy, cc('http://snomed.info/sct-local', 'SITE-' + (k % 4), 'Body site'))],
      subject: ref('Patient', c.patient), encounter: ref('Encounter', c.enc),
      onsetDateTime: dateTime(r), abatementDateTime: dateTime(r), recordedDate: date(r),
      recorder: ref('Practitioner', pick(r, c.practitioners)), asserter: ref('Practitioner', pick(r, c.practitioners)),
      stage: [{ summary: cc('http://snomed.info/sct-local', 'STAGE-' + (k % 4), 'Stage'), type: cc('http://snomed.info/sct-local', 'STAGETYPE', 'Clinical staging') }],
      evidence: [{ code: [cc('http://snomed.info/sct-local', 'EVID-' + (k % 5), 'Evidence')], detail: [ref('Observation', c.observationIds[k % c.observationIds.length])] }],
      note: [note(r, c.i + k), note(r, c.i + k + 1)],
    });
  };

  B.Observation = (c, k, codings, decoy) => {
    const r = c.rng, id = c.observationIds[k], i = c.i + k;
    const o = Object.assign(base(r, 'Observation', id, i, 'final'), {
      identifier: identifier(r, 'Observation', i), basedOn: [ref('ServiceRequest', c.serviceRequestId)], status: 'final',
      category: [cc(T + 'observation-category', 'laboratory', 'Laboratory'), cc(T + 'observation-category', 'vital-signs', 'Vital Signs')],
      code: codeableOf(codings, 'Observation ' + word(i)), subject: ref('Patient', c.patient), encounter: ref('Encounter', c.enc),
      effectiveDateTime: dateTime(r), issued: dateTime(r), performer: [ref('Practitioner', pick(r, c.practitioners)), ref('Organization', c.org)],
      interpretation: [decoyOr(decoy, cc(T + 'v3-ObservationInterpretation', 'N', 'Normal'))],
      note: [note(r, i)], bodySite: cc('http://snomed.info/sct-local', 'BODY-' + (k % 6), 'Body site'), method: cc('http://snomed.info/sct-local', 'METHOD-' + (k % 3), 'Method'),
      device: { display: 'Analyzer ' + word(i) },
      referenceRange: [{ low: { value: 10, unit: 'mg/dL', system: 'http://unitsofmeasure.org', code: 'mg/dL' }, high: { value: 120, unit: 'mg/dL', system: 'http://unitsofmeasure.org', code: 'mg/dL' }, text: '10 - 120 mg/dL' }],
      component: [1, 2, 3].map((n) => ({ code: cc('http://loinc.org-local', 'COMP-' + n, 'Component ' + n), valueQuantity: { value: Math.round(r() * 10000) / 100, unit: 'mmHg', system: 'http://unitsofmeasure.org', code: 'mm[Hg]' } })),
    });
    if (k % 2) o.valueQuantity = { value: Math.round(r() * 20000) / 100, unit: 'mg/dL', system: 'http://unitsofmeasure.org', code: 'mg/dL' };
    else o.valueCodeableConcept = cc('http://snomed.info/sct-local', 'VAL-' + (k % 5), 'Result value');
    return o;
  };

  B.Procedure = (c, codings, decoy) => {
    const r = c.rng, id = c.procedureId;
    return Object.assign(base(r, 'Procedure', id, c.i, 'completed'), {
      identifier: identifier(r, 'Procedure', c.i), status: 'completed', category: cc('http://snomed.info/sct-local', 'PROC-CAT', 'Diagnostic procedure'),
      code: codeableOf(codings, 'Procedure ' + word(c.i)), subject: ref('Patient', c.patient), encounter: ref('Encounter', c.enc), performedPeriod: period(r),
      recorder: ref('Practitioner', pick(r, c.practitioners)), asserter: ref('Practitioner', pick(r, c.practitioners)),
      performer: [{ function: cc(T + 'v2-0912', 'PP', 'Primary Performer'), actor: ref('Practitioner', pick(r, c.practitioners)), onBehalfOf: ref('Organization', c.org) }],
      location: ref('Location', pick(r, c.locations)), reasonCode: [cc('http://snomed.info/sct-local', 'REASON-' + (c.i % 7), 'Reason')],
      bodySite: [cc('http://snomed.info/sct-local', 'SITE-' + (c.i % 4), 'Body site')], outcome: decoyOr(decoy, cc('http://snomed.info/sct-local', 'OUT-1', 'Successful')),
      report: [ref('DiagnosticReport', c.reportId)], complication: [cc('http://snomed.info/sct-local', 'NOCOMP', 'No complication')], note: [note(r, c.i)],
    });
  };

  B.ServiceRequest = (c, codings, decoy) => {
    const r = c.rng, id = c.serviceRequestId;
    return Object.assign(base(r, 'ServiceRequest', id, c.i), {
      identifier: identifier(r, 'ServiceRequest', c.i), status: 'completed', intent: 'order', category: [decoyOr(decoy, cc('http://snomed.info/sct-local', 'SR-CAT', 'Laboratory procedure'))],
      priority: 'routine', code: codeableOf(codings, 'Service ' + word(c.i)), subject: ref('Patient', c.patient), encounter: ref('Encounter', c.enc),
      occurrenceDateTime: dateTime(r), authoredOn: dateTime(r), requester: ref('Practitioner', pick(r, c.practitioners)), performer: [ref('Practitioner', pick(r, c.practitioners))],
      reasonCode: [cc('http://snomed.info/sct-local', 'REASON-' + (c.i % 7), 'Reason')], note: [note(r, c.i)],
    });
  };

  B.DiagnosticReport = (c, codings, decoy) => {
    const r = c.rng, id = c.reportId;
    return Object.assign(base(r, 'DiagnosticReport', id, c.i, 'final'), {
      identifier: identifier(r, 'DiagnosticReport', c.i), basedOn: [ref('ServiceRequest', c.serviceRequestId)], status: 'final', category: [decoyOr(decoy, cc(T + 'v2-0074', 'LAB', 'Laboratory'))],
      code: codeableOf(codings, 'Report ' + word(c.i)), subject: ref('Patient', c.patient), encounter: ref('Encounter', c.enc), effectiveDateTime: dateTime(r), issued: dateTime(r),
      performer: [ref('Practitioner', pick(r, c.practitioners)), ref('Organization', c.org)], result: c.observationIds.map((oid) => ref('Observation', oid)),
      conclusion: 'No acute findings; results reviewed with the patient.', conclusionCode: [cc('http://snomed.info/sct-local', 'CONC-1', 'Normal')],
    });
  };

  B.MedicationDispense = (c, codings, decoy, byReference) => {
    const r = c.rng, id = c.dispenseId;
    const d = Object.assign(base(r, 'MedicationDispense', id, c.i, 'completed'), {
      identifier: identifier(r, 'MedicationDispense', c.i), status: 'completed', category: decoyOr(decoy, cc(T + 'medicationdispense-category', 'outpatient', 'Outpatient')),
      subject: ref('Patient', c.patient), context: ref('Encounter', c.enc), performer: [{ function: cc(T + 'medicationdispense-performer-function', 'finalchecker', 'Final Checker'), actor: ref('Practitioner', pick(r, c.practitioners)) }],
      location: ref('Location', pick(r, c.locations)), type: cc(T + 'v3-ActCode', 'FF', 'First Fill'), quantity: { value: 30, unit: 'tablet', system: 'http://unitsofmeasure.org', code: '{tablet}' },
      daysSupply: { value: 30, unit: 'days', system: 'http://unitsofmeasure.org', code: 'd' }, whenPrepared: dateTime(r), whenHandedOver: dateTime(r),
      dosageInstruction: [{ sequence: 1, text: 'Take 1 tablet by mouth daily', timing: { repeat: { frequency: 1, period: 1, periodUnit: 'd' } }, route: cc('http://snomed.info/sct-local', 'ORAL', 'Oral route'), doseAndRate: [{ doseQuantity: { value: 1, unit: 'tablet' } }] }],
      substitution: { wasSubstituted: false },
    });
    if (byReference) d.medicationReference = ref('Medication', byReference); else d.medicationCodeableConcept = codeableOf(codings, 'Dispensed medication');
    return d;
  };

  // claims and EOBs: the main codes are spread over the items, diagnoses and procedures
  function claimParts(c, codings, decoy, sizes) {
    const r = c.rng;
    const nItems = int(r, sizes.items[0], sizes.items[1]), nDiag = int(r, sizes.diag[0], sizes.diag[1]), nProc = int(r, sizes.proc[0], sizes.proc[1]);
    const slots = nItems + nDiag + nProc;
    // codes go to the slots round-robin; slots without a code under test get a neutral one
    const spread = Array.from({ length: slots }, () => []);
    codings.forEach((cd, n) => spread[n % slots].push(cd));
    const filler = (n) => neutral('http://terminology.hl7.org/CodeSystem/ex-local', 'FILL-' + (n % 50), 'Filler');
    const slot = (n) => spread[n].length ? spread[n] : [filler(n)];
    const diagnosis = Array.from({ length: nDiag }, (_, n) => ({ sequence: n + 1, diagnosisCodeableConcept: codeableOf(slot(nItems + n), 'Diagnosis ' + (n + 1)), type: [cc(T + 'ex-diagnosistype', n ? 'secondary' : 'principal', n ? 'Secondary' : 'Principal')], onAdmission: cc(T + 'ex-diagnosis-on-admission', 'y', 'Yes') }));
    const procedure = Array.from({ length: nProc }, (_, n) => ({ sequence: n + 1, type: [cc(T + 'ex-procedure-type', 'primary', 'Primary')], date: dateTime(r), procedureCodeableConcept: codeableOf(slot(nItems + nDiag + n), 'Procedure ' + (n + 1)) }));
    const items = Array.from({ length: nItems }, (_, n) => ({
      sequence: n + 1, careTeamSequence: [1], diagnosisSequence: [1 + n % nDiag], procedureSequence: nProc ? [1 + n % nProc] : undefined, informationSequence: [1],
      revenue: cc(T + 'ex-revenue-center', 'REV-' + (100 + n % 9), 'Revenue ' + n), category: cc(T + 'ex-benefitcategory', '1', 'Medical Care'),
      productOrService: codeableOf(slot(n), 'Service ' + (n + 1)), modifier: [cc(T + 'modifiers', n % 2 ? '25' : 'a0', 'Modifier')],
      servicedDate: date(r), locationCodeableConcept: cc(T + 'ex-serviceplace', '11', 'Office'), quantity: { value: int(r, 1, 4) },
      unitPrice: money(r, 500), net: money(r, 2000), udi: n % 5 === 0 ? [ref('Device', uuid5(`${c.ds}/Device/${c.i}-${n}`))] : undefined,
    }));
    return { diagnosis, procedure, items };
  }

  B.Claim = (c, codings, decoy, sizes) => {
    const r = c.rng, id = c.claimId, parts = claimParts(c, codings, decoy, sizes);
    return clean(Object.assign(base(r, 'Claim', id, c.i), {
      identifier: identifier(r, 'Claim', c.i), status: 'active', type: cc(T + 'claim-type', 'professional', 'Professional'), subType: cc(T + 'ex-claimsubtype', 'ip', 'Inpatient'),
      use: 'claim', patient: ref('Patient', c.patient), billablePeriod: period(r), created: dateTime(r), enterer: ref('Practitioner', pick(r, c.practitioners)),
      insurer: ref('Organization', c.org), provider: ref('Practitioner', pick(r, c.practitioners)), priority: decoyOr(decoy, cc(T + 'processpriority', 'normal', 'Normal')),
      fundsReserve: cc(T + 'fundsreserve', 'provider', 'Provider'), payee: { type: cc(T + 'payeetype', 'provider', 'Provider'), party: ref('Practitioner', pick(r, c.practitioners)) },
      careTeam: [{ sequence: 1, provider: ref('Practitioner', pick(r, c.practitioners)), responsible: true, role: cc(T + 'claimcareteamrole', 'primary', 'Primary provider') }, { sequence: 2, provider: ref('Practitioner', pick(r, c.practitioners)), role: cc(T + 'claimcareteamrole', 'assist', 'Assisting') }],
      supportingInfo: [{ sequence: 1, category: cc(T + 'claiminformationcategory', 'info', 'Information'), code: cc('http://hospital.example.org/info', 'INFO-1', 'Info'), timingDate: date(r) }, { sequence: 2, category: cc(T + 'claiminformationcategory', 'onset', 'Onset'), timingDate: date(r) }],
      diagnosis: parts.diagnosis, procedure: parts.procedure,
      insurance: [{ sequence: 1, focal: true, coverage: ref('Coverage', c.coverage), preAuthRef: ['PA-' + int(r, 1000, 9999)] }],
      accident: { date: date(r), type: cc(T + 'v3-ActIncidentCode', 'MVA', 'motor vehicle accident') },
      item: parts.items, total: money(r, 20000),
    }));
  };

  B.ExplanationOfBenefit = (c, codings, decoy, sizes) => {
    const r = c.rng, id = c.eobId, parts = claimParts(c, codings, decoy, sizes);
    parts.items.forEach((it, n) => {
      it.adjudication = [{ category: cc(T + 'adjudication', 'submitted', 'Submitted Amount'), amount: money(r, 2000) }, { category: cc(T + 'adjudication', 'eligible', 'Eligible Amount'), amount: money(r, 1500) }, { category: cc(T + 'adjudication', 'benefit', 'Benefit Amount'), amount: money(r, 1200) }];
      it.noteNumber = [1];
    });
    return clean(Object.assign(base(r, 'ExplanationOfBenefit', id, c.i), {
      identifier: identifier(r, 'ExplanationOfBenefit', c.i), status: 'active', type: cc(T + 'claim-type', 'professional', 'Professional'), use: 'claim', patient: ref('Patient', c.patient),
      billablePeriod: period(r), created: dateTime(r), insurer: ref('Organization', c.org), provider: ref('Practitioner', pick(r, c.practitioners)), claim: ref('Claim', c.claimId),
      outcome: 'complete', disposition: 'Claim settled as per contract.', careTeam: [{ sequence: 1, provider: ref('Practitioner', pick(r, c.practitioners)), role: cc(T + 'claimcareteamrole', 'primary', 'Primary provider') }],
      supportingInfo: [{ sequence: 1, category: cc(T + 'claiminformationcategory', 'info', 'Information'), timingDate: date(r) }],
      diagnosis: parts.diagnosis, procedure: parts.procedure, precedence: 1,
      insurance: [{ focal: true, coverage: ref('Coverage', c.coverage) }], item: parts.items,
      addItem: [{ itemSequence: [1], productOrService: cc('http://hospital.example.org/addon', 'ADD-1', 'Add-on'), net: money(r, 100) }],
      total: [{ category: cc(T + 'adjudication', 'submitted', 'Submitted Amount'), amount: money(r, 20000) }, { category: cc(T + 'adjudication', 'benefit', 'Benefit Amount'), amount: money(r, 15000) }],
      payment: { type: decoyOr(decoy, cc(T + 'ex-paymenttype', 'complete', 'Complete')), date: date(r), amount: money(r, 15000) },
      processNote: [{ number: 1, type: 'display', text: 'Processed according to the plan benefits.' }],
      benefitBalance: [{ category: cc(T + 'ex-benefitcategory', '1', 'Medical Care'), financial: [{ type: cc(T + 'benefit-type', 'benefit', 'Benefit'), allowedMoney: money(r, 5000), usedMoney: money(r, 1000) }] }],
    }));
  };

  // undefined members (optional arrays) must not end up in the JSON as null
  function clean(o) { return JSON.parse(JSON.stringify(o)); }

  // ---------------------------------------------------------------- scanning a finished resource
  // Codings: the elements of `coding` arrays, Encounter.class, and meta.tag / meta.security
  function scan(resource) {
    const out = { good: false, refs: [] };
    const seen = (cd) => { if (cd && typeof cd.code === 'string' && typeof cd.system === 'string' && goodSet.has(cd.code)) out.good = true; };
    (function walk(node, key) {
      if (Array.isArray(node)) { node.forEach((n) => walk(n, key)); return; }
      if (!node || typeof node !== 'object') return;
      if (key === 'coding') seen(node);
      if (typeof node.reference === 'string') out.refs.push(node.reference);
      for (const k of Object.keys(node)) walk(node[k], k);
    })(resource, '');
    if (resource.resourceType === 'Encounter') seen(resource.class);
    return out;
  }

  // ---------------------------------------------------------------- datasets
  // the codes of one coded resource: how many are in the list, how many are not
  function codesFor(rng, o) {
    const good = rng() < o.goodRate ? int(rng, 1, o.goodMax) : 0;
    const bad = good ? int(rng, 0, o.badMax) : int(rng, 1, o.badMax + 1);
    const list = shuffle(rng, [...Array.from({ length: good }, () => pick(rng, goodCodes)), ...Array.from({ length: bad }, () => badCode(rng))]);
    return { good, codings: list.map(coding) };
  }
  // an element of the list that is not read by a measure: the resource's only good code lives there
  const decoyFor = (rng, o, good) => (!good && rng() < o.decoyRate) ? coding(pick(rng, goodCodes)) : undefined;

  /*
   * One patient's data: shared resources (organization, practitioners and their roles, locations, coverage, medications) and then
   * `encounters` visits, each with 2 conditions, 3 observations, a procedure, a service request, a diagnostic report, a medication
   * dispense, a claim and an explanation of benefit.
   */
  function graph(ds, rng, o) {
    const items = [];
    const add = (resource) => { const s = scan(resource); items.push({ resource, type: resource.resourceType, id: resource.id, good: s.good, refs: s.refs }); return resource; };
    const c = { ds, rng, org: idOf(ds, 'Organization', 'main'), patient: idOf(ds, 'Patient', 'main'), coverage: idOf(ds, 'Coverage', 'main'),
      practitioners: [0, 1, 2].map((k) => idOf(ds, 'Practitioner', k)), roles: [0, 1, 2].map((k) => idOf(ds, 'PractitionerRole', k)),
      locations: [0, 1, 2, 3, 4].map((k) => idOf(ds, 'Location', k)), medications: [0, 1, 2, 3, 4, 5].map((k) => idOf(ds, 'Medication', k)), i: 0 };

    add(B.Patient(c)); add(B.Organization(c)); add(B.Coverage(c));
    c.practitioners.forEach((_, k) => add(B.Practitioner(c, k)));
    c.roles.forEach((_, k) => add(B.PractitionerRole(c, k)));
    c.locations.forEach((_, k) => add(B.Location(c, k)));
    c.medications.forEach((_, k) => { const cs = codesFor(rng, o); add(B.Medication(c, k, cs.codings, decoyFor(rng, o, cs.good))); });

    for (let e = 0; e < o.encounters; e++) {
      c.i = e * 20;
      c.enc = idOf(ds, 'Encounter', e);
      c.conditionIds = [0, 1].map((k) => idOf(ds, 'Condition', `${e}-${k}`));
      c.observationIds = [0, 1, 2].map((k) => idOf(ds, 'Observation', `${e}-${k}`));
      c.procedureId = idOf(ds, 'Procedure', e); c.serviceRequestId = idOf(ds, 'ServiceRequest', e); c.reportId = idOf(ds, 'DiagnosticReport', e);
      c.dispenseId = idOf(ds, 'MedicationDispense', e); c.claimId = idOf(ds, 'Claim', e); c.eobId = idOf(ds, 'ExplanationOfBenefit', e);

      const coded = (fn) => { const cs = codesFor(rng, o); return fn(cs.codings, decoyFor(rng, o, cs.good)); };
      coded((cd, d) => add(B.Encounter(c, cd, d)));
      c.conditionIds.forEach((_, k) => coded((cd, d) => add(B.Condition(c, k, cd, d))));
      c.observationIds.forEach((_, k) => coded((cd, d) => add(B.Observation(c, k, cd, d))));
      coded((cd, d) => add(B.Procedure(c, cd, d)));
      coded((cd, d) => add(B.ServiceRequest(c, cd, d)));
      coded((cd, d) => add(B.DiagnosticReport(c, cd, d)));
      const viaReference = e % 3 === 0;
      coded((cd, d) => add(B.MedicationDispense(c, cd, d, viaReference ? c.medications[e % c.medications.length] : undefined)));
      // claims carry many more codes: spread over many items, diagnoses and procedures
      const claimOpts = Object.assign({}, o, { goodMax: o.goodMax, badMax: o.badMax * 3 });
      const claimCodes = codesFor(rng, claimOpts);
      add(B.Claim(c, claimCodes.codings, decoyFor(rng, o, claimCodes.good), o.claim));
      const eobCodes = codesFor(rng, claimOpts);
      add(B.ExplanationOfBenefit(c, eobCodes.codings, decoyFor(rng, o, eobCodes.good), o.claim));
    }
    return items;
  }

  const CLAIM_SIZES = { items: [4, 12], diag: [2, 6], proc: [1, 3] };
  const BIG_CLAIM_SIZES = { items: [10, 30], diag: [4, 10], proc: [2, 6] };

  return {
    graph, B,
    datasets: [
      { file: '06_full_patient_300.json', description: 'FULL: one patient, about 300 fully populated resources of the 15 types the measures read (claims and EOBs with 4-12 items, 2-6 diagnoses, 1-3 procedures); 40% of the coded resources have a good code, 10% of the others only in an element no measure reads',
        build: (ds, rng) => graph(ds, rng, { encounters: 23, goodRate: 0.4, goodMax: 2, badMax: 3, decoyRate: 0.1, claim: CLAIM_SIZES }) },
      { file: '07_full_claims_heavy_1500.json', description: 'FULL: about 1,500 resources, claims and EOBs with 10-30 items, 4-10 diagnoses and 2-6 procedures each, a few good codes among many bad ones',
        build: (ds, rng) => graph(ds, rng, { encounters: 123, goodRate: 0.25, goodMax: 2, badMax: 6, decoyRate: 0.15, claim: BIG_CLAIM_SIZES }) },
      { file: 'full_whale_10500.json', description: 'FULL WHALE: about 10,500 fully populated resources of the 15 types, 3 good + several bad codes on most coded resources',
        build: (ds, rng) => graph(ds, rng, { encounters: 873, goodRate: 0.9, goodMax: 3, badMax: 10, decoyRate: 0.05, claim: CLAIM_SIZES }) },
      { file: 'full_whale_20000_mostly_bad.json', description: 'FULL WHALE: about 20,000 fully populated resources where only about 2% of the coded resources have a good code in the usual place and 3% only in an element no measure reads (what they reference is kept with them)',
        build: (ds, rng) => graph(ds, rng, { encounters: 1665, goodRate: 0.02, goodMax: 1, badMax: 10, decoyRate: 0.03, claim: CLAIM_SIZES }) },
    ],
  };
};
