// Package winmeta stamps the unsigned Windows executables built by studioctl's distribution tool.
package winmeta

import (
	"encoding/binary"
	"strings"
	"unicode/utf16"

	"altinn.studio/studioctl/internal/install"
)

// Company and Product identify both executables and the server assemblies.
const (
	Company = "Digitaliseringsdirektoratet"
	Product = "Altinn Studio"
)

// https://learn.microsoft.com/windows/win32/menurc/vs-versioninfo
func versionInfo(name, description, release string, v install.FileVersion) []byte {
	const (
		wordBits    = 16
		prerelease  = 0x2
		textValue   = 1
		binaryValue = 0
	)
	productVersion := strings.TrimPrefix(strings.TrimPrefix(strings.TrimSpace(release), "studioctl/"), "v")
	var flags uint32
	if strings.Contains(productVersion, "-preview.") {
		flags = prerelease
	}
	high := uint32(v[0])<<wordBits | uint32(v[1])
	low := uint32(v[2])<<wordBits | uint32(v[3])
	var fixed []byte
	for _, word := range [...]uint32{
		0xfeef04bd, 0x10000, // VS_FIXEDFILEINFO signature and structure version
		high, low, high, low, // file and product versions
		0x3f, flags, 0x40004, 1, // flags mask, flags, NT Win32, application
		0, 0, 0, // no subtype or file date
	} {
		fixed = binary.LittleEndian.AppendUint32(fixed, word)
	}

	field := func(key, value string) []byte {
		return block(key, textValue, wide(value))
	}
	// US English, Unicode (code page 1200). Translation must match the table key.
	table := block("040904B0", textValue, nil,
		field("CompanyName", Company),
		field("FileDescription", description),
		field("FileVersion", v.String()),
		field("InternalName", name),
		field("OriginalFilename", name+".exe"),
		field("ProductName", Product),
		field("ProductVersion", productVersion),
	)
	translation := block("Translation", binaryValue, []byte{0x09, 0x04, 0xb0, 0x04})
	return block("VS_VERSION_INFO", binaryValue, fixed,
		block("StringFileInfo", textValue, nil, table),
		block("VarFileInfo", textValue, nil, translation))
}

func wide(s string) []byte {
	var data []byte
	for _, unit := range utf16.Encode([]rune(s)) {
		data = binary.LittleEndian.AppendUint16(data, unit)
	}
	return binary.LittleEndian.AppendUint16(data, 0)
}

// Values and children start on DWORD boundaries. Only text lengths count UTF-16
// code units. The block length excludes padding before the next sibling.
//
//nolint:gosec // G115: the fixed set of studioctl fields fits in a WORD.
func block(key string, kind uint16, value []byte, children ...[]byte) []byte {
	size := len(value)
	if kind == 1 {
		size /= 2
	}
	data := binary.LittleEndian.AppendUint16(nil, 0)
	data = binary.LittleEndian.AppendUint16(data, uint16(size))
	data = binary.LittleEndian.AppendUint16(data, kind)
	data = append(data, wide(key)...)
	for _, part := range append([][]byte{value}, children...) {
		for len(data)%4 != 0 {
			data = append(data, 0)
		}
		data = append(data, part...)
	}
	binary.LittleEndian.PutUint16(data, uint16(len(data)))
	return data
}
