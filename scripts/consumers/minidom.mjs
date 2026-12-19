// A small XML DOM for node: just what RouteGadget's parsers use from the browser's DOMParser —
// getElementsByTagName (descendants, document order), getAttribute, attributes.length, textContent, parentNode.nodeName,
// documentElement. Namespace declarations stay attributes, as in a browser.
const ENT = { amp: "&", lt: "<", gt: ">", quot: '"', apos: "'" };
const decode = (s) => s.replace(/&(#x[0-9a-fA-F]+|#\d+|\w+);/g, (m, e) =>
  e[0] === "#" ? String.fromCodePoint(e[1] === "x" ? parseInt(e.slice(2), 16) : parseInt(e.slice(1), 10)) : (ENT[e] ?? m));

class Node {
  constructor(type, name) { this.nodeType = type; this.nodeName = name; this.childNodes = []; this.parentNode = null; }
  get textContent() { return this.nodeType === 3 ? this.data : this.childNodes.map((c) => c.textContent).join(""); }
  getElementsByTagName(name) {
    const out = [];
    const walk = (n) => { for (const c of n.childNodes) if (c.nodeType === 1) { if (name === "*" || c.nodeName === name) out.push(c); walk(c); } };
    walk(this);
    return out;
  }
}
class Element extends Node {
  constructor(name) { super(1, name); this.tagName = name; this.attributes = []; }
  getAttribute(n) { const a = this.attributes.find((x) => x.name === n); return a ? a.value : null; }
  hasAttribute(n) { return this.attributes.some((x) => x.name === n); }
}
class Text extends Node { constructor(data) { super(3, "#text"); this.data = data; } }
class Document extends Node {
  constructor() { super(9, "#document"); }
  get documentElement() { return this.childNodes.find((c) => c.nodeType === 1) ?? null; }
}

export class DOMParser {
  parseFromString(xml) {
    const doc = new Document();
    const stack = [doc];
    let i = 0;
    const top = () => stack[stack.length - 1];
    const add = (n) => { n.parentNode = top(); top().childNodes.push(n); };
    while (i < xml.length) {
      if (xml.startsWith("<?", i)) { i = xml.indexOf("?>", i) + 2; continue; }
      if (xml.startsWith("<!--", i)) { i = xml.indexOf("-->", i) + 3; continue; }
      if (xml.startsWith("<![CDATA[", i)) { const e = xml.indexOf("]]>", i); add(new Text(xml.slice(i + 9, e))); i = e + 3; continue; }
      if (xml.startsWith("<!", i)) { i = xml.indexOf(">", i) + 1; continue; }
      if (xml.startsWith("</", i)) {
        const e = xml.indexOf(">", i);
        const name = xml.slice(i + 2, e).trim();
        if (top().nodeName !== name) throw new Error("mismatched </" + name + "> at " + i);
        stack.pop(); i = e + 1; continue;
      }
      if (xml[i] === "<") {
        const m = /^<([^\s/>]+)((?:\s+[^\s=]+\s*=\s*(?:"[^"]*"|'[^']*'))*)\s*(\/?)>/.exec(xml.slice(i));
        if (!m) throw new Error("bad tag at " + i);
        const el = new Element(m[1]);
        for (const a of m[2].matchAll(/([^\s=]+)\s*=\s*(?:"([^"]*)"|'([^']*)')/g)) el.attributes.push({ name: a[1], value: decode(a[2] ?? a[3]) });
        add(el);
        if (!m[3]) stack.push(el);
        i += m[0].length; continue;
      }
      const e = xml.indexOf("<", i);
      const text = xml.slice(i, e < 0 ? xml.length : e);
      if (stack.length > 1) add(new Text(decode(text)));
      i = e < 0 ? xml.length : e;
    }
    if (stack.length !== 1) throw new Error("unclosed element " + top().nodeName);
    return doc;
  }
}
