#!/usr/bin/env bash
set -euo pipefail
cd "$(dirname "$0")/../.."
ROOT="$PWD"
HERE="$ROOT/hackathon/e3"
APP="$HERE/app"
export NUGET_PACKAGES="$HERE/.nuget"
clean() { rm -rf "$APP/bin" "$APP/obj" "$APP"/*.cs; }
build() { dotnet build "$APP/App.csproj" -v q -m:4 >"$APP/build.log" 2>&1; }

# Exactly what the README says: its code block, the usings it lists, and the one ToyEmbedder file it links to.
readme_program() {
  printf 'using %s;\n' Semdis Semdis.Abstractions.Caching Semdis.Abstractions.Interfaces Semdis.Abstractions.Results Semdis.Abstractions.Scoping
  awk '/^## Quickstart/{s=1} s && /^```csharp/{f=1; next} f && /^```/{exit} f' "$ROOT/README.md"
}

echo "=== A. as written (README code + listed usings + linked ToyEmbedder.cs), published 0.1.0-preview.2"
clean; readme_program > "$APP/Program.cs"; cp samples/Semdis.Quickstart/ToyEmbedder.cs "$APP/"
if build; then a=built; else a=failed; grep -oE '[A-Za-z]+\.cs\([0-9,]+\): error [A-Z0-9]+: [^[]+' "$APP/build.log" | sort -u; fi
echo "A: $a"

echo "=== B. control: plus the unmentioned constants file and 'using Semdis.Quickstart;'"
{ echo 'using Semdis.Quickstart;'; readme_program; } > "$APP/Program.cs"
cp samples/Semdis.Quickstart/Constants/*.cs "$APP/"
build; b=$(dotnet "$APP/bin/Debug/net10.0/App.dll"); echo "$b"

echo "=== C. proposed self-contained block, one file"
clean; cp "$HERE/quickstart-fixed.cs" "$APP/Program.cs"
build; c=$(dotnet "$APP/bin/Debug/net10.0/App.dll"); echo "$c"

clean; rm -f "$APP/build.log"
if [ "$a" = failed ] && [[ "$b" == Semantic* ]] && [[ "$c" == Semantic* ]]; then echo "RESULT: REPRODUCED"; else echo "RESULT: NOT REPRODUCED"; fi
