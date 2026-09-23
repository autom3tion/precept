"use strict";
// Emits text nodes and spans, never markup: the source is the project's own text and must never be
// parsed as HTML, whatever a scenario or a string literal happens to contain.
window.highlight = (() => {
  const span = (cls, text) => { const s = document.createElement("span"); s.className = cls; s.textContent = text; return s; };
  const gherkinKeywords = /^(\s*)(Feature:|Rule:|Background:|Scenario Outline:|Scenario Template:|Scenario:|Example:|Examples:|Given |When |Then |And |But |\* )/;

  function gherkin(lines) {
    return lines.map(line => {
      const out = document.createElement("span");
      out.className = "ln";
      const trimmed = line.trim();
      if (trimmed.startsWith("#")) { out.append(span("tok-cm", line)); return out; }
      if (trimmed.startsWith("@")) { out.append(span("tok-tag", line)); return out; }
      if (trimmed.startsWith("|")) { out.append(span("tok-table", line)); return out; }
      let rest = line;
      const m = gherkinKeywords.exec(rest);
      if (m) { out.append(document.createTextNode(m[1]), span("tok-kw", m[2])); rest = rest.slice(m[0].length); }
      // <[^<>]+> rather than <[^>]+>: on a line of unclosed "<" the looser one rescans to the end from each.
      for (const part of rest.split(/("[^"]*"|<[^<>]+>)/)) {
        if (!part) continue;
        out.append(part.startsWith("\"") ? span("tok-str", part) : part.startsWith("<") ? span("tok-num", part) : document.createTextNode(part));
      }
      return out;
    });
  }

  const csKeywords = new Set("abstract as async await base bool break byte case catch char class const continue decimal default delegate do double else enum event explicit extern false finally fixed float for foreach get goto if implicit in init int interface internal is lock long namespace new null object operator out override params private protected public readonly record ref return sealed set short sizeof static string struct switch this throw true try typeof uint ulong unchecked unsafe ushort using var virtual void volatile when where while with yield".split(" "));

  // Sticky, matched in place at i: slicing the rest of the line for every token made a long line of
  // punctuation quadratic, and a source file can be a megabyte on one line.
  const strAt = /\$?@?"(?:[^"\\]|\\.|"")*"?|'(?:[^'\\]|\\.)*'?/y;
  const attrStartAt = /\[\s*[A-Z]\w*/y;
  const attrAt = /\[[^\]]*\]?/y;
  const wordAt = /[A-Za-z_]\w*/y;
  const numAt = /\d[\d_.]*[a-zA-Z]*/y;
  function matchAt(re, line, i) { re.lastIndex = i; const m = re.exec(line); return m ? m[0] : null; }

  function csharp(lines) {
    let inBlock = false;
    return lines.map(line => {
      const out = document.createElement("span");
      out.className = "ln";
      let i = 0;
      let plain = "";
      // Runs of plain characters are joined into one text node rather than one node per character.
      const push = (cls, text) => {
        if (!cls) { plain += text; return; }
        if (plain) { out.append(document.createTextNode(plain)); plain = ""; }
        out.append(span(cls, text));
      };
      while (i < line.length) {
        if (inBlock) {
          const end = line.indexOf("*/", i);
          const stop = end < 0 ? line.length : end + 2;
          push("tok-cm", line.slice(i, stop)); i = stop; inBlock = end < 0; continue;
        }
        if (line.startsWith("//", i)) { push("tok-cm", line.slice(i)); break; }
        if (line.startsWith("/*", i)) { inBlock = true; continue; }
        const str = matchAt(strAt, line, i);
        if (str) { push("tok-str", str); i += str.length; continue; }
        if (line[i] === "[" && matchAt(attrStartAt, line, i)) {
          const attr = matchAt(attrAt, line, i);
          push("tok-attr", attr); i += attr.length; continue;
        }
        const word = matchAt(wordAt, line, i);
        if (word) { push(csKeywords.has(word) ? "tok-kw" : null, word); i += word.length; continue; }
        const num = matchAt(numAt, line, i);
        if (num) { push("tok-num", num); i += num.length; continue; }
        push(null, line[i]); i += 1;
      }
      if (plain) out.append(document.createTextNode(plain));
      return out;
    });
  }

  return { gherkin, csharp };
})();
