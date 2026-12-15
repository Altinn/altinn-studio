/**
 * A string that matches a data model pattern, such as `NO.FCL.000000` for `^NO\.FCL\.[0-9]{6}(-[0-9]{5})?$`. It
 * takes the shortest way through the pattern: the first alternative, the first character a class allows, the fewest
 * repetitions a quantifier allows. Undefined when the pattern uses something it does not read, such as lookarounds or
 * backreferences, or when the result does not match after all.
 */
export function patternExample(pattern: string | undefined): string | undefined {
  if (!pattern) {
    return undefined;
  }
  try {
    const parser = new Parser(pattern);
    const example = parser.alternatives();
    if (!parser.done()) {
      return undefined;
    }
    return new RegExp(pattern, 'u').test(example) ? example : undefined;
  } catch {
    return undefined;
  }
}

class Unsupported extends Error {}

const ESCAPES: Record<string, string> = { d: '1', w: 'a', s: ' ', D: 'a', W: '-', S: 'a' };

class Parser {
  #pattern: string;
  #at = 0;

  constructor(pattern: string) {
    this.#pattern = pattern;
  }

  done = () => this.#at >= this.#pattern.length;

  #peek = () => this.#pattern[this.#at];

  #next = () => this.#pattern[this.#at++];

  /** `a|b|c`: the first alternative, with the rest read and left out. */
  alternatives(): string {
    const first = this.#sequence();
    while (this.#peek() === '|') {
      this.#next();
      this.#sequence();
    }
    return first;
  }

  #sequence(): string {
    let out = '';
    while (!this.done() && this.#peek() !== '|' && this.#peek() !== ')') {
      const atom = this.#atom();
      out += atom.repeat(this.#quantifier());
    }
    return out;
  }

  #atom(): string {
    const char = this.#next();
    if (char === '^' || char === '$') {
      return '';
    }
    if (char === '(') {
      if (this.#peek() === '?') {
        this.#next();
        if (this.#next() !== ':') {
          throw new Unsupported('lookaround or named group');
        }
      }
      const inner = this.alternatives();
      if (this.#next() !== ')') {
        throw new Unsupported('unclosed group');
      }
      return inner;
    }
    if (char === '[') {
      return this.#characterClass();
    }
    if (char === '.') {
      return 'a';
    }
    if (char === '\\') {
      const escaped = this.#next();
      if (/[1-9k]/.test(escaped)) {
        throw new Unsupported('backreference');
      }
      return ESCAPES[escaped] ?? escaped;
    }
    return char;
  }

  /** `[A-Z0-9]`: the first character allowed; for `[^…]` a letter or digit it does not exclude. */
  #characterClass(): string {
    const negated = this.#peek() === '^';
    if (negated) {
      this.#next();
    }
    const allowed: string[] = [];
    while (this.#peek() !== ']') {
      if (this.done()) {
        throw new Unsupported('unclosed class');
      }
      let char = this.#next();
      if (char === '\\') {
        const escaped = this.#next();
        char = ESCAPES[escaped] ?? escaped;
      }
      if (this.#peek() === '-' && this.#pattern[this.#at + 1] !== ']') {
        this.#next();
        let end = this.#next();
        if (end === '\\') {
          end = this.#next();
        }
        for (let code = char.charCodeAt(0); code <= end.charCodeAt(0); code += 1) {
          allowed.push(String.fromCharCode(code));
        }
      } else {
        allowed.push(char);
      }
    }
    this.#next();
    if (!negated) {
      if (allowed.length === 0) {
        throw new Unsupported('empty class');
      }
      return allowed[0];
    }
    const candidate = [...'a1A-x'].find((char) => !allowed.includes(char));
    if (!candidate) {
      throw new Unsupported('negated class');
    }
    return candidate;
  }

  /** How many times to repeat the atom: the fewest the quantifier allows. */
  #quantifier(): number {
    const char = this.#peek();
    let count = 1;
    if (char === '?' || char === '*') {
      this.#next();
      count = 0;
    } else if (char === '+') {
      this.#next();
    } else if (char === '{') {
      const match = /^\{(\d+)(,\d*)?\}/.exec(this.#pattern.slice(this.#at));
      if (!match) {
        return 1;
      }
      this.#at += match[0].length;
      count = Number(match[1]);
    } else {
      return 1;
    }
    if (this.#peek() === '?' || this.#peek() === '+') {
      this.#next();
    }
    return count;
  }
}
