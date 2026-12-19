#!/bin/sh
# Re-takes the README screenshots into docs/images.
# Usage: tools/docshots/run.sh [lazer folder] [stable folder]
# Needs a filesystem with reflink (btrfs, xfs): the games are copied with --reflink=always, so the copy is instant and takes no space.
# The real game folders are only read; everything happens on the copy, which is deleted at the end.
set -eu
here=$(cd "$(dirname "$0")" && pwd)
lazer=${1:-$HOME/.local/share/osu}
stable=${2:-$HOME/.local/share/osu-wine/osu!}
root=$(mktemp -d "$HOME/.osu-sync-docshots.XXXXXX") # next to the games, so reflink works
trap 'rm -rf "$root"' EXIT
mkdir -p "$root/data" "$root/scratch"
cp -a --reflink=always "$lazer" "$root/lazer"
cp -a --reflink=always "$stable" "$root/stable"
OSU_SYNC_DATA="$root/data" dotnet run --project "$here" -- "$here/../../docs/images" "$root"
if [ -f "$root/data/error.log" ]; then echo "A sync pass failed while taking the shots:"; cat "$root/data/error.log"; exit 1; fi
