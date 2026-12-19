#!/usr/bin/env node
// Runs RouteGadget 2's own IOF XML 3.0 parsers (results: resultparseriofv3.js, courses: courseparser.js) over IOF files
// and compares what they read with what the file says. RouteGadget is not part of this repository: pass a checkout of
// https://github.com/Maprunner/rg2 (its src/js parser files are copied to a temp folder with the browser-only imports
// stubbed; nothing is installed and no network is used).
//
//   node scripts/consumers/rg2-check.mjs <rg2-checkout> tests/TestResults/<run>/consumers/*.xml
//
// The files come from Core/IofConsumerTests. A ResultList is read as RouteGadget's manager reads an uploaded results file,
// a CourseData as its course upload (with map positions, then georeferenced). Exit code 1 when a file reads differently
// or stops the parser; «note» lines are known limits (several races in one file: RouteGadget keeps the last).
import fs from "node:fs";
import os from "node:os";
import path from "node:path";
import { pathToFileURL, fileURLToPath } from "node:url";
import { DOMParser } from "./minidom.mjs";

const [rg2Dir, ...files] = process.argv.slice(2);
if (!rg2Dir || files.length === 0) {
  console.error("usage: node rg2-check.mjs <rg2-checkout> <file.xml> [...]");
  process.exit(2);
}

// ---- load RouteGadget's parser modules with the browser bits stubbed
const src = path.join(rg2Dir, "src", "js");
const build = fs.mkdtempSync(path.join(os.tmpdir(), "rg2-parsers-"));
const modules = ["resultparser", "resultparseriofv3", "resultparseriofv2", "resultparsercsv", "courseparser", "controls", "config", "utils"];
const stubs = {
  bootstrap: "export class Toast { constructor(el) { this.el = el } show() { this.el.shown = true; globalThis.__rg2Warnings.push(this.el.innerHTML.replace(/<[^>]+>/g, ' ').replace(/\s+/g, ' ').trim()) } }\n" +
    "export class Modal { constructor() {} show() {} hide() {} dispose() {} }\nexport class Tooltip { constructor() {} }\n",
  translate: "export const t = (s) => s\n",
  canvas: "export const ctx = {}\nexport const getMapSize = () => ({ width: 0, height: 0 })\n",
  courses: "export const getCourses = () => []\n",
};
for (const [name, body] of Object.entries(stubs)) fs.writeFileSync(path.join(build, "stub-" + name + ".mjs"), body);
for (const m of modules) {
  let text = fs.readFileSync(path.join(src, m + ".js"), "utf8");
  text = text.replace(/from\s+"([^"]+)"/g, (all, spec) => {
    if (spec === "bootstrap") return 'from "./stub-bootstrap.mjs"';
    const base = spec.replace(/^\.\//, "");
    if (["translate", "canvas", "courses"].includes(base)) return 'from "./stub-' + base + '.mjs"';
    if (modules.includes(base)) return 'from "./' + base + '.mjs"';
    throw new Error(m + ".js imports " + spec + ", which the harness does not provide");
  });
  // Vite fills import.meta.env at build time.
  fs.writeFileSync(path.join(build, m + ".mjs"), "import.meta.env ??= {};\n" + text);
}

const fakeElement = () => {
  const el = { classList: { add() {}, remove() {} }, style: {}, innerHTML: "", children: [], setAttribute() {}, addEventListener() {},
    appendChild(c) { el.children.push(c); return c; }, removeChild() {} };
  return el;
};
const toasts = [];
globalThis.__rg2Warnings = [];
globalThis.DOMParser = DOMParser;
globalThis.document = {
  getElementById: () => fakeElement(),
  createElement: () => { const el = fakeElement(); toasts.push(el); return el; },
  querySelectorAll: () => toasts.filter((t) => !t.shown),
  createRange: () => ({ createContextualFragment: () => fakeElement() }),
};
const { ResultParser } = await import(pathToFileURL(path.join(build, "resultparser.mjs")).href);
const { CourseParser } = await import(pathToFileURL(path.join(build, "courseparser.mjs")).href);

// ---- what the file says (IOF 3.0 read directly)
const kids = (el, name) => el.childNodes.filter((c) => c.nodeType === 1 && c.nodeName === name);
const kid = (el, name) => kids(el, name)[0];
const text = (el, name, dflt = "") => (kid(el, name)?.textContent ?? dflt).trim();
const clock = (iso) => (iso && iso.length >= 19 ? iso.substr(11, 8).split(":").reduce((s, v) => s * 60 + Number(v), 0) : 0);
const mmss = (secs) => Math.floor(secs / 60) + ":" + String(secs % 60).padStart(2, "0");

function expectedResults(doc) {
  const out = [];
  for (const cr of doc.getElementsByTagName("ClassResult")) {
    const cls = text(kid(cr, "Class"), "Name");
    for (const pr of kids(cr, "PersonResult")) {
      const name = kid(kid(pr, "Person"), "Name");
      const results = kids(pr, "Result");
      const r = results[results.length - 1];
      const status = text(r, "Status");
      if (status === "DidNotStart") continue;
      const start = clock(text(r, "StartTime"));
      const finish = clock(text(r, "FinishTime"));
      let splits = "";
      const codes = [];
      for (const s of kids(r, "SplitTime")) {
        const st = s.getAttribute("status") ?? "OK";
        if (st === "Additional") continue;
        splits += (st === "Missing" ? "0" : text(s, "Time", "0")) + ";";
        codes.push(text(s, "ControlCode"));
      }
      splits += finish > 0 ? finish - start : 0;
      const position = text(r, "Position");
      const time = text(r, "Time");
      out.push({
        course: cls, name: (text(name, "Given") + " " + text(name, "Family")).trim(), status,
        position: position === "0" ? "" : position, time: time ? mmss(parseInt(time, 10)) : "00:00",
        starttime: start, splits, codes: codes.join(","), chipid: text(r, "ControlCard", "0"),
        races: results.length,
      });
    }
  }
  return out;
}

