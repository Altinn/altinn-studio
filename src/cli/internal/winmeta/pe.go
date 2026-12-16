package winmeta

import (
	"bytes"
	"debug/pe"
	"encoding/binary"
	"errors"
	"fmt"
	"math"
	"os"

	"altinn.studio/studioctl/internal/install"
	"altinn.studio/studioctl/internal/osutil"
)

var errLayout = errors.New("unexpected Windows executable layout")

// Stamp operates only on our freshly built, unsigned Go and .NET executables.
func Stamp(path, name, description, release string) error {
	v, err := install.WindowsFileVersion(release)
	if err != nil {
		return fmt.Errorf("encode Windows file version: %w", err)
	}
	//nolint:gosec // G304: path comes from the distribution build.
	data, err := os.ReadFile(path)
	if err != nil {
		return fmt.Errorf("read %s: %w", path, err)
	}
	data, err = stamp(data, versionInfo(name, description, release, v))
	if err != nil {
		return fmt.Errorf("stamp %s: %w", path, err)
	}
	//nolint:gosec // G703: overwrite only the build output read above.
	if err := os.WriteFile(path, data, osutil.FilePermOwnerOnly); err != nil {
		return fmt.Errorf("write %s: %w", path, err)
	}
	return nil
}

// https://learn.microsoft.com/windows/win32/debug/pe-format
func stamp(data, info []byte) ([]byte, error) {
	file, err := pe.NewFile(bytes.NewReader(data))
	if err != nil {
		return nil, fmt.Errorf("read PE: %w", err)
	}
	h, ok := file.OptionalHeader.(*pe.OptionalHeader64)
	if !ok || h.DataDirectory[pe.IMAGE_DIRECTORY_ENTRY_SECURITY].Size != 0 || h.CheckSum != 0 {
		return nil, fmt.Errorf("%w: expected unsigned PE32+ without checksum", errLayout)
	}
	dir := h.DataDirectory[pe.IMAGE_DIRECTORY_ENTRY_RESOURCE]
	section := file.Section(".rsrc")
	if section == nil && dir.Size == 0 {
		return addResources(data, file, h, info)
	}
	if section == nil || section.VirtualAddress != dir.VirtualAddress || dir.Size > section.Size ||
		uint64(section.Offset)+uint64(dir.Size) > uint64(len(data)) {
		return nil, fmt.Errorf("%w: invalid resource section", errLayout)
	}
	resources := data[section.Offset:][:dir.Size]
	return data, replaceVersion(resources, dir.VirtualAddress, info)
}

const (
	versionID     = 16 // RT_VERSION
	subdirectory  = 1 << 31
	directorySize = 16
	entrySize     = 8
	dataEntrySize = 16
)

// The .NET apphost already has a version resource. Replace only its payload,
// keeping the application manifest and all other resources at their original offsets.
//
//nolint:gosec // G115: info must fit in the existing DWORD-sized slot.
func replaceVersion(resources []byte, base uint32, info []byte) error {
	offset := uint32(0)
	for i, id := range [...]uint32{versionID, 1, 0} {
		next, ok := lookup(resources, offset, id)
		if !ok || (next&subdirectory != 0) != (i < 2) {
			return fmt.Errorf("%w: expected neutral apphost version resource", errLayout)
		}
		offset = next &^ subdirectory
	}
	if uint64(offset)+dataEntrySize > uint64(len(resources)) {
		return errLayout
	}
	entry := resources[offset:]
	start := binary.LittleEndian.Uint32(entry) - base
	size := binary.LittleEndian.Uint32(entry[4:])
	if uint64(start)+uint64(size) > uint64(len(resources)) || len(info) > int(size) {
		return fmt.Errorf("%w: apphost version resource does not fit", errLayout)
	}
	slot := resources[start:][:size]
	copy(slot, info)
	clear(slot[len(info):])
	binary.LittleEndian.PutUint32(entry[4:], uint32(len(info)))
	return nil
}

