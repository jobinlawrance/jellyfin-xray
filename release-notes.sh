#!/bin/sh
# Writes the release notes for a tag: what changed since the previous tag, from the commit subjects. Commits that
# only touch documentation are listed apart, and the version bump itself is left out.
# Usage: release-notes.sh <tag> [repository, as owner/name]
set -eu
tag=$1
repo=${2:-jobinlawrance/jellyfin-xray}
previous=$(git describe --tags --abbrev=0 --match "v[0-9]*" "$tag^" 2>/dev/null || true)
range=${previous:+$previous..}$tag

changes=""
docs=""
for commit in $(git rev-list --reverse --no-merges "$range"); do
    subject=$(git log -1 --format=%s "$commit")
    case $subject in "Release "[0-9]*) continue ;; esac
    line="- $subject ($(git rev-parse --short "$commit"))"
    # Documentation: Markdown files, the API guide under docs/, pictures.
    if git diff-tree --no-commit-id --name-only -r "$commit" | grep -qvE '(\.md$|^docs/|\.(png|svg|jpg)$)'; then
        changes="$changes$line
"
    else
        docs="$docs$line
"
    fi
done

if [ -n "$changes" ]; then printf '## Changes\n\n%s\n' "$changes"; fi
if [ -n "$docs" ]; then printf '## Documentation\n\n%s\n' "$docs"; fi
if [ -z "$changes$docs" ]; then printf 'No changes since %s.\n\n' "${previous:-the start}"; fi
if [ -n "$previous" ]; then
    printf '**Full changelog**: https://github.com/%s/compare/%s...%s\n' "$repo" "$previous" "$tag"
fi
