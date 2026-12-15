/** The mod 11 control digit for the digits with the weights, or undefined when no digit makes the number valid. */
function mod11(digits: number[], weights: number[]): number | undefined {
  const sum = digits.reduce((total, digit, index) => total + digit * weights[index], 0);
  const control = 11 - (sum % 11);
  if (control === 11) {
    return 0;
  }
  return control === 10 ? undefined : control;
}

const digitsOf = (text: string) => [...text].map(Number);

/** A synthetic organisation number with a valid control digit, like the ones Tenor hands out. */
export function organisationNumber(seed = 31000000): string {
  for (let base = seed; ; base += 1) {
    const digits = digitsOf(String(base).padStart(8, '0').slice(-8));
    const control = mod11(digits, [3, 2, 7, 6, 5, 4, 3, 2]);
    if (control !== undefined) {
      return [...digits, control].join('');
    }
  }
}

/** A synthetic national identity number for 1 January 1990, with valid control digits. */
export function nationalIdentityNumber(): string {
  for (let individual = 500; ; individual += 1) {
    const digits = digitsOf(`010190${String(individual).padStart(3, '0')}`);
    const first = mod11(digits, [3, 7, 6, 1, 8, 9, 4, 5, 2]);
    if (first === undefined) {
      continue;
    }
    const second = mod11([...digits, first], [5, 4, 3, 2, 7, 6, 5, 4, 3, 2]);
    if (second !== undefined) {
      return [...digits, first, second].join('');
    }
  }
}

/** A Norwegian bank account number with a valid control digit. */
export function accountNumber(): string {
  for (let base = 1503_00_0000; ; base += 1) {
    const digits = digitsOf(String(base));
    const control = mod11(digits, [5, 4, 3, 2, 7, 6, 5, 4, 3, 2]);
    if (control !== undefined) {
      return [...digits, control].join('');
    }
  }
}

/**
 * A Legal Entity Identifier (ISO 17442) with valid check digits: 18 characters and two digits that make the number,
 * with letters as 10 to 35, leave 1 when divided by 97.
 */
export function legalEntityIdentifier(base = '5493000APPTEST0000'): string {
  const numeric = [...`${base}00`].map((char) => parseInt(char, 36)).join('');
  const remainder = [...numeric].reduce((rest, digit) => (rest * 10 + Number(digit)) % 97, 0);
  return `${base}${String(98 - remainder).padStart(2, '0')}`;
}
