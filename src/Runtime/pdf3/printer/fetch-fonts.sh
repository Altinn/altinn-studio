#!/bin/sh
# Fetches the fonts that the printer uses, and puts them in the folder when all of them are the ones in
# fonts.sha256. All of them have the SIL Open Font License.
#
# Usage: ./fetch-fonts.sh <fonts folder>
set -eu

inter=https://github.com/rsms/inter/releases/download/v4.1/Inter-4.1.zip
noto=https://raw.githubusercontent.com/notofonts/notofonts.github.io/noto-monthly-release-2026.12.01/fonts
noto_cjk=https://raw.githubusercontent.com/notofonts/noto-cjk/Sans2.004/Sans/OTF/SimplifiedChinese
noto_emoji=https://raw.githubusercontent.com/google/fonts/8b0a1d0f5983c89bc2b93f1b5fb55f9e252744b5/ofl/notoemoji

list=$(cd "$(dirname "$0")" && pwd)/fonts.sha256
download=$(mktemp -d)
trap 'rm -r "$download"' EXIT
fonts=$download/fonts
mkdir "$fonts"

fetch() {
    curl --fail --silent --show-error --location --retry 3 --output "$1" "$2"
}

fetch "$download/Inter.zip" "$inter"
unzip -joq "$download/Inter.zip" 'extras/ttf/Inter-*.ttf' -d "$download/Inter"
while read -r _ file; do
    case $file in
        Inter-*) mv "$download/Inter/$file" "$fonts" ;;
        NotoSansCJK*) fetch "$fonts/$file" "$noto_cjk/$file" ;;
        NotoEmoji.ttf) fetch "$fonts/$file" "$noto_emoji/NotoEmoji%5Bwght%5D.ttf" ;;
        *) fetch "$fonts/$file" "$noto/${file%-*}/unhinted/ttf/$file" ;;
    esac
done <"$list"
(cd "$fonts" && sha256sum --check --quiet "$list")

mkdir -p "$1"
mv -f "$fonts"/* "$1"
