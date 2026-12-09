package deploy

import (
	"errors"
	"fmt"
	"strings"
	"unicode"
)

var errUnsupportedCondition = errors.New("unsupported condition")

// ConditionHolds evaluates an Azure Pipelines condition, so the steps run that a deploy runs. It knows the functions
// deploy-app.yaml uses, and fails on anything else rather than guess.
func ConditionHolds(condition string, env map[string]string) (bool, error) {
	text := strings.TrimSpace(condition)
	if text == "" {
		return true, nil
	}
	parser := conditionParser{text: text, env: env}
	value, err := parser.expression()
	if err != nil {
		return false, err
	}
	parser.skipSpace()
	if parser.position != len(text) {
		return false, parser.fail("unexpected text after the condition")
	}
	result, ok := value.(bool)
	if !ok {
		return false, parser.fail("the condition is not a boolean")
	}
	return result, nil
}

type conditionParser struct {
	text     string
	env      map[string]string
	position int
}

func (p *conditionParser) fail(what string) error {
	return fmt.Errorf("%w at %d, %s: %s", errUnsupportedCondition, p.position, what, p.text)
}

func (p *conditionParser) skipSpace() {
	for p.position < len(p.text) && unicode.IsSpace(rune(p.text[p.position])) {
		p.position++
	}
}

func (p *conditionParser) expect(token string) error {
	p.skipSpace()
	if !strings.HasPrefix(p.text[p.position:], token) {
		return p.fail("expected " + token)
	}
	p.position += len(token)
	return nil
}

func (p *conditionParser) string() (string, error) {
	if err := p.expect("'"); err != nil {
		return "", err
	}
	end := strings.IndexByte(p.text[p.position:], '\'')
	if end < 0 {
		return "", p.fail("unterminated string")
	}
	value := p.text[p.position : p.position+end]
	p.position += end + 1
	return value, nil
}

func (p *conditionParser) expression() (any, error) {
	p.skipSpace()
	if p.position < len(p.text) && p.text[p.position] == '\'' {
		return p.string()
	}
	start := p.position
	for p.position < len(p.text) && unicode.IsLetter(rune(p.text[p.position])) {
		p.position++
	}
	name := p.text[start:p.position]
	if name == "" {
		return nil, p.fail("expected a function, a variable or a string")
	}
	if name == "variables" {
		if err := p.expect("["); err != nil {
			return nil, err
		}
		variable, err := p.string()
		if err != nil {
			return nil, err
		}
		if err := p.expect("]"); err != nil {
			return nil, err
		}
		return p.env[variable], nil
	}
	args, err := p.arguments()
	if err != nil {
		return nil, err
	}
	return p.call(name, args)
}

func (p *conditionParser) arguments() ([]any, error) {
	if err := p.expect("("); err != nil {
		return nil, err
	}
	var args []any
	p.skipSpace()
	if p.position < len(p.text) && p.text[p.position] != ')' {
		for {
			arg, err := p.expression()
			if err != nil {
				return nil, err
			}
			args = append(args, arg)
			p.skipSpace()
			if p.position >= len(p.text) || p.text[p.position] != ',' {
				break
			}
			p.position++
		}
	}
	if err := p.expect(")"); err != nil {
		return nil, err
	}
	return args, nil
}

func (p *conditionParser) call(name string, args []any) (any, error) {
	switch name {
	case "succeeded":
		if len(args) != 0 {
			return nil, p.fail("succeeded() takes no arguments")
		}
		return true, nil
	case "and", "or":
		if len(args) < 2 {
			return nil, p.fail(name + "() takes two arguments or more")
		}
		result := name == "and"
		for _, arg := range args {
			value, ok := arg.(bool)
			if !ok {
				return nil, p.fail(name + "() takes booleans")
			}
			if name == "and" {
				result = result && value
			} else {
				result = result || value
			}
		}
		return result, nil
	case "not":
		value, ok := single(args)
		if !ok {
			return nil, p.fail("not() takes one boolean")
		}
		return !value, nil
	case "eq", "ne":
		if len(args) != 2 {
			return nil, p.fail(name + "() takes two arguments")
		}
		same := strings.EqualFold(fmt.Sprint(args[0]), fmt.Sprint(args[1]))
		return same == (name == "eq"), nil
	default:
		return nil, p.fail("unknown function " + name)
	}
}

func single(args []any) (bool, bool) {
	if len(args) != 1 {
		return false, false
	}
	value, ok := args[0].(bool)
	return value, ok
}
