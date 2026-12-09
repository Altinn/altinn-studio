// Strings first, so that `//` or `,]` inside a string is left alone.
const tokens = /("(?:\\.|[^"\\])*")|\/\/[^\n]*|\/\*[\s\S]*?\*\/|,(\s*[}\]])/g;

/** Parses JSON with comments and trailing commas, which app configuration files may have. */
export function parseJsonWithComments(text: string): unknown {
  return JSON.parse(
    text.replace(tokens, (_, string?: string, closing?: string) => string ?? closing ?? ''),
  );
}
