//nolint:testpackage // Exercise the in-memory PE writer without distributing binary fixtures.
package winmeta

import (
	"bytes"
	"debug/pe"
	"encoding/binary"
	"errors"
	"strings"
	"testing"
)

func sampleVersion() VersionInfo {
	return VersionInfo{
		CompanyName:      "Example AS",
		ProductName:      "Sample",
		ProductVersion:   "1.2.3-beta",
		FileDescription:  "Command line program",
		OriginalFilename: "example.exe",
		InternalName:     "utility",
		FileVersion:      [4]uint16{1, 2, 3, 37},
		Prerelease:       true,
	}
}

func TestOversizedResource(t *testing.T) {
	t.Parallel()
	version := sampleVersion()
	version.CompanyName = strings.Repeat("x", 1<<15)
	if _, err := Stamp(emptyImage(t, pe.IMAGE_FILE_MACHINE_AMD64), version); !errors.Is(err, errVersionSize) {
		t.Fatalf("expected version size error, got %v", err)
	}
}

func TestStamp(t *testing.T) {
	t.Parallel()
	for _, machine := range []uint16{pe.IMAGE_FILE_MACHINE_AMD64, pe.IMAGE_FILE_MACHINE_ARM64} {
		version := sampleVersion()
		data, err := Stamp(emptyImage(t, machine), version)
		if err != nil {
			t.Fatal(err)
		}
		file, err := pe.NewFile(bytes.NewReader(data))
		if err != nil {
			t.Fatal(err)
		}
		h, ok := file.OptionalHeader.(*pe.OptionalHeader64)
		s := file.Section(".rsrc")
		if !ok || s == nil || file.Machine != machine || s.VirtualAddress != h.DataDirectory[2].VirtualAddress ||
			s.VirtualAddress+s.VirtualSize > h.SizeOfImage || s.Offset%h.FileAlignment != 0 {
			t.Fatal("invalid PE resource section")
		}
		resources := data[s.Offset:][:s.VirtualSize]
		if !bytes.Equal(resources[88:], version.encode()) ||
			binary.LittleEndian.Uint32(resources[72:]) != s.VirtualAddress+88 {
			t.Fatal("incorrect resource data entry")
		}
	}
}

func TestReplaceVersion(t *testing.T) {
	t.Parallel()
	const base = 0x2000
	resources := make([]byte, 128)
	writeResources(resources, base, []byte("old version"))
	copy(resources[100:], "manifest")
	before := bytes.Clone(resources)
	err := replaceVersion(resources, base, make([]byte, 12))
	if !errors.Is(err, errLayout) || !bytes.Equal(resources, before) {
		t.Fatal("oversize replacement should fail without changing the image")
	}
	if err = replaceVersion(resources, base, []byte("new")); err != nil {
		t.Fatal(err)
	}
	if !bytes.Equal(resources[100:], before[100:]) || string(resources[88:91]) != "new" ||
		binary.LittleEndian.Uint32(resources[76:]) != 3 {
		t.Fatal("expected only the version data and its length to change")
	}
}

func emptyImage(t *testing.T, machine uint16) []byte {
	t.Helper()
	var h pe.OptionalHeader64
	h.Magic = 0x20b
	h.FileAlignment = 512
	h.SizeOfHeaders = h.FileAlignment
	h.SectionAlignment = 4096
	h.SizeOfImage = h.SectionAlignment
	h.NumberOfRvaAndSizes = 16
	var coff pe.FileHeader
	coff.Machine = machine
	coff.SizeOfOptionalHeader = 240
	data := make([]byte, h.SizeOfHeaders)
	copy(data, "MZ")
	data[0x3c] = 0x80
	copy(data[0x80:], "PE")
	if _, err := binary.Encode(data[0x84:], binary.LittleEndian, coff); err != nil {
		t.Fatal(err)
	}
	if _, err := binary.Encode(data[0x98:], binary.LittleEndian, h); err != nil {
		t.Fatal(err)
	}
	return data
}

func TestVersionInfo(t *testing.T) {
	t.Parallel()
	info := sampleVersion().encode()
	if int(binary.LittleEndian.Uint16(info)) != len(info) {
		t.Fatal("incorrect version block size")
	}
	var fixed [13]uint32
	if _, err := binary.Decode(info[40:], binary.LittleEndian, &fixed); err != nil {
		t.Fatal(err)
	}
	if fixed[0] != 0xfeef04bd || fixed[2] != 0x10002 || fixed[3] != 0x30025 ||
		fixed[2] != fixed[4] || fixed[3] != fixed[5] || fixed[7] != 2 {
		t.Fatalf("unexpected VS_FIXEDFILEINFO: %x", fixed)
	}
	for _, value := range []string{
		"Sample", "Example AS", "example.exe",
		"utility", "Command line program", "1.2.3.37", "1.2.3-beta",
	} {
		if pos := bytes.Index(info, wide(value)); pos < 0 || pos%4 != 0 {
			t.Errorf("missing or misaligned %q", value)
		}
	}
}
