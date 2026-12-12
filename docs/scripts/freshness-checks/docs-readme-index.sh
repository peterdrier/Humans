#!/bin/bash
# Freshness check: docs-readme-index
#
# --list is the source inventory used by the catalog writer and this verifier.
# Section companions, maps, help, glossaries and dated records have independent owners.

set -euo pipefail

DOC="docs/README.md"

if [ ! -f "$DOC" ]; then
  echo "FAIL [docs-readme-index]: $DOC does not exist"
  exit 1
fi

sources() {
  local section root
  find docs/sections -type f -name '*.md' ! -name SECTION-TEMPLATE.md ! -name G5-SECTION-TEMPLATE.md || return
  find docs/features/global -maxdepth 1 -type f -name '*.md' || return
  find docs/guide -type f -name '*.md' ! -name README.md ! -name GettingStarted.md ! -name Glossary.md || return

  [ -d src/Sections ] || return 1
  for root in src/Sections/Humans.*; do
    [ -f "$root/Section.cs" ] || continue
    section="$root/Docs/${root##*.}.md"
    if [ ! -f "$section" ]; then
      echo "Missing section invariant: $section" >&2
      return 1
    fi
    echo "$section"
    if [ -d "$root/Docs/features" ]; then
      find "$root/Docs/features" -maxdepth 1 -type f -name '*.md' || return
    fi
  done
}

files=$(sources | LC_ALL=C sort)
if [ "${1:-}" = --list ]; then
  printf '%s\n' "$files"
  exit 0
fi

index=$(<"$DOC")
FAIL=false
while IFS= read -r file; do
  case "$file" in
    docs/*) target="${file#docs/}" ;;
    *) target="../$file" ;;
  esac
  case "$index" in
    *"]($target)"*|*"]($target#"*) ;;
    *) echo "  MISSING link: $target"; FAIL=true ;;
  esac
done <<< "$files"

if [ "$FAIL" = "true" ]; then
  echo "FAIL [docs-readme-index]: source documents missing from README"
  exit 1
fi

echo "PASS [docs-readme-index]: README links to every non-exempt source document"
exit 0
