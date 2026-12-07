package appsecrets

import (
	"bytes"
	"context"
	"encoding/json"
	"fmt"
	"slices"
	"strings"

	"altinn.studio/common/domain/app"
)

// keySeparator is what a secret's name has between the parts of its key. The file has ':' there, as .NET's
// configuration does. This is the operator's rule, whatever vault it reads.
const keySeparator = "--"

// File is the secrets file of one app. Its content holds the values, so only the app's Secret gets it.
type File struct {
	// content is behind a pointer, so that printing a File prints its address.
	content *[]byte
	// Missing are the names the app lists in secrets.names that the vault does not have enabled.
	Missing []string
	// Secrets is the number of the vault's secrets in the file.
	Secrets int
}

// Content returns the JSON document.
func (f File) Content() []byte {
	if f.content == nil {
		return nil
	}
	return *f.content
}

// tier says which of two secrets with the same key the app gets: its own secret wins over a shared one.
type tier int

const (
	shared tier = iota
	own
)

// entry is a secret the app reads, under a key.
type entry struct {
	name string
	key  string
	tier tier
}

// File gives the file of the app that secrets let read, which is the app's secrets setting for the environment it runs
// in. Without the setting, the app reads only its own secrets. The vault's names compare without regard to case, as
// the vault compares them. When a secret the app reads cannot be read, File gives an error and no file.
func (l *Listing) File(ctx context.Context, appName app.Name, secrets *app.Secrets) (File, error) {
	entries := l.selectSecrets(appName, secrets)

	var names []string
	for _, entry := range entries {
		if !slices.Contains(names, entry.name) {
			names = append(names, entry.name)
		}
	}
	values, err := l.read(ctx, names)
	if err != nil {
		return File{}, fmt.Errorf("read %s's secrets: %w", appName, err)
	}

	read := entries[:0]
	for _, entry := range entries {
		if _, ok := values[entry.name]; ok {
			read = append(read, entry)
		}
	}
	content, err := render(winners(read), values)
	if err != nil {
		return File{}, err
	}

	file := File{content: &content, Secrets: len(values)}
	if secrets != nil {
		for _, name := range secrets.Names {
			if !slices.ContainsFunc(read, func(entry entry) bool { return strings.EqualFold(entry.name, name) }) {
				file.Missing = append(file.Missing, name)
			}
		}
		slices.Sort(file.Missing)
	}
	return file, nil
}

// selectSecrets gives the secrets the app reads, from the listing:
//   - its own, whose names start with the app's name and the separator, under the rest of the name
//   - the shared secrets that secrets.names lists, under their own names
//   - with secrets.all, every secret under its own name, its own secrets included
func (l *Listing) selectSecrets(appName app.Name, secrets *app.Secrets) []entry {
	prefix := appName.String() + keySeparator
	var entries []entry
	for _, name := range l.Names() {
		if len(name) >= len(prefix) && strings.EqualFold(name[:len(prefix)], prefix) {
			entries = append(entries, entry{name: name, key: key(name[len(prefix):]), tier: own})
		}
		if secrets == nil {
			continue
		}
		if secrets.All || slices.ContainsFunc(secrets.Names, func(listed string) bool {
			return strings.EqualFold(listed, name)
		}) {
			entries = append(entries, entry{name: name, key: key(name), tier: shared})
		}
	}
	return entries
}

func key(name string) string { return strings.ReplaceAll(name, keySeparator, ":") }

// winners keeps one entry for each key, without regard to case, since .NET's configuration compares keys that way, and
// its JSON provider refuses a file with the same key twice. The app's own secret wins. Two secrets of one tier cannot
// give the same key, since the vault's names are unique without regard to case.
func winners(entries []entry) []entry {
	byKey := map[string]entry{}
	for _, candidate := range entries {
		k := strings.ToLower(candidate.key)
		current, taken := byKey[k]
		if !taken || candidate.tier > current.tier {
			byKey[k] = candidate
		}
	}
	result := make([]entry, 0, len(byKey))
	for _, entry := range byKey {
		result = append(result, entry)
	}
	return result
}

// node is a key in the file: a value, a section, or both.
type node struct {
	value    *Value
	children map[string]*node
}

// render writes the entries as nested sections, as appsettings.json has them. A key that has a value and is also a
// section, such as Foo and Foo:Bar, keeps its value, and the keys below it are written beside it as one name each,
// such as "Foo:Bar". .NET reads that as the same keys as the Key Vault configuration provider gives.
func render(entries []entry, values map[string]Value) ([]byte, error) {
	root := &node{}
	for _, entry := range entries {
		current := root
		for part := range strings.SplitSeq(entry.key, ":") {
			if current.children == nil {
				current.children = map[string]*node{}
			}
			child, ok := current.children[part]
			if !ok {
				child = &node{}
				current.children[part] = child
			}
			current = child
		}
		value := values[entry.name]
		current.value = &value
	}

	var content bytes.Buffer
	encoder := json.NewEncoder(&content)
	encoder.SetEscapeHTML(false)
	if err := encoder.Encode(root.section()); err != nil {
		return nil, fmt.Errorf("write the secrets file: %w", err)
	}
	return bytes.TrimSuffix(content.Bytes(), []byte("\n")), nil
}

func (n *node) section() map[string]any {
	section := make(map[string]any, len(n.children))
	for name, child := range n.children {
		switch {
		case child.value == nil:
			section[name] = child.section()
		case len(child.children) == 0:
			section[name] = child.value.reveal()
		default:
			section[name] = child.value.reveal()
			child.flatten(name, section)
		}
	}
	return section
}

// flatten writes every value below n into section, under its key from n's name down.
func (n *node) flatten(path string, section map[string]any) {
	for name, child := range n.children {
		childPath := path + ":" + name
		if child.value != nil {
			section[childPath] = child.value.reveal()
		}
		child.flatten(childPath, section)
	}
}
