import type { BusinessRegister } from '../app-map/app-files.ts';
import { lastYear } from './days.ts';
import {
  accountNumber,
  legalEntityIdentifier,
  nationalIdentityNumber,
} from './norwegian-numbers.ts';
import { organisationNumbers } from './registers.ts';

// The guesses: what a field is about, taken from words in its name and label when nothing the app declares says it.
// Each entry names the concept it stands for. Apps across organisations use these words for the same things, so the
// tables grow by concept, not by app: a new entry is a kind of field, a role a date plays, or a kind of checkbox,
// that many apps share.

export interface KindContext {
  /** The day the test runs, as `YYYY-MM-DD`. */
  today: string;
  /** The Business Register the app looks organisation numbers up in. */
  businessRegister?: BusinessRegister;
}

export interface Kind {
  kind: string;
  /** Words in the field's name or label that say it is this kind. */
  matches: RegExp;
  /** JSON Schema formats that say it is this kind. */
  formats?: string[];
  /** The values to try, in order. */
  values: (context: KindContext) => string[];
}

/** Kinds of text field, and the values an app accepts for each. The first that matches comes first. */
export const KINDS: Kind[] = [
  {
    kind: 'email',
    matches: /e-?post|email|e-mail/i,
    formats: ['email', 'idn-email'],
    values: () => ['kari.nordmann@example.com'],
  },
  {
    // Synthetic, with valid control digits, for 1 January 1990.
    kind: 'national identity number',
    matches: /fnr|f(ø|oe?)dselsn|personn|ssn|identitetsn/i,
    values: () => [nationalIdentityNumber()],
  },
  {
    // One that exists in the register the app looks organisations up in.
    kind: 'organisation number',
    matches: /org(anisasjons)?_?n(umme)?r|orgno/i,
    values: ({ businessRegister }) => organisationNumbers(businessRegister),
  },
  {
    // ISO 17442, with valid check digits.
    kind: 'legal entity identifier',
    matches: /(^|[^a-z])lei([^a-z]|$)/i,
    values: () => [legalEntityIdentifier()],
  },
  {
    kind: 'time',
    matches: /klokkeslett|tidspunkt|(^|[^a-z])(kl|tid|time)([^a-z]|$)/i,
    formats: ['time'],
    values: () => ['12:00'],
  },
  {
    kind: 'account number',
    matches: /konto(nummer|nr)|bankkonto|account/i,
    values: () => [accountNumber()],
  },
  {
    kind: 'phone number',
    matches: /telefon|mobil|phone|tlf/i,
    formats: ['phone'],
    values: () => ['99999999', '+4799999999'],
  },
  { kind: 'postal code', matches: /post(nr|nummer)|zip/i, values: () => ['0150'] },
  { kind: 'city', matches: /poststed|city|kommune/i, values: () => ['Oslo'] },
  {
    kind: 'web address',
    matches: /nettside|hjemmeside|url|website|nettadresse/i,
    formats: ['uri'],
    values: () => ['https://example.com'],
  },
  { kind: 'address', matches: /adresse|address|gate/i, values: () => ['Testveien 1'] },
  {
    // A date typed into a text field, in the Norwegian format and as ISO.
    kind: 'date',
    matches: /dato|date/i,
    formats: ['date'],
    values: ({ today }) => [today.split('-').reverse().join('.'), today],
  },
  { kind: 'name', matches: /navn|name/i, values: () => ['Kari Nordmann'] },
  {
    // The year a report for a finished year is about, also at the end of a word, as in Regnskapsår.
    kind: 'year',
    matches: /(år|aar|year)([^a-zæøå]|$)/i,
    formats: ['year'],
    values: ({ today }) => [lastYear(today)],
  },
];

/** The kinds a field is, from the words in its name and label and its schema format, in the order of the table. */
export function kindsOf(words: string, format?: string): Kind[] {
  return KINDS.filter(
    ({ matches, formats }) => matches.test(words) || (format && formats?.includes(format)),
  );
}

/** The role a date plays, which decides which dates make sense for it. */
export type DateRole = 'birth' | 'earlier' | 'start' | 'end';

/**
 * Words that give a date its role. A word such as `til` or `fra` counts only on its own or before `dato`, so `Tilsyn`
 * and `Fravær` are not periods. The first role that matches wins, except that a field that names both a start and an
 * end, such as `Fra og til`, is a start.
 */
export const DATE_ROLES: { role: DateRole; matches: RegExp }[] = [
  // When someone was born: the birth date of the synthetic national identity number, so age checks pass.
  { role: 'birth', matches: /f(ø|oe?)d(sels)?dato|f(ø|oe?)dd|birth/i },
  // An earlier occasion, such as the previous inspection: before the period the form is about.
  { role: 'earlier', matches: /forrige|førre|tidligere|tidlegare|previous/i },
  // Where a period starts.
  { role: 'start', matches: /fra($|[^a-zæøå]|dato)|frå|start|begyn|from|f(ø|oe?)rste/i },
  // Where a period ends.
  {
    role: 'end',
    matches:
      /(^|[^a-zæøå])til($|[^a-zæøå]|dato)|slutt|end($|[^a-z]|dat)|(^|[^a-z])to($|[^a-z])|dateto|opph(ø|oe?)r|utl(ø|oe?)p|siste/i,
  },
];

export function dateRoleOf(words: string): DateRole | undefined {
  const roles = DATE_ROLES.filter(({ matches }) => matches.test(words)).map(({ role }) => role);
  if (roles.includes('birth') || roles.includes('earlier')) {
    return roles[0];
  }
  return roles.includes('start') ? 'start' : roles[0];
}

/** A declaration the user confirms point by point, which apps want every point of ticked. */
const DECLARATION = /erkl(æ|ae)r|bekreft|stadfest|samtykk|godta|aksept|confirm|declar|consent/i;

export const isDeclaration = (words: string) => DECLARATION.test(words);