func lookup(resources []byte, offset, id uint32) (uint32, bool) {
	if uint64(offset)+directorySize > uint64(len(resources)) {
		return 0, false
	}
	dir := resources[offset:]
	named := int(binary.LittleEndian.Uint16(dir[12:]))
	ids := int(binary.LittleEndian.Uint16(dir[14:]))
	if directorySize+(named+ids)*entrySize > len(dir) {
		return 0, false
	}
	for i := range ids {
		entry := dir[directorySize+(named+i)*entrySize:]
		if binary.LittleEndian.Uint32(entry) == id {
			return binary.LittleEndian.Uint32(entry[4:]), true
		}
	}
	return 0, false
}

// Go emits no resources. Append a single .rsrc section without moving any
// linked code, debug data or COFF symbols.
//
//nolint:gosec // G115: PE offsets and sizes are bounded by the image size check.
func addResources(data []byte, file *pe.File, h *pe.OptionalHeader64, info []byte) ([]byte, error) {
	const (
		pePointer     = 0x3c
		signatureSize = 4
	)
	if len(data) < pePointer+4 || h.FileAlignment == 0 || h.SectionAlignment == 0 ||
		uint64(len(data))+uint64(len(info))+2*uint64(h.FileAlignment)+payloadOffset > math.MaxUint32 {
		return nil, errLayout
	}
	coff := int(binary.LittleEndian.Uint32(data[pePointer:])) + signatureSize
	optional := coff + binary.Size(file.FileHeader)
	var section pe.SectionHeader32
	header := optional + int(file.SizeOfOptionalHeader) + len(file.Sections)*binary.Size(section)
	if header+binary.Size(section) > int(h.SizeOfHeaders) || int(h.SizeOfHeaders) > len(data) ||
		int(file.SizeOfOptionalHeader) != binary.Size(h) {
		return nil, fmt.Errorf("%w: no space for resource section header", errLayout)
	}

	copy(section.Name[:], ".rsrc")
	section.VirtualAddress = h.SizeOfImage
	section.VirtualSize = payloadOffset + uint32(len(info))
	section.PointerToRawData = align(uint32(len(data)), h.FileAlignment)
	section.SizeOfRawData = align(section.VirtualSize, h.FileAlignment)
	section.Characteristics = pe.IMAGE_SCN_CNT_INITIALIZED_DATA | pe.IMAGE_SCN_MEM_READ

	file.NumberOfSections++
	h.SizeOfImage += align(section.VirtualSize, h.SectionAlignment)
	h.SizeOfInitializedData += section.SizeOfRawData
	h.DataDirectory[pe.IMAGE_DIRECTORY_ENTRY_RESOURCE] = pe.DataDirectory{
		VirtualAddress: section.VirtualAddress, Size: section.VirtualSize,
	}
	for offset, value := range map[int]any{coff: file.FileHeader, optional: h, header: section} {
		if _, err := binary.Encode(data[offset:], binary.LittleEndian, value); err != nil {
			return nil, fmt.Errorf("write PE headers: %w", err)
		}
	}
	end := section.PointerToRawData + section.SizeOfRawData
	data = append(data, make([]byte, int(end)-len(data))...)
	writeResources(data[section.PointerToRawData:], section.VirtualAddress, info)
	return data, nil
}

func align(size, alignment uint32) uint32 {
	return (size + alignment - 1) / alignment * alignment
}

// One entry at each of the type, name and language levels, then the data entry.
const payloadOffset = 3*(directorySize+entrySize) + dataEntrySize

//nolint:gosec // G115: offsets are within the allocated section.
func writeResources(dst []byte, base uint32, info []byte) {
	offset := 0
	for i, id := range [...]uint32{versionID, 1, 0} {
		dir := dst[offset:]
		binary.LittleEndian.PutUint16(dir[14:], 1)
		offset += directorySize + entrySize
		next := uint32(offset)
		if i < 2 {
			next |= subdirectory
		}
		binary.LittleEndian.PutUint32(dir[16:], id)
		binary.LittleEndian.PutUint32(dir[20:], next)
	}
	binary.LittleEndian.PutUint32(dst[offset:], base+payloadOffset)
	binary.LittleEndian.PutUint32(dst[offset+4:], uint32(len(info)))
	copy(dst[payloadOffset:], info)
}
