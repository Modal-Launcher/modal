"""
Makes the copy of the Terms of Use that comes with Modal (src/Modal.Core/Legal/Terms.md) from the website's page.

Modal asks everyone to agree to the Terms before they use it, and again after every update, so what it shows has to be
the text on modallauncher.com/terms. Run this before a release, and whenever that page changes:

    python -I tools/terms/update.py "C:/dev/Modal Launcher Website/terms.html"

The file starts with the version, the date it took effect and what each version changed (which is how Modal can say what's
different since someone last agreed). Then comes the text, in Markdown. Change the website's page, never the file.
"""

import re
import sys
from datetime import datetime
from html.parser import HTMLParser
from pathlib import Path

SITE = "https://modallauncher.com"
OUT = Path(__file__).resolve().parents[2] / "src" / "Modal.Core" / "Legal" / "Terms.md"
VOID = {"br", "img", "use", "path", "meta", "link", "input", "hr"}


class Node:
    def __init__(self, tag, attrs=()):
        self.tag, self.attrs, self.children = tag, dict(attrs), []

    @property
    def classes(self):
        return (self.attrs.get("class") or "").split()

    def all(self, test):
        for c in self.children:
            if isinstance(c, Node):
                if test(c):
                    yield c
                yield from c.all(test)

    def first(self, test):
        return next(self.all(test), None)


class Tree(HTMLParser):
    def __init__(self):
        super().__init__(convert_charrefs=True)
        self.root = Node("root")
        self.open = [self.root]

    def handle_starttag(self, tag, attrs):
        node = Node(tag, attrs)
        self.open[-1].children.append(node)
        if tag not in VOID:
            self.open.append(node)

    def handle_startendtag(self, tag, attrs):
        self.open[-1].children.append(Node(tag, attrs))

    def handle_endtag(self, tag):
        for i in range(len(self.open) - 1, 0, -1):
            if self.open[i].tag == tag:
                del self.open[i:]
                return

    def handle_data(self, data):
        self.open[-1].children.append(data)


def escape(text):
    return re.sub(r"([\\*_`\[\]<>])", r"\\\1", text)


def inline(node, skip=()):
    """What's in a node as one line of Markdown (without the blocks in `skip`)."""
    out = []
    for c in node.children:
        if isinstance(c, str):
            out.append(escape(re.sub(r"\s+", " ", c)))
        elif c in skip or c.tag == "svg" or "sr-only" in c.classes:
            continue
        elif c.tag in ("b", "strong"):
            out.append(f"**{inline(c).strip()}**")
        elif c.tag == "a":
            href = c.attrs.get("href", "")
            href = SITE + href if href.startswith("/") else SITE + "/terms" + href if href.startswith("#") else href
            out.append(f"[{inline(c).strip()}]({href})")
        else:
            out.append(inline(c))
    return re.sub(r" {2,}", " ", "".join(out)).strip()


def is_block(node):
    return isinstance(node, Node) and (node.tag in ("ol", "ul", "dl", "table") or "callout" in node.classes)


def block(node):
    if node.tag == "dl":
        return "\n".join(f"- **{inline(d.first(lambda n: n.tag == 'dt'))}:** {inline(d.first(lambda n: n.tag == 'dd'))}"
                         for d in node.children if isinstance(d, Node))
    if "callout" in node.classes:
        return "> " + inline(node.first(lambda n: n.tag == "p"))
    items = [c for c in node.children if isinstance(c, Node) and c.tag == "li"]
    if "alpha" in node.classes:  # (a), (b)… as they're numbered in the text, a line each
        return "\\\n".join(f"{inline(i.first(lambda n: 'al-n' in n.classes))} "
                           f"{inline(i, skip=[i.first(lambda n: 'al-n' in n.classes)])}" for i in items)
    return "\n".join("- " + inline(i) for i in items)


def clause(item):
    """A numbered clause: its paragraphs, and the lists between them."""
    number = item.first(lambda n: "cl-n" in n.classes)
    parts, run = [], Node("span")
    for c in item.children:
        if c is number:
            continue
        if is_block(c):
            parts += [inline(run), block(c)]
            run = Node("span")
        else:
            run.children.append(c)
    parts = [p for p in parts + [inline(run)] if p]
    return [f"**{inline(number)}** {parts[0]}"] + parts[1:]


def convert(page):
    tree = Tree()
    tree.feed(page)
    root = tree.root
    history = root.first(lambda n: n.tag == "table" and "history" in n.classes)
    rows = [[inline(td) for td in r.children if isinstance(td, Node)] for r in history.first(lambda n: n.tag == "tbody").all(lambda n: n.tag == "tr")]
    changes = [(v, datetime.strptime(d, "%d %B %Y").date().isoformat(), re.sub(r"\\(.)", r"\1", t)) for v, d, t in rows]

    meta = inline(root.first(lambda n: "legal-meta" in n.classes))
    version, effective, _ = changes[0]
    said = datetime.strptime(re.search(r"Effective (\d+ \w+ \d{4})", meta)[1], "%d %B %Y").date().isoformat()
    if f"Version {version}" not in meta or said != effective:
        sys.exit(f"The page says \"{meta}\", but the newest version in its history is {version} ({effective}). Fix the page first.")

    body = []
    for section in root.first(lambda n: n.tag == "article").all(lambda n: n.tag == "section"):
        h2 = section.first(lambda n: n.tag == "h2")
        number = h2.first(lambda n: "sec-n" in n.classes)
        body.append(f"## {inline(number)}. {inline(h2, skip=[number])}")
        for c in section.children:
            if not isinstance(c, Node) or "sec-head" in c.classes:
                continue
            if "history-title" in c.classes:
                break  # the versions: listed at the top of this file
            if "tldr" in c.classes:
                label = c.first(lambda n: n.tag == "span")
                body.append(f"*{inline(label)}: {inline(c, skip=[label])}*")
            elif "clauses" in c.classes:
                for li in (x for x in c.children if isinstance(x, Node) and x.tag == "li"):
                    body += clause(li)
            elif is_block(c):
                body.append(block(c))
            elif c.tag == "p":
                body.append(inline(c))
            else:  # the contact card
                for part in c.all(lambda n: n.tag in ("p", "a", "small")):
                    holder = Node("span")
                    holder.children = [part]
                    body.append(inline(holder if part.tag == "a" else part))
    return version, effective, changes, body


def main():
    if len(sys.argv) != 2:
        sys.exit(__doc__)
    version, effective, changes, body = convert(Path(sys.argv[1]).read_text(encoding="utf-8"))
    head = [f"version: {version}", f"effective: {effective}"] + [f"change: {v} | {d} | {t}" for v, d, t in changes]
    OUT.write_text("\n".join(head) + "\n---\n\n" + "\n\n".join(b for b in body if b) + "\n", encoding="utf-8", newline="\n")
    print(f"Terms {version}, in effect since {effective}: {sum(b.startswith('## ') for b in body)} sections, "
          f"{sum(len(b.split()) for b in body)} words")


if __name__ == "__main__":
    main()
