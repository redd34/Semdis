#!/usr/bin/env bash
# Usage: judge-copy.sh <judge 1|2> <team 1-6>. Makes or refreshes the judge's private copy of a team's worktree and prints its path.
set -euo pipefail
root=<scratch>
src="$root/team-$2"; dst="$root/judge-$1/team-$2"
if [ ! -e "$dst/.git" ]; then
  mkdir -p "$root/judge-$1"
  git -C <repo> worktree add --detach "$dst" "$(git -C "$src" rev-parse HEAD)" >/dev/null 2>&1
fi
rsync -a --delete --exclude /.git --exclude bin/ --exclude obj/ --exclude .nuget/ "$src/" "$dst/"
echo "$dst"
