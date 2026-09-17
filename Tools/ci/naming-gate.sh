#!/usr/bin/env bash
# Private-field naming gate (H-06). .editorconfig asks for _camelCase on private and
# protected fields; the rule is only enforced by an IDE, and the runner shipped with
# camelCase fields nobody noticed. This checks every member-level field declaration
# under Runtime/ and Editor/ (eight-space indentation, the class-member level of this
# code base) without needing a compilation. Allowed prefixes: `_`, `s_` (static) and
# `t_` (thread-static), the conventions the code base already uses.
#
# A full `dotnet format --verify-no-changes` needs a project that compiles the Unity
# sources; until one exists this gate and `dotnet format` on Tools/dotnet-tests~ are
# what CI runs.
set -euo pipefail
cd "$(dirname "$0")/../.."

violations=$(find Runtime Editor -name '*.cs' -print0 | xargs -0 perl -ne '
  next unless /^        (?:(?:private|protected|static|readonly|volatile|new)\s+)*(?!const\b|event\b|delegate\b|public\b|internal\b|using\b|return\b|var\b|yield\b|throw\b|foreach\b|if\b|else\b|new\b)[A-Za-z_][\w<>,\[\]\.\?]*(?:\s*<[^>]*>)?\s+([a-z]\w*)\s*(?:=(?!=|>)|;)/;
  my $name = $1;
  next if $name =~ /^(?:get|set|value)$/;
  next if $name =~ /^(?:s_|t_)/;
  print "$ARGV:$.: $_";
' ; true)

if [ -n "$violations" ]; then
  echo "naming gate: private fields must be _camelCase (see .editorconfig):" >&2
  echo "$violations" >&2
  exit 1
fi
echo "naming gate: ok"
