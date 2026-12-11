#!/usr/bin/env bash
# Writes the tags of the image to .tags, one per line.
#   tag v1.2.3            1.2.3, 1.2, 1, latest
#   tag v1.2.3-rc.1       1.2.3-rc.1 only
#   branch main           dev
#   branch feature/NAME   feature-NAME; the same for fix/NAME and integration/NAME
# Every tag is a release or follows a branch. There are none for single commits or builds. Remove the
# tag of a branch from the registry when the branch is gone.
#
# Usage: ci/image-tags.sh [git tag] [branch]
set -euo pipefail

tag="${1:-}"
branch="${2:-}"
if [ -n "$tag" ]; then
  version="${tag#v}"
  [[ "$tag" =~ ^v[0-9]+\.[0-9]+\.[0-9]+(-[0-9A-Za-z.-]+)?$ ]] || { echo "$tag is not a release tag like v1.2.3" >&2; exit 1; }
  echo "$version" > .tags
  if [[ "$version" != *-* ]]; then
    IFS=. read -r major minor _ <<<"$version"
    printf '%s\n' "$major.$minor" "$major" latest >> .tags
  fi
elif [ "$branch" = main ]; then
  echo dev > .tags
elif [[ "$branch" =~ ^(feature|fix|integration)/ ]]; then
  # Allowed in a tag: letters, digits, '_', '.' and '-', at most 128.
  name="$(tr '[:upper:]' '[:lower:]' <<<"${branch#*/}" | tr -cs 'a-z0-9._\n' '-' | sed 's/^[-.]*//; s/[-.]*$//' | cut -c1-110)"
  [ -n "$name" ] || { echo "$branch gives no usable tag" >&2; exit 1; }
  echo "${branch%%/*}-$name" > .tags
else
  echo "There are no images for the branch '$branch'" >&2
  exit 1
fi
cat .tags
