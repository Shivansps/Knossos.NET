#!/bin/bash

set -o pipefail

fail_msg() {
    echo "$1"
    exit 1
}

#
# This script should be run in, or with the working directory set to, the root project directory
#

pushd "$(readlink -f "$(dirname "${BASH_SOURCE[0]}")"/..)" > /dev/null

# grab default variables
source ./packaging/vars

[ -n "$NAME" ] || fail_msg "ERROR: Name isn't specified!"
[ -n "$ID" ]   || fail_msg "ERROR: ID isn't specified!"
[ -n "$RIDS" ] || fail_msg "ERROR: Runtime IDs not specified!"

PUBLISH_DIR="$(readlink -f "${PUBLISH_DIR:=./build/publish}")"

[ -n "$PUBLISH_DIR" ] || fail_msg "ERROR: Publish directory isn't set!"
[ -d "$PUBLISH_DIR" ] || fail_msg "ERROR: Publish location isn't a directory!"


# Publish all runtime identifiers we need
for rid in $RIDS; do
    echo
    echo "Publishing $rid ..."
    echo

    if [ "$rid" = "android" ]; then
        PLATFORM=".Android"
        PLATFORM_FLAGS=()
    else
        PLATFORM=".Desktop"
        PLATFORM_FLAGS=(-r "$rid" --self-contained)
    fi

    dotnet publish "$NAME$PLATFORM/$NAME$PLATFORM.csproj" -c Release "${PLATFORM_FLAGS[@]}" -o "$PUBLISH_DIR/$rid" ||
        fail_msg "ERROR: Publishing $rid failed!"

    # Rename final executable to remove platform descriptor from it
    find "$PUBLISH_DIR/$rid" -type f -name "$NAME$PLATFORM*" -not -iname '*.pdb' -print0 |
        while IFS= read -r -d '' file; do
            filename="${file##*/}"
            mv -f -- "$file" "${file%/*}/${filename/$PLATFORM/}" || exit 1
        done || fail_msg "ERROR: Renaming the $rid output failed!"
done

echo
echo "Done."
echo
