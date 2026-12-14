package app

import (
	"bytes"
	"encoding/json"
	"errors"
	"fmt"
	"maps"
	"reflect"
	"slices"
	"strings"
)

var errShape = errors.New("not the JSON this model reads")

// checkShape checks data against the JSON fields of shape's type before encoding/json decodes it. That decoder matches a
// key to a field in any case, keeps the last of two equal keys, and reads a null or a missing field as nothing, so a
// record Designer never writes could pass as one it does. checkShape refuses a key that is there twice, a key that
// matches a field only in another case, a null, and a missing field whose tag has no omitempty. With onlyKnown, it also
// refuses a key that matches no field. It skips the values of keys it does not know, and leaves the types of values to
// the decoder.
//
// A type with its own UnmarshalJSON has to read the same keys as its fields.
func checkShape(data []byte, shape reflect.Type, onlyKnown bool) error {
	checker := shapeChecker{decoder: json.NewDecoder(bytes.NewReader(data)), onlyKnown: onlyKnown}
	return checker.value(shape, "")
}

type shapeChecker struct {
	decoder   *json.Decoder
	onlyKnown bool
}

type shapeField struct {
	shape    reflect.Type
	required bool
}

// value checks the next value. A nil shape is a value the model does not read, which it skips.
func (c shapeChecker) value(shape reflect.Type, path string) error {
	token, err := c.decoder.Token()
	if err != nil {
		return fmt.Errorf("read %s: %w", where(path), err)
	}
	if shape == nil {
		return c.skip(token)
	}
	for shape.Kind() == reflect.Pointer {
		shape = shape.Elem()
	}
	switch token {
	case nil:
		return fmt.Errorf("%w: %s is null", errShape, where(path))
	case json.Delim('{'):
		return c.object(shape, path)
	case json.Delim('['):
		var item reflect.Type
		if shape.Kind() == reflect.Slice {
			item = shape.Elem()
		}
		for index := 0; c.decoder.More(); index++ {
			if err := c.value(item, fmt.Sprintf("%s[%d]", path, index)); err != nil {
				return err
			}
		}
		return c.end(path)
	default:
		return nil
	}
}

func (c shapeChecker) object(shape reflect.Type, path string) error {
	var fields map[string]shapeField
	if shape.Kind() == reflect.Struct {
		fields = jsonFields(shape)
	}
	seen := map[string]bool{}
	for c.decoder.More() {
		token, err := c.decoder.Token()
		if err != nil {
			return fmt.Errorf("read %s: %w", where(path), err)
		}
		key, ok := token.(string)
		if !ok {
			return fmt.Errorf("%w: %s has a key that is not a string", errShape, where(path))
		}
		if seen[key] {
			return fmt.Errorf("%w: %s has %q twice", errShape, where(path), key)
		}
		seen[key] = true
		if err := c.checkKey(fields, key, path); err != nil {
			return err
		}
		if err := c.value(memberShape(shape, fields, key), strings.TrimPrefix(path+"."+key, ".")); err != nil {
			return err
		}
	}
	for _, name := range slices.Sorted(maps.Keys(fields)) {
		if fields[name].required && !seen[name] {
			return fmt.Errorf("%w: %s has no %q", errShape, where(path), name)
		}
	}
	return c.end(path)
}

// checkKey refuses a key of a struct that matches a field only in another case, or no field when onlyKnown is set.
func (c shapeChecker) checkKey(fields map[string]shapeField, key, path string) error {
	if fields == nil {
		return nil
	}
	if _, ok := fields[key]; ok {
		return nil
	}
	for name := range fields {
		if strings.EqualFold(name, key) {
			return fmt.Errorf("%w: %s has %q, which is %q in another case", errShape, where(path), key, name)
		}
	}
	if c.onlyKnown {
		return fmt.Errorf("%w: %s has %q, which is no field", errShape, where(path), key)
	}
	return nil
}

// memberShape returns the shape of the value of key, or nil for a value the model does not read.
func memberShape(shape reflect.Type, fields map[string]shapeField, key string) reflect.Type {
	if shape.Kind() == reflect.Map {
		return shape.Elem()
	}
	return fields[key].shape
}

func (c shapeChecker) end(path string) error {
	if _, err := c.decoder.Token(); err != nil {
		return fmt.Errorf("read %s: %w", where(path), err)
	}
	return nil
}

// where names a value by its path of keys and indexes, such as spec.scaling or routes[0].
func where(path string) string {
	if path == "" {
		return "the top level"
	}
	return path
}

// skip reads past the rest of a value whose first token it has.
func (c shapeChecker) skip(token json.Token) error {
	depth := 0
	for {
		switch token {
		case json.Delim('{'), json.Delim('['):
			depth++
		case json.Delim('}'), json.Delim(']'):
			depth--
		}
		if depth == 0 {
			return nil
		}
		next, err := c.decoder.Token()
		if err != nil {
			return fmt.Errorf("skip a value: %w", err)
		}
		token = next
	}
}

// jsonFields returns the fields encoding/json reads into a struct, by their names, with the fields of an embedded
// struct without a name of its own.
func jsonFields(shape reflect.Type) map[string]shapeField {
	fields := map[string]shapeField{}
	for field := range shape.Fields() {
		name, options, _ := strings.Cut(field.Tag.Get("json"), ",")
		if field.Anonymous && name == "" && field.Type.Kind() == reflect.Struct {
			maps.Copy(fields, jsonFields(field.Type))
			continue
		}
		if !field.IsExported() || name == "-" {
			continue
		}
		if name == "" {
			name = field.Name
		}
		optional := slices.ContainsFunc(strings.Split(options, ","), func(option string) bool {
			return option == "omitempty" || option == "omitzero"
		})
		fields[name] = shapeField{shape: field.Type, required: !optional}
	}
	return fields
}
