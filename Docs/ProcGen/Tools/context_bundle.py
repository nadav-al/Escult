#!/usr/bin/env python3
"""
Deterministic library retrieval for the Escult level designer (pipeline step 0).

Implements the recipes in Docs/ProcGen/Library/README.md mechanically:
  1. design_principles.md is emitted in full (it is capped small on purpose)
  2. seed query   -- grep each atom/vector across the library
  3. 1-hop expand -- grep every [[X]] found inside the seed hits, once
  4. verdict slice -- player_feedback_bad records, when --traps is set

Retrieval is lexical + 1-hop by design: no embeddings, no index to rebuild.
This script only reads; it never writes to the library.

Usage:
  python context_bundle.py --atoms THROW_LANE,GATE_LOCK --tier easy
  python context_bundle.py --atoms PARITY_TWIST --traps --max-hits 40
"""
import argparse
import os
import re
import sys

# The library contains non-cp1252 characters (>=, arrows); force UTF-8 out so
# this is pipeable on a default Windows console.
if hasattr(sys.stdout, 'reconfigure'):
    sys.stdout.reconfigure(encoding='utf-8', errors='replace')

HERE = os.path.dirname(os.path.abspath(__file__))
LIB = os.path.normpath(os.path.join(HERE, '..', 'Library'))
WIKILINK = re.compile(r'\[\[([^\]|#]+)')


def library_files():
    """Every markdown node in the graph, Reviews included."""
    out = []
    for root, _dirs, files in os.walk(LIB):
        for f in sorted(files):
            if f.endswith('.md'):
                out.append(os.path.join(root, f))
    return out


def grep(term, files):
    """Case-insensitive fixed-string search. Returns (relpath, lineno, text)."""
    needle = term.lower()
    hits = []
    for path in files:
        try:
            with open(path, encoding='utf-8', errors='replace') as fh:
                for n, line in enumerate(fh, 1):
                    if needle in line.lower():
                        rel = os.path.relpath(path, LIB).replace(os.sep, '/')
                        hits.append((rel, n, line.rstrip()))
        except OSError:
            continue
    return hits


def emit(title, hits, max_hits):
    print('### %s  (%d hit%s)' % (title, len(hits), '' if len(hits) == 1 else 's'))
    if not hits:
        print('_no hits_\n')
        return
    for rel, n, text in hits[:max_hits]:
        print('- `%s:%d` %s' % (rel, n, text.strip()))
    if len(hits) > max_hits:
        print('- _... %d more suppressed (raise --max-hits)_' % (len(hits) - max_hits))
    print()


def main():
    ap = argparse.ArgumentParser(description='Build the step-0 library context bundle.')
    ap.add_argument('--atoms', default='',
                    help='comma-separated atoms/vectors to seed on, e.g. THROW_LANE,D4')
    ap.add_argument('--tier', default='', help='tier name, recorded in the header')
    ap.add_argument('--traps', action='store_true',
                    help='include the player_feedback_bad verdict slice')
    ap.add_argument('--max-hits', type=int, default=25,
                    help='per-section hit cap (default 25)')
    args = ap.parse_args()

    if not os.path.isdir(LIB):
        sys.exit('library not found at %s' % LIB)

    files = library_files()
    seeds = [a.strip() for a in args.atoms.split(',') if a.strip()]

    print('# Escult context bundle')
    print('tier: %s | atoms: %s | library files: %d\n'
          % (args.tier or '(unspecified)', ', '.join(seeds) or '(none)', len(files)))

    # (1) principles, in full
    principles = os.path.join(LIB, 'design_principles.md')
    print('## Design principles (full)\n')
    if os.path.isfile(principles):
        with open(principles, encoding='utf-8', errors='replace') as fh:
            print(fh.read().rstrip(), '\n')
    else:
        print('_design_principles.md missing_\n')

    # (2) seed query
    print('## Seed hits\n')
    seen_links = set()
    for atom in seeds:
        hits = grep(atom, files)
        emit(atom, hits, args.max_hits)
        for _rel, _n, text in hits:
            for link in WIKILINK.findall(text):
                seen_links.add(link.strip())

    # (3) one hop, and only one
    expand = sorted(seen_links - set(seeds))
    print('## 1-hop expansion  (%d link%s)\n'
          % (len(expand), '' if len(expand) == 1 else 's'))
    for link in expand:
        emit(link, grep(link, files), args.max_hits)

    # (4) verdict slice
    if args.traps:
        print('## Verdict slice - player_feedback_bad\n')
        emit('verdict: player_feedback_bad',
             grep('verdict: player_feedback_bad', files), args.max_hits)


if __name__ == '__main__':
    main()