function expectedCourses(doc) {
  const race = doc.getElementsByTagName("RaceCourseData")[0];
  const controls = kids(race, "Control").filter((c) => c.getAttribute("type") !== "CrossingPoint").map((c) => text(c, "Id"));
  const courses = kids(race, "Course").map((c) => ({
    name: text(c, "Name"),
    codes: kids(c, "CourseControl").filter((cc, i) => i === 0 || cc.getAttribute("type") !== "Start")
      .map((cc) => text(cc, "Control")).filter((code) => controls.includes(code)).join(","),
  }));
  const mapping = kids(race, "ClassCourseAssignment").map((a) => ({ className: text(a, "ClassName"), course: text(a, "CourseName") }));
  return { controls, courses, mapping };
}

// ---- compare
let failed = 0;
const fail = (file, msg) => { failed++; console.log("  FAIL " + msg); };
for (const file of files) {
  const xml = fs.readFileSync(file, "utf8");
  const doc = new DOMParser().parseFromString(xml);
  const root = doc.documentElement.nodeName;
  console.log(path.basename(file) + " (" + root + ")");
  globalThis.__rg2Warnings.length = 0;
  if (root === "ResultList") {
    let parsed;
    try { parsed = new ResultParser({ target: { result: xml } }, "XML"); } catch (e) { fail(file, "parser threw: " + e.message); continue; }
    for (const w of globalThis.__rg2Warnings) fail(file, "warning: " + w);
    if (!parsed.valid) { fail(file, "rg2 says the file is not valid"); continue; }
    const want = expectedResults(doc);
    if (parsed.results.length !== want.length) fail(file, "results " + parsed.results.length + " != " + want.length);
    want.forEach((w, i) => {
      const got = parsed.results[i];
      if (!got) return;
      for (const key of ["course", "name", "status", "position", "time", "starttime", "splits", "chipid"]) {
        if (String(got[key]) !== String(w[key])) fail(file, w.course + " / " + w.name + ": " + key + " rg2=" + JSON.stringify(got[key]) + " file=" + JSON.stringify(w[key]));
      }
      if (got.codes.join(",") !== w.codes) fail(file, w.course + " / " + w.name + ": codes rg2=" + got.codes.join(",") + " file=" + w.codes);
      if (w.races > 1) console.log("  note " + w.name + ": " + w.races + " races in one PersonResult — rg2 keeps the last");
    });
    console.log("  " + parsed.results.length + " results, " + parsed.resultCourses.length + " result courses (classes): " +
      parsed.resultCourses.map((c) => c.course).join(" | "));
  } else if (root === "CourseData") {
    const georef = { valid: true, getX: (lng) => lng, getY: (lng, lat) => lat };
    for (const [label, local] of [["map positions", { valid: false }], ["georeferenced", georef]]) {
      globalThis.__rg2Warnings.length = 0;
      let parsed;
      try { parsed = new CourseParser({ target: { result: xml } }, georef, local); }
      catch (e) { fail(file, label + ": parser threw: " + e.message); continue; }
      for (const w of globalThis.__rg2Warnings) fail(file, label + ": warning: " + w);
      const want = expectedCourses(doc);
      const gotControls = parsed.newcontrols.controls.map((c) => c.code);
      if (gotControls.join(",") !== want.controls.join(",")) fail(file, label + ": controls " + gotControls + " != " + want.controls);
      const bad = parsed.newcontrols.controls.filter((c) => !Number.isFinite(Number(c.x)) || !Number.isFinite(Number(c.y)));
      if (bad.length) fail(file, label + ": controls without a position: " + bad.map((c) => c.code).join(","));
      if (parsed.courses.length !== want.courses.length) fail(file, label + ": courses " + parsed.courses.length + " != " + want.courses.length);
      want.courses.forEach((w, i) => {
        const got = parsed.courses[i];
        if (!got) return;
        if (got.name !== w.name) fail(file, label + ": course " + i + " name " + got.name + " != " + w.name);
        if (got.codes.join(",") !== w.codes) fail(file, label + ": " + w.name + " codes " + got.codes.join(",") + " != " + w.codes);
      });
      if (JSON.stringify(parsed.mapping) !== JSON.stringify(want.mapping.map((m) => ({ course: m.course, className: m.className }))))
        fail(file, label + ": class mapping " + JSON.stringify(parsed.mapping) + " != " + JSON.stringify(want.mapping));
      console.log("  " + label + ": " + parsed.courses.length + " courses (" + parsed.courses.map((c) => c.name + ":" + c.controlcount).join(", ") +
        "), " + parsed.newcontrols.controls.length + " controls, " + parsed.mapping.length + " class mappings, georeferenced=" + parsed.georeferenced);
    }
  } else {
    console.log("  skipped: rg2 reads only ResultList / CourseData");
  }
}
fs.rmSync(build, { recursive: true, force: true });
console.log(failed === 0 ? "rg2: all files read as written" : "rg2: " + failed + " problem(s)");
process.exit(failed === 0 ? 0 : 1);
