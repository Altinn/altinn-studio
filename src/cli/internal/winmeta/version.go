// Package winmeta writes Windows executable version resources.
package winmeta

import (
	"encoding/binary"
	"fmt"
	"unicode/utf16"
)

// VersionInfo describes the file properties of a Windows executable.
// FileVersion supplies both numeric versions in VS_FIXEDFILEINFO.
type VersionInfo struct {
	CompanyName      string
	ProductName      string
	ProductVersion   string
	FileDescription  string
	OriginalFilename string
	InternalName     string
	FileVersion      [4]uint16
	Prerelease       bool
}

// FileVersionString returns the dotted four-part file version.
func (info VersionInfo) FileVersionString() string {
	v := info.FileVersion
	return fmt.Sprintf("%d.%d.%d.%d", v[0], v[1], v[2], v[3])
}

// https://learn.microsoft.com/windows/win32/menurc/vs-versioninfo
func (info VersionInfo) encode() []byte {
	const (
		wordBits    = 16
		prerelease  = 0x2
		textValue   = 1
		binaryValue = 0
	)
	v := info.FileVersion
	var flags uint32
	if info.Prerelease {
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
		field("CompanyName", info.CompanyName),
		field("FileDescription", info.FileDescription),
		field("FileVersion", info.FileVersionString()),
		field("InternalName", info.InternalName),
		field("OriginalFilename", info.OriginalFilename),
		field("ProductName", info.ProductName),
		field("ProductVersion", info.ProductVersion),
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
//nolint:gosec // G115: Stamp rejects resources that exceed the WORD size limit.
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
